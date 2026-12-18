using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeVisualStateTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly Lazy<MetadataReference> Controls = new(() =>
    {
        var (assembly, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            namespace FlyoutLibrary
            {
                [TemplatedControl]
                public partial class Flyout : System.Windows.Controls.Control
                {
                    [DependencyProperty, VisualState("Open", "Closed", Duration = 150)]
                    public partial bool IsOpen { get; set; }
                }
                public class DerivedFlyout : Flyout { }

                [TemplatedControl]
                public partial class PlainFlyout : System.Windows.Controls.Control
                {
                    [DependencyProperty, VisualState("Open", "Closed")]
                    public partial bool IsOpen { get; set; }
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        using var image = new MemoryStream();
        var emitted = assembly.WithAssemblyName("FlyoutControls").Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    });

    private const string Namespace = "xmlns:c=\"clr-namespace:FlyoutLibrary;assembly=FlyoutControls\"";
    private const string States = """<VisualState x:Name="Closed"/><VisualState Name="Open"/>""";

    [Theory]
    [InlineData("<VisualStateGroup><VisualState x:Name='Closed'/><VisualState x:Name='Opened'/></VisualStateGroup>")]
    [InlineData("<VisualStateGroup><VisualState x:Name='Closed'/></VisualStateGroup><VisualStateGroup><VisualState x:Name='Open'/></VisualStateGroup>")]
    public void Missing_or_split_inherited_pair_is_reported_at_the_root_groups(string groups)
    {
        var fixture = Template(groups);
        fixture.AssertFailure("TX0240");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains("Open", error.Message, StringComparison.Ordinal);
        Assert.Contains("Closed", error.Message, StringComparison.Ordinal);
        Assert.Contains("DerivedFlyout", error.Message, StringComparison.Ordinal);
        Assert.Contains("VisualStateManager.VisualStateGroups", fixture.Input.Text.Split('\n')[error.Line - 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Compact_dictionary_uses_referenced_control_duration_in_both_directions()
    {
        var schema = NativeTestSchema.Prepare("", reference: Controls.Value);
        var input = new XamlFileInput("Theme.xaml", "Theme.xaml", "Page", $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:wx="urn:typed-xaml" {{Namespace}}>
              <wx:Template x:Key="Flyout" TargetType="{x:Type c:Flyout}">
                <wx:When IsEnabled="False" Opacity="0.4"/>
                <Grid>
                  <VisualStateManager.VisualStateGroups>
                    <VisualStateGroup x:Name="Other"><VisualState x:Name="Idle"/></VisualStateGroup>
                    <VisualStateGroup x:Name="Popup">{{States}}</VisualStateGroup>
                  </VisualStateManager.VisualStateGroups>
                </Grid>
              </wx:Template>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var template = Assert.Single(XDocument.Parse(result.PreparedXaml).Descendants(Wpf + "ControlTemplate"));
        var transitions = template.Descendants(Wpf + "VisualTransition").ToArray();
        Assert.Equal(2, transitions.Length);
        Assert.Contains(transitions, t => (string?)t.Attribute("From") == "Open" && (string?)t.Attribute("To") == "Closed");
        Assert.Contains(transitions, t => (string?)t.Attribute("From") == "Closed" && (string?)t.Attribute("To") == "Open");
        Assert.All(transitions, transition =>
        {
            Assert.Equal("Popup", (string?)transition.Parent!.Parent!.Attribute(XName.Get("Name", NativeTestSchema.Xaml)));
            Assert.Equal(TimeSpan.FromMilliseconds(150),
                TimeSpan.Parse(transition.Attribute("GeneratedDuration")!.Value, CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public void Authored_transitions_take_precedence()
    {
        var fixture = Template($$"""
            <VisualStateGroup>
              <VisualStateGroup.Transitions><VisualTransition GeneratedDuration="0:0:1"/></VisualStateGroup.Transitions>
              <VisualStateGroup.States>{{States}}</VisualStateGroup.States>
            </VisualStateGroup>
            """);
        fixture.AssertSuccess(0);
        var transition = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "VisualTransition"));
        Assert.Equal("0:0:1", transition.Attribute("GeneratedDuration")!.Value);
    }

    [Theory]
    [InlineData("<VisualStateGroup><VisualState x:Name='Closed'/></VisualStateGroup>", "VisualStateManager.CustomVisualStateManager='{StaticResource Manager}'")]
    [InlineData("<VisualStateGroup><VisualState x:Name='Closed'/><StaticResource ResourceKey='HostState'/></VisualStateGroup>", "")]
    [InlineData("<VisualStateGroup><VisualState x:Name='Closed'/><VisualState Name='{StaticResource HostStateName}'/></VisualStateGroup>", "")]
    public void Custom_managers_and_unresolved_groups_are_left_to_Wpf(string groups, string attributes)
    {
        var fixture = Template(groups, attributes);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain("VisualTransition", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void No_duration_leaves_matching_states_without_generated_transitions()
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <UserControl.Resources>
              <ControlTemplate x:Key="Popup" TargetType="c:PlainFlyout">
                <Grid><VisualStateManager.VisualStateGroups>
                  <VisualStateGroup>{{States}}</VisualStateGroup>
                </VisualStateManager.VisualStateGroups></Grid>
              </ControlTemplate>
            </UserControl.Resources>
            """, declarations: Namespace, reference: Controls.Value);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain("VisualTransition", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Nested_groups_do_not_define_a_root_contract()
    {
        NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <ControlTemplate x:Key="Popup" TargetType="c:Flyout">
                <Grid><Border><VisualStateManager.VisualStateGroups>
                  <VisualStateGroup><VisualState x:Name="Closed"/></VisualStateGroup>
                </VisualStateManager.VisualStateGroups></Border></Grid>
              </ControlTemplate>
            </UserControl.Resources>
            """, declarations: Namespace, reference: Controls.Value).AssertSuccess(0);
    }

    [Fact]
    public void Implicit_template_checks_source_declaration_before_component_generation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <Template x:Key="Popup" TargetType="local:Flyout">
                <Grid><VisualStateManager.VisualStateGroups>
                  <VisualStateGroup><VisualState x:Name="Closed"/></VisualStateGroup>
                </VisualStateManager.VisualStateGroups></Grid>
              </Template>
            </UserControl.Resources>
            """, implicitProperties: true, extraSource: """
            namespace TypedXaml.Wpf
            {
                internal sealed class TemplatedControlAttribute : System.Attribute { }
                internal sealed class DependencyPropertyAttribute : System.Attribute { }
                internal sealed class VisualStateAttribute : System.Attribute
                {
                    public VisualStateAttribute(string whenTrue, string whenFalse) { }
                }
            }
            namespace NativePrepareFixture
            {
                [TypedXaml.Wpf.TemplatedControl]
                public class Flyout : System.Windows.Controls.Control
                {
                    [TypedXaml.Wpf.DependencyProperty, TypedXaml.Wpf.VisualState("Open", "Closed")]
                    public bool IsOpen { get; set; }
                }
            }
            """);
        fixture.AssertFailure("TX0240");
    }

    private static NativeFixture Template(string groups, string attributes = "") => NativeTestSchema.Prepare($$"""
        <UserControl.Resources>
          <ControlTemplate x:Key="Popup" TargetType="c:DerivedFlyout">
            <Grid {{attributes}}>
              <VisualStateManager.VisualStateGroups>{{groups}}</VisualStateManager.VisualStateGroups>
            </Grid>
          </ControlTemplate>
        </UserControl.Resources>
        """, declarations: Namespace, reference: Controls.Value);
}
