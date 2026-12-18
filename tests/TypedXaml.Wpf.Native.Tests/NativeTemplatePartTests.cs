using System;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTemplatePartTests
{
    private const string Controls = """
        using System.Windows;
        using System.Windows.Controls;
        namespace TypedXaml.Wpf
        {
            [System.AttributeUsage(System.AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
            internal sealed class RequiredPartAttribute : System.Attribute
            {
                public RequiredPartAttribute(string name) { }
            }
        }
        namespace NativePrepareFixture
        {
            [TemplatePart(Name = "PART_Editor", Type = typeof(TextBox))]
            [TemplatePart(Name = "PART_Clear", Type = typeof(Button))]
            [TypedXaml.Wpf.RequiredPart("PART_Editor")]
            public class SearchBox : Control { }
            public class DerivedSearchBox : SearchBox { }
            public class Editor : TextBox { }
        }
        """;

    [Theory]
    [InlineData("x:Name", "PART_Editor", "TextBox")]
    [InlineData("Name", "PART_Clear", "Button")]
    public void Reports_wrong_required_or_optional_type_at_the_authored_name(string attribute, string name, string expected)
    {
        var fixture = Template($$"""
            <Grid>
              <Border {{attribute}}="{{name}}" />
              {{(name == "PART_Clear" ? "<TextBox Name='PART_Editor'/>" : "")}}
            </Grid>
            """);
        fixture.AssertFailure("TX0238");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Contains("Border", error.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[error];
        Assert.Equal(name, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Inherited_required_part_accepts_a_subclass_and_optional_part_may_be_omitted()
    {
        Template("""
            <Grid><Grid.Children><local:Editor x:Name="PART_Editor"/></Grid.Children></Grid>
            """).AssertSuccess(0);
    }

    [Fact]
    public void Nested_template_and_resources_do_not_satisfy_the_outer_contract()
    {
        var fixture = Template("""
            <Grid>
              <Grid.Resources><TextBox x:Key="Spare" x:Name="PART_Editor"/></Grid.Resources>
              <ContentControl>
                <ContentControl.ContentTemplate>
                  <DataTemplate><TextBox x:Name="PART_Editor"/></DataTemplate>
                </ContentControl.ContentTemplate>
              </ContentControl>
            </Grid>
            """);
        fixture.AssertFailure("TX0238");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains("PART_Editor", error.Message, StringComparison.Ordinal);
        Assert.Contains("ControlTemplate", fixture.Input.Text.Split('\n')[error.Line - 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Classless_compact_template_reads_required_contract_from_a_referenced_assembly()
    {
        var reference = NativeTestSchema.ControlReference("SearchControls", Controls);
        var schema = NativeTestSchema.Prepare("", reference: reference);
        var input = new XamlFileInput("Theme.xaml", "Theme.xaml", "Page", $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:wx="urn:typed-xaml" xmlns:c="clr-namespace:NativePrepareFixture;assembly=SearchControls">
              <wx:Template x:Key="Search" TargetType="{x:Type c:SearchBox}"><Grid/></wx:Template>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        var error = Assert.Single(result.Diagnostics, d => d.Id == "TX0238");
        Assert.True(error.IsError);
        Assert.Contains("PART_Editor", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Source_part_attribute_works_before_component_metadata_is_emitted()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <ControlTemplate x:Key="Search" TargetType="local:SearchBox"><Grid/></ControlTemplate>
            </UserControl.Resources>
            """, extraSource: """
            namespace TypedXaml.Wpf
            {
                internal sealed class TemplatedControlAttribute : System.Attribute { }
                internal sealed class PartAttribute : System.Attribute
                {
                    public PartAttribute(string? name = null) { }
                    public bool Required { get; set; }
                }
            }
            namespace NativePrepareFixture
            {
                [TypedXaml.Wpf.TemplatedControl]
                public class SearchBox : System.Windows.Controls.Control
                {
                    [TypedXaml.Wpf.Part(Required = true)]
                    private System.Windows.Controls.TextBox? Editor => null;
                }
            }
            """);
        fixture.AssertFailure("TX0238");
        Assert.Contains("PART_Editor", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    private static NativeFixture Template(string body) => NativeTestSchema.Prepare($$"""
        <UserControl.Resources>
          <ControlTemplate x:Key="Search" TargetType="local:DerivedSearchBox">
            {{body}}
          </ControlTemplate>
        </UserControl.Resources>
        """, extraSource: Controls);
}
