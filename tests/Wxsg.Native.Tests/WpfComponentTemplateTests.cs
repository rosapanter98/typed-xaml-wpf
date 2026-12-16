using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Xunit;
using static Wxsg.Native.Tests.WpfComponentGeneratorTests;

namespace Wxsg.Native.Tests;

public sealed class WpfComponentTemplateTests
{
    private const string Imports = """
        using TypedXaml.Wpf;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Controls.Primitives;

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
