using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Xunit;
using static TypedXaml.Wpf.Native.Tests.WpfComponentGeneratorTests;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfComponentTemplateTests
{
    private const string Imports = """
        using TypedXaml.Wpf;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Controls.Primitives;
        using System.Windows.Input;

        """;

    [Fact]
    public void Template_parts_and_events_follow_the_current_template()
    {
        var (compilation, result) = Compile(Imports + """
            using System;
            using System.Linq;

            [TemplatedControl]
            public sealed partial class Picker : Control
            {
                [Part, PartEvent("Click", nameof(Click)), PartEvent("Click", nameof(SecondClick))]
                private partial ButtonBase? Accept { get; }

                [Part("HeaderText")]
                private partial TextBlock? Title { get; }

                private int clicks, secondClicks, applies, detaches;
                private void Click(object sender, RoutedEventArgs e) => clicks++;
                private void SecondClick(object sender, RoutedEventArgs e) => secondClicks++;
                static partial void OnStyleInitialized() =>
                    FocusableProperty.OverrideMetadata(typeof(Picker), new FrameworkPropertyMetadata(false));

                partial void OnPartsApplied()
                {
                    applies++;
                    if (Accept != null && Title != null) RaiseClick(Accept);
                }

                partial void OnPartsDetaching()
                {
                    if (Accept != null && Title != null) detaches++;
                }

                private static void RaiseClick(ButtonBase target) => target.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                private static ControlTemplate CreateTemplate()
                {
                    var panel = new FrameworkElementFactory(typeof(StackPanel));
                    panel.AppendChild(new FrameworkElementFactory(typeof(Button), "PART_Accept"));
                    panel.AppendChild(new FrameworkElementFactory(typeof(TextBlock), "HeaderText"));
                    return new ControlTemplate(typeof(Picker)) { VisualTree = panel };
                }

                public static void Run()
                {
                    var parts = typeof(Picker).GetCustomAttributes(typeof(TemplatePartAttribute), false)
                        .Cast<TemplatePartAttribute>().ToDictionary(part => part.Name, part => part.Type);
                    if (parts["PART_Accept"] != typeof(ButtonBase) || parts["HeaderText"] != typeof(TextBlock))
                        throw new Exception("Incorrect WPF part metadata.");

                    var picker = new Picker { Template = CreateTemplate() };
                    if (!Equals(picker.DefaultStyleKey, typeof(Picker)) || picker.Focusable)
                        throw new Exception("Style metadata was not initialized.");
                    picker.ApplyTemplate();
                    var first = picker.Accept ?? throw new Exception("Missing button.");
                    picker.OnApplyTemplate();
                    RaiseClick(first);
                    if (picker.clicks != 3 || picker.secondClicks != 3 || picker.detaches != 1)
                        throw new Exception("Reapplication lost or duplicated a subscription.");

                    picker.Template = CreateTemplate();
                    RaiseClick(first);
                    if (picker.Accept != null || picker.Title != null || picker.clicks != 3 || picker.detaches != 2)
                        throw new Exception("Replaced template retained parts or handlers.");
                    picker.ApplyTemplate();
                    var second = picker.Accept ?? throw new Exception("Replacement template missing.");
                    picker.Template = null;
                    RaiseClick(second);
                    if (picker.Accept != null || picker.Title != null || picker.clicks != 4 || picker.secondClicks != 4 || picker.detaches != 3)
                        throw new Exception("Null template retained parts or handlers.");

                    picker.Template = new ControlTemplate(typeof(Picker))
                        { VisualTree = new FrameworkElementFactory(typeof(TextBlock), "PART_Accept") };
                    picker.ApplyTemplate();
                    if (picker.Accept != null || picker.Title != null || picker.applies != 4)
                        throw new Exception("Wrongly typed or absent parts should be null.");
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        RunProbe(compilation);
    }

    [Fact]
    public void Click_shorthand_follows_part_lifetime_and_required_metadata_uses_the_template_name()
    {
        var (compilation, result) = Compile(Imports + """
            using System;
            using System.Linq;

            [TemplatedControl]
            public sealed partial class Picker : Control
            {
                [Part("Reset", Required = true)] private partial ButtonBase? ClearButton { get; }
                [Part] private partial Button? Cancel { get; }
                private int actions, clears;

                [OnClick(nameof(ClearButton)), OnClick(nameof(Cancel))]
                private void Record() => actions++;

                [OnClick(nameof(ClearButton))]
                private void Clear(object sender, RoutedEventArgs args)
                {
                    if (sender != ClearButton || args.RoutedEvent != ButtonBase.ClickEvent)
                        throw new Exception("Incorrect sender or event.");
                    clears++;
                }

                private static void Click(ButtonBase part) => part.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                public static void Run()
                {
                    var required = typeof(Picker).GetCustomAttributes(typeof(RequiredPartAttribute), false)
                        .Cast<RequiredPartAttribute>().Single();
                    if (required.Name != "Reset") throw new Exception("Expected the template part name.");

                    var panel = new FrameworkElementFactory(typeof(StackPanel));
                    panel.AppendChild(new FrameworkElementFactory(typeof(Button), "Reset"));
                    panel.AppendChild(new FrameworkElementFactory(typeof(Button), "PART_Cancel"));
                    var picker = new Picker { Template = new ControlTemplate(typeof(Picker)) { VisualTree = panel } };
                    picker.ApplyTemplate();
                    var clear = picker.ClearButton!;
                    var cancel = picker.Cancel!;
                    Click(clear);
                    picker.OnApplyTemplate();
                    Click(cancel);
                    Click(clear);
                    if (picker.actions != 3 || picker.clears != 2) throw new Exception("Incorrect click routing.");

                    picker.Template = new ControlTemplate(typeof(Picker)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
                    picker.ApplyTemplate();
                    Click(clear);
                    Click(cancel);
                    if (picker.ClearButton != null || picker.actions != 3 || picker.clears != 2)
                        throw new Exception("Old click handlers are still attached.");
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        RunProbe(compilation);
    }

    [Fact]
    public void Text_and_key_handlers_filter_input_and_follow_the_current_template()
    {
        var (compilation, result) = Compile(Imports + """
            using System;
            using System.Windows.Media;

            public sealed class InputSource : PresentationSource
            {
                public override Visual RootVisual { get; set; } = null!;
                public override bool IsDisposed => false;
                protected override CompositionTarget GetCompositionTargetCore() => null!;
            }

            [TemplatedControl]
            public sealed partial class Picker : Control
            {
                [Part("Editor")] private partial TextBox? Input { get; }
                private int changes, actions, submitted;

                [OnTextChanged(nameof(Input))]
                private void Changed(object sender, TextChangedEventArgs args)
                {
                    if (sender != Input || args.RoutedEvent != TextBoxBase.TextChangedEvent)
                        throw new Exception("Incorrect text event.");
                    changes++;
                }

                [OnTextChanged(nameof(Input)), OnKeyDown(nameof(Input), Key.F6), OnKeyDown(nameof(Input), Key.F7)]
                private void Record() => actions++;

                [OnKeyDown(nameof(Input), Key.Enter)]
                private void Submit(object sender, KeyEventArgs args)
                {
                    if (sender != Input || args.Key != Key.Enter) throw new Exception("Incorrect key event.");
                    submitted++;
                    args.Handled = true;
                }

                private static bool Send(TextBox editor, Key key)
                {
                    var source = new InputSource { RootVisual = editor };
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
                    editor.RaiseEvent(args);
                    return args.Handled;
                }

                private static ControlTemplate CreateTemplate() => new ControlTemplate(typeof(Picker))
                    { VisualTree = new FrameworkElementFactory(typeof(TextBox), "Editor") };

                public static void Run()
                {
                    var picker = new Picker { Template = CreateTemplate() };
                    picker.ApplyTemplate();
                    var first = picker.Input!;
                    first.Text = "a";
                    picker.OnApplyTemplate();
                    first.Text = "b";
                    Send(first, Key.F8);
                    Send(first, Key.F6);
                    Send(first, Key.F7);
                    if (!Send(first, Key.Return) || picker.changes != 2 || picker.actions != 4 || picker.submitted != 1)
                        throw new Exception("Unexpected input routing after reapplication.");

                    picker.Template = CreateTemplate();
                    first.Text = "c";
                    Send(first, Key.Enter);
                    Send(first, Key.F7);
                    picker.ApplyTemplate();
                    var second = picker.Input!;
                    second.Text = "d";
                    Send(second, Key.Enter);
                    picker.Template = null;
                    second.Text = "e";
                    Send(second, Key.Enter);
                    if (picker.changes != 3 || picker.actions != 5 || picker.submitted != 2)
                        throw new Exception("Handlers did not follow the replacement template.");
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        RunProbe(compilation);
    }

    [Theory]
    [InlineData("", -1)]
    [InlineData(", Duration = 0", 0)]
    [InlineData(", Duration = 150", 150)]
    public void State_contract_exposes_the_pair_and_optional_duration_to_the_template_compiler(string option, int expected)
    {
        var (compilation, result) = Compile(Imports + $$"""
            [TemplatedControl]
            public partial class Picker : Control
            {
                [DependencyProperty, VisualState("Expanded", "Collapsed"{{option}})]
                public partial bool IsOpen { get; set; }
            }
            """);
        Assert.Empty(result.Diagnostics);
        var pair = Assert.Single(compilation.GetTypeByMetadataName("Picker")!.GetAttributes(),
            a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.VisualStatePairAttribute");
        Assert.Equal("Expanded", pair.ConstructorArguments[0].Value);
        Assert.Equal("Collapsed", pair.ConstructorArguments[1].Value);
        Assert.Equal(expected, pair.ConstructorArguments[2].Value);
    }

    [Fact]
    public void Visual_states_initialize_without_animation_and_transition_on_effective_changes()
    {
        var (compilation, result) = Compile(Imports + """
            using System;

            public sealed class Root : Border
            {
                public Root()
                {
                    var groups = VisualStateManager.GetVisualStateGroups(this);
                    groups.Add(new VisualStateGroup { States = { new VisualState { Name = "Open" }, new VisualState { Name = "Closed" } } });
                    groups.Add(new VisualStateGroup { States = { new VisualState { Name = "Busy" }, new VisualState { Name = "Idle" } } });
                    VisualStateManager.SetCustomVisualStateManager(this, new Recorder());
                }
            }

            public sealed class Recorder : VisualStateManager
            {
                protected override bool GoToStateCore(FrameworkElement control, FrameworkElement root, string stateName,
                    VisualStateGroup group, VisualState state, bool useTransitions)
                {
                    if (stateName is "Closed" or "Open" or "Idle" or "Busy")
                        ((Picker)control).History += stateName + (useTransitions ? "+" : "-");
                    return true;
                }
            }

            [TemplatedControl]
            public sealed partial class Picker : Control
            {
                [DependencyProperty, VisualState("Open", "Closed")]
                public partial bool IsOpen { get; set; }

                [DependencyProperty(true), VisualState("Busy", "Idle")]
                public partial bool IsBusy { get; private set; }
                private int changes;
                partial void OnIsBusyChanged(bool value) => changes++;
                public string History = "";

                private static ControlTemplate CreateTemplate() => new ControlTemplate(typeof(Picker))
                    { VisualTree = new FrameworkElementFactory(typeof(Root)) };

                public static void Run()
                {
                    var picker = new Picker { IsOpen = true, Template = CreateTemplate() };
                    picker.ApplyTemplate();
                    if (picker.History != "Open-Busy-") throw new Exception("Initial state: " + picker.History);
                    picker.ClearValue(IsOpenProperty);
                    picker.IsBusy = false;
                    picker.IsBusy = false;
                    if (picker.History != "Open-Busy-Closed+Idle+" || picker.changes != 1)
                        throw new Exception("Unexpected changes: " + picker.History);

                    picker.Template = CreateTemplate();
                    picker.IsOpen = true;
                    picker.ApplyTemplate();
                    if (picker.History != "Open-Busy-Closed+Idle+Open-Idle-")
                        throw new Exception("Unexpected reapplication: " + picker.History);
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        RunProbe(compilation);
    }

    [Fact]
    public void Part_can_subscribe_to_local_and_inherited_generated_routed_events()
    {
        var (compilation, result) = Compile(Imports + """
            [TemplatedControl]
            public sealed partial class Picker : Control
            {
                [Part, PartEvent(nameof(Child.Submitted), nameof(Received)), PartEvent("Cancelled", nameof(Received))]
                private partial Child? Input { get; }
                private int count;
                private void Received(object sender, RoutedEventArgs args) => count++;

                public static void Run()
                {
                    var picker = new Picker { Template = new ControlTemplate(typeof(Picker))
                        { VisualTree = new FrameworkElementFactory(typeof(Child), "PART_Input") } };
                    picker.ApplyTemplate();
                    var input = picker.Input ?? throw new System.Exception("Missing part.");
                    input.Submit();
                    input.Cancel();
                    if (picker.count != 2) throw new System.Exception("Missing generated event subscription.");
                    picker.Template = null;
                    input.Submit();
                    input.Cancel();
                    if (picker.count != 2) throw new System.Exception("Retained generated event subscription.");
                }
            }

            [RoutedEvent("Submitted")]
            public partial class Child : ChildBase { public void Submit() => RaiseSubmitted(); }
            [RoutedEvent("Cancelled")]
            public partial class ChildBase : Control { public void Cancel() => RaiseCancelled(); }
            """);
        Assert.Empty(result.Diagnostics);
        RunProbe(compilation);
    }

    [Fact]
    public void Generated_part_event_requires_a_routed_event_handler() => CheckDiagnostic("""
        [RoutedEvent("Submitted")] partial class Child : Control { }
        [TemplatedControl] partial class Host : Control
        {
            [Part, PartEvent("Submitted", nameof(Handle))]
            private partial Child? Input { get; }
            void Handle(object sender, SelectionChangedEventArgs args) { }
        }
        """, "RoutedEventHandler");

    private static void RunProbe(Compilation compilation)
    {
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var run = Assembly.Load(image.ToArray()).GetType("Picker")!.GetMethod("Run")!.CreateDelegate<Action>();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Theory]
    [InlineData("[TemplatedControl] partial class C : DependencyObject {}", "Control")]
    [InlineData("[TemplatedControl] class C : Control {}", "partial")]
    [InlineData("[TemplatedControl] partial class C : Control { static C() {} }", "static constructor")]
    [InlineData("partial class C : Control { [Part] private partial Button? Ok { get; } }", "TemplatedControl")]
    [InlineData("partial class C : Control { [OnClick(\"Ok\")] void Click() {} }", "TemplatedControl")]
    [InlineData("partial class C : Control { [VisualState(\"On\", \"Off\")] public bool Active { get; set; } }", "TemplatedControl")]
    public void Rejects_invalid_control_declarations(string source, string reason) => CheckDiagnostic(source, reason);

    [Theory]
    [InlineData("[Part] private partial Button Ok { get; }", "nullable")]
    [InlineData("[Part] private partial Button? Ok { get; set; }", "get;")]
    [InlineData("[Part] private partial string? Ok { get; }", "DependencyObject")]
    [InlineData("[Part] public partial Button? Ok { get; }", "private")]
    [InlineData("[PartEvent(\"Click\", \"Missing\")] private partial Button? Ok { get; }", "requires [Part]")]
    [InlineData("[Part, PartEvent(\"Clik\", \"Handler\")] private partial Button? Ok { get; }", "Clik")]
    [InlineData("[Part, PartEvent(\"Click\", \"Missing\")] private partial Button? Ok { get; }", "Missing")]
    [InlineData("[Part, PartEvent(\"Click\", nameof(Handler))] private partial Button? Ok { get; } void Handler() {}", "delegate")]
    [InlineData("[Part] private partial Button? Ok { get; } [Part(\"PART_Ok\")] private partial Button? Other { get; }", "unique")]
    [InlineData("[Part] private partial Button? Ok { get; } public override void OnApplyTemplate() {}", "OnApplyTemplate")]
    [InlineData("[Part] private partial Button? Ok { get; } public partial void OnPartsApplied() {}", "OnPartsApplied")]
    [InlineData("[Part] private partial Button? Ok { get; } Button? __part_Ok;", "__part_Ok")]
    [InlineData("[Part, PartEvent(\"Click\", \"OnOk\"), PartEvent(\"Click\", \"OnOk\")] private partial Button? Ok { get; } void OnOk(object s, RoutedEventArgs e) {}", "already registered")]
    [InlineData("[OnClick(\"Ok\")] void Go() {}", "[Part]")]
    [InlineData("[Part] private partial TextBox? Ok { get; } [OnClick(nameof(Ok))] void Go() {}", "Click event")]
    [InlineData("[Part] private partial Button? Ok { get; } [OnClick(nameof(Ok))] void Go(int i) {}", "private instance void")]
    [InlineData("[Part] private partial Button? Ok { get; } [OnClick(nameof(Ok))] static void Go() {}", "private instance void")]
    [InlineData("[Part] private partial Button? Ok { get; } [OnClick(nameof(Ok)), OnClick(nameof(Ok))] void Go() {}", "already registered")]
    [InlineData("[Part, PartEvent(\"Click\", nameof(Go))] private partial Button? Ok { get; } [OnClick(nameof(Ok))] void Go(object o, RoutedEventArgs e) {}", "already registered")]
    [InlineData("[Part] private partial Button? Ok { get; } [OnTextChanged(nameof(Ok))] void Go() {}", "TextChanged event")]
    [InlineData("[Part] private partial TextBox? Box { get; } [OnTextChanged(nameof(Box))] void Go(object o, RoutedEventArgs e) {}", "TextChangedEventArgs")]
    [InlineData("[Part] private partial TextBox? Box { get; } [OnKeyDown(nameof(Box), Key.Enter)] void Go(KeyEventArgs e) {}", "KeyEventArgs")]
    [InlineData("[Part] private partial TextBox? Box { get; } [OnKeyDown(nameof(Box), Key.None)] void Go() {}", "Key.None")]
    [InlineData("[Part] private partial TextBox? Box { get; } [OnKeyDown(nameof(Box), (Key)999)] void Go() {}", "defined WPF key")]
    [InlineData("[Part] private partial TextBox? Box { get; } [OnKeyDown(nameof(Box), Key.Return), OnKeyDown(nameof(Box), Key.Enter)] void Go() {}", "already registered")]
    [InlineData("[Part, PartEvent(\"KeyDown\", nameof(Go))] private partial TextBox? Box { get; } [OnKeyDown(nameof(Box), Key.Enter)] void Go(object o, KeyEventArgs e) {}", "already registered")]
    [InlineData("[DependencyProperty, VisualState(\"On\", \"Off\", Duration = -1)] public partial bool Active { get; set; }", "milliseconds")]
    [InlineData("[VisualState(\"On\", \"Off\")] public bool Active { get; set; }", "DependencyProperty")]
    [InlineData("[DependencyProperty, VisualState(\"On\", \"Off\")] public partial int Active { get; set; }", "bool")]
    [InlineData("[DependencyProperty, VisualState(\"On\", \"On\")] public partial bool Active { get; set; }", "distinct")]
    [InlineData("[DependencyProperty, VisualState(\"On\", \"\")] public partial bool Active { get; set; }", "names")]
    public void Rejects_invalid_parts_and_events(string members, string reason) =>
        CheckDiagnostic("[TemplatedControl] partial class C : Control { " + members + " }", reason);

    private static void CheckDiagnostic(string source, string reason)
    {
        var (_, result) = Compile(Imports + source);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TX2505", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage());
        Assert.True(diagnostic.Location.IsInSource);
    }
}
