using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Generator;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTypedXamlNamespaceTests
{
    [Fact]
    public void Public_diagnostic_codes_remain_unique_and_keep_their_default_severity()
    {
        var descriptors = new WpfNativeDesignTimeAnalyzer().SupportedDiagnostics
            .Concat(new WpfMigrationAnalyzer().SupportedDiagnostics)
            .ToDictionary(rule => rule.Id, StringComparer.Ordinal);
        Assert.All(descriptors.Keys, id => Assert.Matches("^TX[0-9]{4}$", id));

        // Additional rules are fine. Existing IDs are used in project settings and build logs.
        Check(DiagnosticSeverity.Error,
            "TX0001 TX0101 TX0102 TX0103 TX0200 TX0201 TX0202 TX0204 TX0205 TX0212 TX0213 TX0214 " +
            "TX0215 TX0216 TX0217 TX0218 TX0220 TX0221 TX0222 TX0223 TX0225 TX0226 TX0227 TX0229 " +
            "TX0232 TX0233 TX0234 TX0238 TX0239 TX0240 TX0242 TX0243 TX0248 TX0249 TX0313 TX0314 TX0705");
        Check(DiagnosticSeverity.Warning, "TX0210 TX0219 TX0224 TX0228 TX0230 TX0231 TX0244 TX0245 TX0246 TX0247");
        Check(DiagnosticSeverity.Info, "TX0241 TX0700 TX0701 TX0702 TX0703 TX0704");

        void Check(DiagnosticSeverity severity, string ids)
        {
            foreach (var id in ids.Split(' '))
            {
                var rule = Assert.Contains(id, descriptors);
                Assert.True(rule.IsEnabledByDefault, id);
                Assert.Equal(severity, rule.DefaultSeverity);
                var anchor = id.StartsWith("TX07", StringComparison.Ordinal)
                    ? "Migration.md#migration-diagnostics"
                    : "Diagnostics.md#" + id.ToLowerInvariant();
                Assert.EndsWith(anchor, rule.HelpLinkUri, StringComparison.Ordinal);
            }
        }
    }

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

    [Theory]
    [InlineData("DataGrid.RowType")]
    [InlineData("Grid.RowType")]
    public void Editor_row_types_are_used_for_columns_and_removed_from_prepared_xaml(string name)
    {
        const string typedXaml = "urn:typed-xaml";
        var fixture = NativeTestSchema.Prepare(
            $$"""
            <DataGrid tx:{{name}}="local:ChildModel" xmlns:tx="urn:typed-xaml">
                <DataGrid.Columns>
                    <DataGridTextColumn Binding="{tx:Bind Name}" />
                </DataGrid.Columns>
            </DataGrid>
            """, dataType: null);

        var declaration = Assert.Single(fixture.ParseOriginal().RootObject.ChildObjects.Single().PropertyAssignments);
        Assert.Equal((name, typedXaml, "local:ChildModel"),
            (declaration.PropertyName, declaration.XmlNamespace, declaration.Value));
        Assert.True(declaration.IsAttached);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ChildModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Empty(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes(XName.Get(name, typedXaml)));
    }

    [Theory]
    [InlineData("DataGrid", "local:MissingModel", "TX0200")]
    [InlineData("Border", "local:ChildModel", "TX0218")]
    public void The_editor_row_type_alias_keeps_type_and_scope_diagnostics(string element, string rowType, string id)
    {
        var fixture = NativeTestSchema.Prepare($"<{element} wx:DataGrid.RowType=\"{rowType}\" />");
        fixture.AssertFailure(id);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.Id == id);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(element.Length + 3, diagnostic.Column);
    }

    [Theory]
    [InlineData("RowType", "Grid.RowType")]
    [InlineData("RowType", "DataGrid.RowType")]
    [InlineData("Grid.RowType", "DataGrid.RowType")]
    public void A_grid_cannot_declare_its_row_type_using_multiple_spellings(string first, string second)
    {
        var fixture = NativeTestSchema.Prepare($"""<DataGrid wx:{first}="local:Model" wx:{second}="local:Model" />""");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics,
            diagnostic => diagnostic.Message.Contains("only once per DataGrid", StringComparison.Ordinal));
    }
}
