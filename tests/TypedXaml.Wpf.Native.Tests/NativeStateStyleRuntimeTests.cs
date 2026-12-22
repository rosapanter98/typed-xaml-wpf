using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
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
    public void Base_values_that_would_defeat_a_state_are_reported(string markup) =>
        NativeTestSchema.Prepare(markup, dataType: "local:LoadModel", extraSource: Source, implicitProperties: true)
            .AssertFailure("TX0226");

    [Fact]
    public void An_owner_qualified_base_value_moves_into_the_style() => OnSta(() =>
    {
        var border = (Border)Load("<Border Border.Background=\"Blue\" Disabled.Background=\"Red\" />");
        Assert.Equal(Colors.Blue, ((SolidColorBrush)border.Background).Color);
        border.IsEnabled = false;
        Assert.Equal(Colors.Red, ((SolidColorBrush)border.Background).Color);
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
