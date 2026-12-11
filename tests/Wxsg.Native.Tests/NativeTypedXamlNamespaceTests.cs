using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTypedXamlNamespaceTests
{
    [Fact]
    public void Namespace_owns_binding_and_expression_markers()
    {
        var fixture = NativeTestSchema.Prepare(
            """
            <StackPanel>
                <TextBlock Text="{tx:Bind Name}" />
                <TextBlock Text="{tx:Expression Name}" />
                <TextBlock Visibility="{tx:Visible Flag}" />
                <TextBlock><TextBlock.Text><PriorityBinding><tx:Bind Path="Name" /></PriorityBinding></TextBlock.Text></TextBlock>
            </StackPanel>
            """,
            declarations: "xmlns:tx=\"urn:typed-xaml\"");
        fixture.AssertSuccess(4);
        Assert.DoesNotContain("<tx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<TextBlock xmlns:legacy="urn:wxsg" Text="{legacy:Bind Name}" />""")]
    [InlineData("""<TextBlock xmlns:legacy="urn:wxsg" Text="{legacy:Expression Name}" />""")]
    [InlineData("""<DataGrid xmlns:legacy="urn:wxsg" legacy:RowType="local:Model" />""")]
    public void Retired_namespace_reports_a_migration_error_at_the_authored_declaration(string markup)
    {
        var fixture = NativeTestSchema.Prepare(markup);

        fixture.AssertFailure("TX0229");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(item => item.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Equal(markup.IndexOf("xmlns:legacy", StringComparison.Ordinal) + 1, error.Column);
        Assert.Contains("urn:typed-xaml", error.Message, StringComparison.Ordinal);
        Assert.Contains("Mode=OneWay", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Retired_namespace_is_rejected_in_native_even_with_sourcegen_precompile_disabled()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{legacy:Bind Name}" />""",
            declarations: "xmlns:legacy=\"urn:wxsg\" x:Precompile=\"false\"");

        fixture.AssertFailure("TX0229");
    }

    [Fact]
    public void Retired_assembly_namespace_mapping_reports_at_the_authored_usage()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{legacy:Bind Name}" />""",
            extraSource: """[assembly: System.Windows.Markup.XmlnsPrefix("urn:wxsg", "legacy")]""");
        fixture.AssertFailure("TX0229");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(item => item.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Contains("urn:typed-xaml", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<TextBlock Text="{legacy:Bind Name}" />""")]
    [InlineData("""<TextBlock><TextBlock.Text><legacy:Bind Path="Name" /></TextBlock.Text></TextBlock>""")]
    public void Conditional_retired_assembly_mapping_reports_at_the_authored_markup(string markup)
    {
        var fixture = NativeTestSchema.Prepare(markup,
            extraSource: """[assembly: System.Windows.Markup.XmlnsPrefix("urn:wxsg?ApiInformation.IsTypePresent('System.Windows.Controls.TextBlock')", "legacy")]""");

        fixture.AssertFailure("TX0229");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(item => item.IsError));
        Assert.Equal((fixture.Input.FilePath, 2), (error.FilePath, error.Line));
    }

    [Theory]
    [InlineData("MultiBinding")]
    [InlineData("PriorityBinding")]
    public void Collection_children_accept_aliases_and_explicit_modes(string collection)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <{collection}>
                        <wx:Bind Path="EditableName" />
                        <alias:Bind Path="Name" Mode="OneWay" />
                    </{collection}>
                </TextBox.Text>
            </TextBox>
            """,
            declarations: "xmlns:alias=\"urn:typed-xaml\"",
            dataType: "local:EditableModel",
            extraSource: """
                namespace NativePrepareFixture
                {
                    public class EditableModel : Model
                    {
                        public string EditableName { get; set; } = string.Empty;
                    }
                }
                """);

        fixture.AssertSuccess(2);
        Assert.Contains("Mode = global::System.Windows.Data.BindingMode.Default;", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("Mode = global::System.Windows.Data.BindingMode.OneWay;", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void The_editor_row_type_alias_is_parsed_used_for_columns_and_removed_from_prepared_xaml()
    {
        const string typedXaml = "urn:typed-xaml";
        var fixture = NativeTestSchema.Prepare(
            """
            <DataGrid tx:Grid.RowType="local:ChildModel" xmlns:tx="urn:typed-xaml">
                <DataGrid.Columns>
                    <DataGridTextColumn Binding="{tx:Bind Name}" />
                </DataGrid.Columns>
            </DataGrid>
            """, dataType: null);

        var declaration = Assert.Single(fixture.ParseOriginal().RootObject.ChildObjects.Single().PropertyAssignments);
        Assert.Equal(("Grid.RowType", typedXaml, "local:ChildModel"),
            (declaration.PropertyName, declaration.XmlNamespace, declaration.Value));
        Assert.True(declaration.IsAttached);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ChildModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Empty(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes(XName.Get("Grid.RowType", typedXaml)));
    }

    [Theory]
    [InlineData("DataGrid", "local:MissingModel", "TX0200")]
    [InlineData("Border", "local:ChildModel", "TX0218")]
    public void The_editor_row_type_alias_keeps_type_and_scope_diagnostics(string element, string rowType, string id)
    {
        var fixture = NativeTestSchema.Prepare($"<{element} wx:Grid.RowType=\"{rowType}\" />");
        fixture.AssertFailure(id);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.Id == id);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(element.Length + 3, diagnostic.Column);
    }

    [Fact]
    public void A_grid_cannot_declare_its_row_type_using_multiple_spellings()
    {
        var fixture = NativeTestSchema.Prepare("""<DataGrid wx:RowType="local:Model" wx:Grid.RowType="local:Model" />""");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics,
            diagnostic => diagnostic.Message.Contains("only once per DataGrid", StringComparison.Ordinal));
    }
}
