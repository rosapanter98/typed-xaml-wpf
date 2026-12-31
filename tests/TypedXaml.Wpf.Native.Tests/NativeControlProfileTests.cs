using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeControlProfileTests
{
    private const string Owner = "global::__ProfileSupport";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_expression_reports_the_current_arm_failure_and_reentrant_result_without_getter_replay(bool active)
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!)!;
            view.DataContext = model;
            Drain();
            var display = (TextBlock)view.FindName("Display");
            JsonElement Site() => Assert.Single(Explain(assembly, display, TextBlock.TextProperty)
                .GetProperty("bindings").EnumerateArray());
            Assert.Empty(Explain(assembly, display, UIElement.IsEnabledProperty).GetProperty("bindings").EnumerateArray());
            var first = Site();
            Assert.Equal("direct", first.GetProperty("engine").GetString());
            Assert.Equal("false", first.GetProperty("branch").GetString());
            Assert.Equal("success", first.GetProperty("state").GetString());
            Assert.Equal("expression", first.GetProperty("member").GetString());
            Assert.Equal("Views/Prepared.xaml", first.GetProperty("file").GetString());
            Assert.Equal(2, first.GetProperty("line").GetInt32());
            Assert.Matches("^[a-f0-9]{64}$", first.GetProperty("documentHash").GetString());
            model.Reset();
            var describe = Method<Func<FrameworkElement, DependencyProperty, string>>(assembly, "Describe");
            var summary = describe(display, TextBlock.TextProperty);
            Assert.Contains("Display.Text", summary);
            Assert.Contains("branch false", summary);
            Assert.Contains("Prepared.xaml(2,", summary);
            Assert.Equal(0, (int)model.Decisions);
            Assert.Equal(0, (int)model.Reads);
            model.Latest = 974152;
            Assert.Equal(active ? 0 : 1, (int)model.Decisions);
            model.Reset();
            model.Fail = true;
            model.IsLive = true;
            Assert.Equal("failed", Site().GetProperty("state").GetString());
            Assert.Equal("true", Site().GetProperty("branch").GetString());
            Assert.Equal(1, (int)model.Decisions);
            Assert.Equal(1, (int)model.Reads);
            model.Fail = false;
            model.DuringLatest = new Action(() => model.IsLive = false);
            model.Latest = 974153;
            Assert.Equal("20", display.Text);
            Assert.Equal("false", Site().GetProperty("branch").GetString());
            Assert.Equal("success", Site().GetProperty("state").GetString());
            model.IsLive = true;
            Assert.Equal("974153", display.Text);
            model.Reset();
            var file = Path.GetTempFileName();
            try
            {
                Method<Action<FrameworkElement, DependencyProperty, string>>(assembly, "SaveExplanation")(
                    display, TextBlock.TextProperty, file);
                var saved = File.ReadAllText(file);
                Assert.Equal(Explain(assembly, display, TextBlock.TextProperty).GetRawText(), saved);
                Assert.DoesNotContain("974153", saved);
                Assert.DoesNotContain("FormatException", saved);
                Assert.Equal(0, (int)model.Decisions);
                Assert.Equal(0, (int)model.Reads);
            }
            finally { File.Delete(file); }
            view.DataContext = null;
            Assert.Empty(Explain(assembly, display, TextBlock.TextProperty).GetProperty("bindings").EnumerateArray());
        }, """<TextBlock x:Name="Display" Text="{= IsLive ? Latest : Frozen}" />""",
            DirectExpressionBranchTests.Source, "local:Reading", active);
    }

    [Fact]
    public void Two_controls_from_one_template_do_not_share_their_last_branch()
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            var template = ((ItemsControl)view.Content).ItemTemplate;
            var first = (StackPanel)template.LoadContent();
            var second = (StackPanel)template.LoadContent();
            var modelType = assembly.GetType("NativePrepareFixture.Reading")!;
            dynamic model = Activator.CreateInstance(modelType)!;
            model.IsLive = true;
            first.DataContext = Activator.CreateInstance(modelType);
            second.DataContext = model;
            Drain();
            JsonElement Site(StackPanel parent) => Assert.Single(Explain(assembly, (Button)parent.Children[0],
                UIElement.IsEnabledProperty).GetProperty("bindings").EnumerateArray());
            Assert.Equal("false", Site(first).GetProperty("branch").GetString());
            Assert.Equal("true", Site(second).GetProperty("branch").GetString());
            Assert.Equal(Site(first).GetProperty("siteId").GetString(), Site(second).GetProperty("siteId").GetString());
            first.DataContext = BindingOperations.DisconnectedSource;
            Assert.Empty(Explain(assembly, (Button)first.Children[0], UIElement.IsEnabledProperty)
                .GetProperty("bindings").EnumerateArray());
            first.DataContext = model;
            Assert.Equal("true", Site(first).GetProperty("branch").GetString());
        }, """
            <ItemsControl>
              <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:Reading}">
                  <StackPanel><Button IsEnabled="{= IsLive &amp;&amp; Ready}" /></StackPanel>
                </DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, DirectExpressionBranchTests.Source, "local:Reading");
    }

    [Fact]
    public void Named_trigger_targets_follow_template_registration_even_when_a_sibling_takes_the_name()
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            var template = ((ItemsControl)view.Content).ItemTemplate;
            var presenter = new ContentPresenter
            {
                ContentTemplate = template,
                Content = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!)
            };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("Label", presenter);
            var peer = (TextBlock)template.FindName("Peer", presenter);
            var unrelated = (TextBlock)template.FindName("Other", presenter);
            Assert.Equal(0.5, label.Opacity);
            Assert.Equal(0.4, peer.Opacity);
            label.Name = "Renamed";
            unrelated.Name = "Label";
            peer.Name = "RenamedPeer";
            JsonElement.ArrayEnumerator Sites(TextBlock target) =>
                Explain(assembly, target, UIElement.OpacityProperty).GetProperty("bindings").EnumerateArray();
            Assert.Equal("true", Assert.Single(Sites(label)).GetProperty("branch").GetString());
            Assert.Equal("true", Assert.Single(Sites(peer)).GetProperty("branch").GetString());
            Assert.Empty(Sites(unrelated));
            presenter.Content = null;
            Drain();
            Assert.Empty(Sites(label));
            Assert.Empty(Sites(peer));
        }, """
            <ItemsControl>
              <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:Reading}">
                  <StackPanel>
                    <TextBlock x:Name="Label" />
                    <TextBlock x:Name="Peer" />
                    <TextBlock x:Name="Other" />
                  </StackPanel>
                  <DataTemplate.Triggers>
                    <DataTrigger Binding="{Bind IsLive}" Value="False">
                      <Setter TargetName="Label" Property="Opacity" Value="0.5"/>
                      <Setter TargetName="Peer" Property="Opacity" Value="0.4"/>
                    </DataTrigger>
                  </DataTemplate.Triggers>
                </DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, DirectExpressionBranchTests.Source, "local:Reading");
    }

    [Fact]
    public void OneTime_keeps_the_observation_across_reparenting_without_rereading_the_model()
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!)!;
            view.DataContext = model;
            using var host = new HwndSource(new HwndSourceParameters("Snapshot") { WindowStyle = 0 }) { RootVisual = view };
            Drain();
            var label = (TextBlock)view.Content;
            JsonElement.ArrayEnumerator Sites() => Explain(assembly, label, TextBlock.TextProperty)
                .GetProperty("bindings").EnumerateArray();
            Assert.Equal("direct", Assert.Single(Sites()).GetProperty("engine").GetString());
            host.RootVisual = null;
            model.Reset();
            model.Latest = 21;
            host.RootVisual = view;
            Drain();
            Assert.Equal("10", label.Text);
            Assert.Equal(0, (int)model.Reads);
            Assert.Single(Sites());
            view.DataContext = BindingOperations.DisconnectedSource;
            Assert.Empty(Sites());
            view.DataContext = model;
            Assert.Single(Sites());
            Assert.Equal(0, (int)model.Reads);
            view.DataContext = null;
            Assert.Empty(Sites());
        }, """<TextBlock Text="{Bind Latest, Mode=OneTime}"/>""", DirectExpressionBranchTests.Source, "local:Reading");
    }

    [Fact]
    public void Adapter_label_uses_the_generic_control_name_without_type_arguments()
    {
        Run((assembly, _) =>
        {
            var file = Path.GetTempFileName();
            try
            {
                Method<Action<string>>(assembly, "Save")(file);
                using var snapshot = JsonDocument.Parse(File.ReadAllText(file));
                var site = Assert.Single(snapshot.RootElement.GetProperty("bindings").EnumerateArray());
                Assert.Equal("Picker.Selected", site.GetProperty("target").GetString());
            }
            finally { File.Delete(file); }
        }, """<local:Picker wx:TypeArguments="local:ChildModel" Selected="{Bind Child}" />""", """
            using System.Windows;
            namespace NativePrepareFixture;
            public class Picker<T> : System.Windows.Controls.ComboBox
            {
                public static readonly DependencyProperty SelectedProperty =
                    DependencyProperty.Register(nameof(Selected), typeof(T), typeof(Picker<T>));
                public T Selected { get => (T)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
            }
            """, "local:Model", direct: false);
    }

    [Fact]
    public void Enabled_explanation_uses_the_attached_command_and_parameter_and_drops_replacements()
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Commands")!);
            Drain();
            var button = (Button)view.Content;
            JsonElement Enabled() => Explain(assembly, button, UIElement.IsEnabledProperty);
            var report = Enabled();
            var records = report.GetProperty("bindings").EnumerateArray().ToArray();
            Assert.Equal(2, records.Length);
            Assert.All(records, record =>
            {
                Assert.Equal("wpf", record.GetProperty("engine").GetString());
                Assert.Equal("attached", record.GetProperty("state").GetString());
                Assert.Equal(JsonValueKind.Null, record.GetProperty("branch").ValueKind);
            });
            Assert.EndsWith(".Command", records[0].GetProperty("target").GetString());
            Assert.EndsWith(".CommandParameter", records[1].GetProperty("target").GetString());
            Assert.DoesNotContain("secret", report.GetRawText());
            button.SetBinding(Button.CommandParameterProperty, new Binding { Source = "replacement" });
            Assert.Single(Enabled().GetProperty("bindings").EnumerateArray());
            BindingOperations.ClearBinding(button, Button.CommandProperty);
            Assert.Empty(Enabled().GetProperty("bindings").EnumerateArray());
        }, """<Button Content="secret" Command="{Bind Execute}" CommandParameter="{Bind Token}" />""", """
            namespace NativePrepareFixture;
            public sealed class Commands : Model
            {
                public System.Windows.Input.ICommand? Execute => null;
                public string Token => "secret parameter";
            }
            """, "local:Commands", direct: false);
    }

    [Fact]
    public void Debugger_reports_method_guard_outcomes_without_replaying_the_getter_or_the_command()
    {
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Invoice")!)!;
            view.DataContext = model;
            Drain();
            var save = (Button)view.FindName("Save");
            var describe = Method<Func<FrameworkElement, DependencyProperty, string>>(assembly, "Describe");
            Assert.False(save.IsEnabled);
            Check("method-rejected", "returned false for When");
            model.Decision = 1;
            Assert.True(save.Command.CanExecute(null));
            Check("method-accepted", "check passed");
            model.Decision = 2;
            Assert.False(save.Command.CanExecute(null));
            Check("method-failed", "could not evaluate When");

            view.DataContext = BindingOperations.DisconnectedSource;
            Drain();
            var readsBeforeInspection = (int)model.Reads;
            var recycled = Explain(assembly, save, UIElement.IsEnabledProperty);
            Assert.Empty(recycled.GetProperty("bindings").EnumerateArray());
            Assert.DoesNotContain("method-", recycled.GetRawText());
            Assert.DoesNotContain("could not evaluate When", describe(save, UIElement.IsEnabledProperty));
            Assert.Equal(readsBeforeInspection, (int)model.Reads);

            void Check(string expected, string detail)
            {
                var reads = (int)model.Reads;
                var summary = describe(save, UIElement.IsEnabledProperty);
                Assert.StartsWith("Save.IsEnabled = false", summary);
                Assert.Contains(detail, summary);
                Assert.DoesNotContain("unavailable.", summary);
                Assert.DoesNotContain("private", summary);
                var capture = Explain(assembly, save, UIElement.IsEnabledProperty);
                Assert.Contains(capture.GetProperty("causes").EnumerateArray(), item => item.GetProperty("code").GetString() == expected);
                Assert.Equal(reads, (int)model.Reads);
            }
        }, """<Button x:Name="Save" Command="{Call Submit(), When='CanSave'}" />""", """
            namespace NativePrepareFixture;
            public sealed class Invoice : Model
            {
                public int Reads { get; set; }
                public int Decision { get; set; }
                public bool CanSave
                {
                    get
                    {
                        Reads++;
                        return Decision == 2 ? throw new System.FormatException("private") : Decision == 1;
                    }
                }
                public void Submit() => throw new System.InvalidOperationException();
            }
            """, "local:Invoice");
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    internal static JsonElement Explain(Assembly assembly, FrameworkElement control, DependencyProperty property)
    {
        var explain = Method<Func<FrameworkElement, DependencyProperty, string>>(assembly, "Explain");
        using var json = JsonDocument.Parse(explain(control, property));
        return json.RootElement.Clone();
    }

    private static T Method<T>(Assembly assembly, string name) where T : Delegate =>
        assembly.GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler", true)!
            .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<T>();

    internal static JsonElement Capture(Assembly assembly)
    {
        var path = Path.GetTempFileName();
        try
        {
            Method<Action<string>>(assembly, "Save")(path);
            using var report = JsonDocument.Parse(File.ReadAllText(path));
            return report.RootElement.Clone();
        }
        finally { File.Delete(path); }
    }

    internal static void Run(Action<Assembly> test, string xaml = "<TextBlock Text='{wx:Bind Name}'/>",
        string source = "", string dataType = "local:Model") =>
        Run((assembly, _) => test(assembly), xaml, source, dataType);

    internal static void Run(Action<Assembly, string> test, string xaml, string source, string dataType,
        bool activeBranches = false, bool direct = true)
    {
        string[] defines = activeBranches
            ? ["DEBUG", "TYPEDXAML_WPF_BINDING_PROFILER", "TYPEDXAML_WPF_ACTIVE_BRANCHES"]
            : ["DEBUG", "TYPEDXAML_WPF_BINDING_PROFILER"];
        var fixture = NativeTestSchema.Prepare(xaml, dataType, extraSource: source, implicitExtensions: true, defines: defines);
        var compiler = new WpfNativeBindingCompiler(true, [], [], false, Owner, null, implicitExtensions: true)
            { DirectBindings = direct };
        var token = TestContext.Current.CancellationToken;
        var result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, token);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(Owner, result.BindingSupport);
        var parse = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(result.GeneratedSource, parse),
            CSharpSyntaxTree.ParseText(support, parse));
        using var image = new MemoryStream();
        var emit = compilation.Emit(image, cancellationToken: token);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        NativeDirectView.RunOnSta(() => test(assembly, result.PreparedXaml));
    }
}
