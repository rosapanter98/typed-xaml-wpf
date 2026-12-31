using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Framework;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeStateStyleRuntimeTests
{
    private const string Source = """
        namespace NativePrepareFixture;
        public sealed class Loaded { public string Text => "ok"; }
        public sealed class LoadModel : System.ComponentModel.INotifyPropertyChanged {
          public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          public System.Threading.Tasks.Task<Loaded>? Load { get; set; }
          public bool Flag { get; set; }
        }
        """;

    [Theory]
    [InlineData("<CheckBox Disabled.Opacity=\"0.5\" />")]
    [InlineData("<Label Disabled.Opacity=\"0.5\" />")]
    [InlineData("<TextBlock Disabled.Opacity=\"0.5\" />")]
    [InlineData("<Border Disabled.Opacity=\"0.5\" />")]
    public void State_setters_extend_an_implicit_style_and_still_load_without_one(string markup) => OnSta(() =>
    {
        var element = Load(markup);
        if (element is Border) { ((StackPanel)element.Parent).IsEnabled = false; Assert.Equal(0.5, element.Opacity); return; }
        var prepared = Prepared(markup);
        // Declare the implicit style above the element, as an application dictionary would.
        prepared.AddFirst(new XElement(Presentation + "StackPanel.Resources",
            new XElement(Presentation + "Style", new XAttribute("TargetType", element.GetType().Name),
                new XElement(Presentation + "Setter", new XAttribute("Property", "FontSize"), new XAttribute("Value", "33")))));
        var styled = Parse(prepared);
        Assert.Equal(33.0, styled.GetValue(System.Windows.Documents.TextElement.FontSizeProperty));
        styled.IsEnabled = false;
        Assert.Equal(0.5, styled.Opacity);
    });

    [Theory]
    [InlineData("ToolBar", "Button")]
    [InlineData("ToolBar", "ToggleButton")]
    [InlineData("ToolBar", "Separator")]
    [InlineData("Menu", "Separator")]
    [InlineData("StatusBar", "Separator")]
    public void State_setters_keep_the_style_that_a_container_gives_its_items(string container, string item) => OnSta(() =>
    {
        var host = (ItemsControl)Load($"<{container}><{item} /><{item} Disabled.Opacity=\"0.5\" /></{container}>");
        host.Measure(new Size(400, 200));
        host.Arrange(new Rect(0, 0, 400, 200));
        host.UpdateLayout();
        var plain = (Control)host.Items[0];
        var state = (Control)host.Items[1];
        Assert.NotNull(plain.Template);
        Assert.Same(plain.Template, state.Template);
        state.IsEnabled = false;
        Assert.Equal(0.5, state.Opacity);
    });

    [Fact]
    public void State_setters_in_a_template_ignore_implicit_text_styles_around_it() => OnSta(() =>
    {
        var panel = (StackPanel)Load("""
            <StackPanel>
              <StackPanel.Resources><Style TargetType="TextBlock"><Setter Property="FontSize" Value="33" /></Style></StackPanel.Resources>
              <TextBlock Disabled.Opacity="0.5" />
              <ContentControl><ContentControl.ContentTemplate><DataTemplate><TextBlock Disabled.Opacity="0.5" /></DataTemplate></ContentControl.ContentTemplate></ContentControl>
            </StackPanel>
            """);
        Assert.Equal(33.0, ((TextBlock)panel.Children[0]).FontSize);
        var content = (TextBlock)((ContentControl)panel.Children[1]).ContentTemplate.LoadContent();
        Assert.NotEqual(33.0, content.FontSize);
    });

    [Fact]
    public void An_exit_animation_returns_to_the_value_beneath_it()
    {
        var animations = Prepared("""
            <ToggleButton Background="Red" Checked.Background="Green" Disabled.Background="Blue" Transition="150ms" />
            """).Descendants(Presentation + "ColorAnimation").ToArray();
        Assert.Equal(["Green", null, "Blue", null], animations.Select(item => (string?)item.Attribute("To")));
    }

    [Theory]
    [InlineData("<Border Hover.Background=\"Red\"><Border.Background>Blue</Border.Background></Border>")]
    [InlineData("<Border Background=\"{TemplateBinding Background}\" Hover.Background=\"Red\" />")]
    [InlineData("<CheckBox Disabled.IsMouseOver=\"True\" />")]
    [InlineData("<CheckBox Disabled.Bogus=\"1\" />")]
    [InlineData("<CheckBox Disabled.Click=\"Run\" />")]
    [InlineData("<CheckBox Disabled.Style=\"{x:Null}\" />")]
    public void State_setters_without_an_effect_are_reported(string markup) =>
        NativeTestSchema.Prepare(markup, dataType: "local:LoadModel", extraSource: Source, implicitProperties: true)
            .AssertFailure("TX0226");

    [Fact]
    public void An_owner_qualified_base_value_moves_into_the_style() => OnSta(() =>
    {
        foreach (var markup in new[] { "<Border Border.Background=\"Blue\" Disabled.Background=\"Red\" />",
                     "<CheckBox Control.Background=\"Blue\" Disabled.Background=\"Red\" />" })
        {
            var element = Load(markup);
            Assert.Equal(Colors.Blue, Background());
            element.IsEnabled = false;
            Assert.Equal(Colors.Red, Background());
            Color Background() => ((SolidColorBrush)element.GetValue(Panel.BackgroundProperty)).Color;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Await_observes_only_the_current_task_and_preserves_legacy_cancellation(bool separate)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="Load">
                <wx:Loading><TextBlock Text="Loading" /></wx:Loading>
                <wx:Error><TextBlock Text="Retry" /></wx:Error>
            """ + (separate ? """<wx:Canceled><TextBlock Text="{wx:Bind Caption}" /></wx:Canceled>""" : "") + """
                <wx:Loaded><TextBlock Text="Done" /></wx:Loaded>
            </wx:Await>
            """, dataType: "local:Request", extraSource: """
            using System.Threading.Tasks;
            namespace NativePrepareFixture;
            public sealed class Request : Model
            {
                public string Caption => "Stopped";
                public TaskCompletionSource<string> Pending { get; } = new();
                public Task<string> Load => Pending.Task;
            }
            """);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        NativeDirectView.RunOnSta(() =>
        {
            var (assembly, view) = NativeDirectView.LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.Request")!;
            var host = Assert.IsType<ContentControl>(view.Content);
            TaskCompletionSource<string> Start()
            {
                view.DataContext = Activator.CreateInstance(type);
                Check("Loading");
                return (TaskCompletionSource<string>)type.GetProperty("Pending")!.GetValue(view.DataContext)!;
            }
            void Check(string expected)
            {
                host.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                host.ApplyTemplate();
                Assert.Equal(expected, Assert.IsType<TextBlock>(VisualTreeHelper.GetChild(host, 0)).Text);
            }
            var previous = Start();
            var current = Start();
            previous.SetCanceled();
            Check("Loading");
            current.SetCanceled();
            Check(separate ? "Stopped" : "Retry");
            Assert.Equal(TaskStatus.Canceled, host.Tag);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void An_explicit_canceled_branch_is_distinct_from_faults_and_can_return_to_loading(bool loading, bool error) => OnSta(() =>
    {
        var host = (ContentControl)Load("<wx:Await Task=\"Load\">" +
            (loading ? "<wx:Loading><TextBlock Text=\"Loading\" /></wx:Loading>" : "") +
            (error ? "<wx:Error><TextBlock Text=\"Retry\" /></wx:Error>" : "") +
            "<wx:Canceled><TextBlock Text=\"Canceled\" /></wx:Canceled>" +
            "<wx:Loaded><TextBlock Text=\"Done\" /></wx:Loaded></wx:Await>");
        Check(TaskStatus.Running, loading ? "Loading" : null);
        Check(TaskStatus.Canceled, "Canceled");
        Check(TaskStatus.Running, loading ? "Loading" : null);
        Check(TaskStatus.Faulted, error ? "Retry" : null);
        Check(TaskStatus.Canceled, "Canceled");
        void Check(TaskStatus status, string? expected)
        {
            host.Tag = status;
            Assert.Equal(expected is null ? Visibility.Collapsed : Visibility.Visible, host.Visibility);
            if (expected is null) return;
            host.ApplyTemplate();
            Assert.Equal(expected, ((TextBlock)VisualTreeHelper.GetChild(host, 0)).Text);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Await_leaves_loading_when_the_task_fails_or_is_cancelled(bool hasError) => OnSta(() =>
    {
        var host = (ContentControl)Load("<wx:Await Task=\"{wx:Bind Load}\"><wx:Loading><TextBlock Text=\"Loading\" /></wx:Loading>" +
            (hasError ? "<wx:Error><TextBlock Text=\"Failed\" /></wx:Error>" : "") +
            "<wx:Loaded><TextBlock Text=\"Done\" /></wx:Loaded></wx:Await>");
        Assert.Equal("Loading", Text());
        foreach (var status in new[] { TaskStatus.Faulted, TaskStatus.Canceled })
        {
            host.Tag = status;
            if (hasError) Assert.Equal("Failed", Text());
            else Assert.Equal(Visibility.Collapsed, host.Visibility);
            host.Tag = TaskStatus.Running;
            Assert.Equal("Loading", Text());
            Assert.Equal(Visibility.Visible, host.Visibility);
        }
        string Text()
        {
            host.ApplyTemplate();
            return ((TextBlock)VisualTreeHelper.GetChild(host, 0)).Text;
        }
    });

    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;
    private static FrameworkElement Load(string markup) => Parse(Prepared(markup));
    private static FrameworkElement Parse(XElement panel) =>
        (FrameworkElement)Assert.IsType<StackPanel>(XamlReader.Parse(panel.ToString())).Children[0];

    private static XElement Prepared(string markup)
    {
        var fixture = NativeTestSchema.Prepare("<StackPanel>" + markup + "</StackPanel>", dataType: "local:LoadModel",
            extraSource: Source, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var panel = root.Descendants(Presentation + "StackPanel").First();
        foreach (var prefix in root.Attributes().Where(item => item.IsNamespaceDeclaration))
            panel.SetAttributeValue(prefix.Name, prefix.Value);
        // Generated bindings need the compiled view. These tests drive their targets directly.
        panel.Descendants().Attributes().Where(item => item.Value.StartsWith("{__wxsg", StringComparison.Ordinal)).Remove();
        return panel;
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
