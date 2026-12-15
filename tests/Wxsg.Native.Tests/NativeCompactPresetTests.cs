using System;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;
using XamlToCSharpGenerator.WPF.Parsing;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeCompactPresetTests
{
    private const string Headers = "xmlns='" + NativeTestSchema.Presentation + "' xmlns:x='" + NativeTestSchema.Xaml + "'";
    private const string Bind = "<TextBlock Text='{Bind Name}' />";

    [Fact]
    public void Namespace_free_view_resolves_a_project_model_and_both_extension_forms()
    {
        var compact = Prepare("<StackPanel Spacing='8'>" + Bind + "<TextBlock Text='{tx:Bind Name}' /></StackPanel>");
        compact.AssertSuccess(2);
        var root = XDocument.Parse(compact.Result.PreparedXaml).Root!;
        Assert.Equal(XName.Get("UserControl", NativeTestSchema.Presentation), root.Name);
        Assert.Equal("NativePrepareFixture.View", root.Attribute(XName.Get("Class", NativeTestSchema.Xaml))?.Value);
        Assert.Null(root.Attribute("DataType"));
        Assert.Null(root.Descendants().First().Attribute("Spacing"));

        var (document, _) = WpfBindingMigrationService.CreateParser(compact.Compilation, compact.Options).Parse(compact.Input);
        Assert.Equal("NativePrepareFixture.Model", document?.RootObject.DataType);
        var design = new WpfNativeDesignTimeCompiler { ImplicitProperties = true }
            .Prepare(compact.Input, compact.Compilation, compact.Options, TestContext.Current.CancellationToken);
        Assert.True(design.Success, string.Join(Environment.NewLine, design.Diagnostics));
    }

    [Theory]
    [InlineData("public", null)]
    [InlineData("internal", "internal")]
    public void Companion_view_supplies_class_to_both_WPF_and_the_editor(string visibility, string? modifier)
    {
        var fixture = Prepare(Bind);
        var input = fixture.Input with { Text = "<UserControl DataType='Model'>" + Bind + "</UserControl>" };
        var compilation = fixture.Compilation.AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            "namespace Different.Namespace { " + visibility + " partial class CustomerView : System.Windows.Controls.UserControl {} }",
            path: input.FilePath + ".cs"));
        var result = new WpfNativeBindingCompiler(true, true, true)
            .Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Id is "AXSG0002" or "TX0802");
        var root = XDocument.Parse(result.PreparedXaml).Root!;
        XNamespace x = NativeTestSchema.Xaml;
        Assert.Equal("Different.Namespace.CustomerView", (string?)root.Attribute(x + "Class"));
        Assert.Equal(modifier, (string?)root.Attribute(x + "ClassModifier"));
        var design = new WpfNativeDesignTimeCompiler { ImplicitProperties = true }
            .Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(design.Success, string.Join(Environment.NewLine, design.Diagnostics));
    }

    [Fact]
    public void Automatic_selection_can_omit_only_the_class_with_a_matching_companion()
    {
        var fixture = Prepare(Bind);
        var input = fixture.Input with { Text = "<Window " + Headers + "><Grid/></Window>" };
        var compilation = fixture.Compilation.AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            "namespace Demo { public partial class MainWindow : System.Windows.Window {} }",
            path: input.FilePath + ".cs"));
        bool HasCompanion(string path) => WpfCompactViewClass.HasCompanion(compilation, path);
        var compact = new WpfNativeXamlDiscovery(null, compact: true);
        Assert.True(compact.IsAutomaticCandidate(input.Text, false, out _, out _, input.FilePath, HasCompanion));
        Assert.False(compact.IsAutomaticCandidate(input.Text, false, out _, out _, "Other.xaml", HasCompanion));
        Assert.False(new WpfNativeXamlDiscovery(null).IsAutomaticCandidate(
            input.Text, false, out _, out _, input.FilePath, HasCompanion));

        var result = new WpfNativeBindingCompiler(true, true, true)
            .Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var root = XDocument.Parse(result.PreparedXaml).Root!;
        Assert.Equal("Demo.MainWindow", (string?)root.Attribute(XName.Get("Class", NativeTestSchema.Xaml)));
    }

    [Fact]
    public void Inferred_internal_class_does_not_displace_authored_diagnostic_spans()
    {
        var fixture = Prepare(Bind);
        var input = fixture.Input with
        {
            Text = "<UserControl xmlns:local='clr-namespace:NativePrepareFixture' DataType='Model'><DataGrid tx:DataGrid.RowType='local:Model'><Column Bind='Nmae'/></DataGrid></UserControl>"
        };
        var compilation = fixture.Compilation.AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            "namespace Example { internal partial class Editor : System.Windows.Controls.UserControl {} }",
            path: input.FilePath + ".cs"));
        var result = new WpfNativeBindingCompiler(true, true, true)
            .Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "TX0215");
        var span = result.DiagnosticSpans[diagnostic];
        Assert.Equal("Nmae", input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("partial class First : System.Windows.Window {}")]
    [InlineData("partial class One : System.Windows.Controls.UserControl {} partial class Two : System.Windows.Controls.UserControl {}")]
    public void Missing_or_ambiguous_companion_requires_an_explicit_class(string classes)
    {
        var fixture = Prepare(Bind);
        var input = fixture.Input with { Text = "<UserControl DataType='Model'>" + Bind + "</UserControl>" };
        var compilation = fixture.Compilation.AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
            "namespace Example { " + classes + " }", path: input.FilePath + ".cs"));
        var result = new WpfNativeBindingCompiler(true, true, true)
            .Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Id == "TX0236");
    }

    [Fact]
    public void An_ambiguous_short_name_requires_a_qualified_type()
    {
        const string other = "namespace Library { public sealed class Model { } }";
        var ambiguous = Prepare(Bind, extraSource: other);
        ambiguous.AssertFailure("TX0218");
        Assert.Contains(ambiguous.Result.Diagnostics, diagnostic => diagnostic.Message.Contains("More than one"));
        Prepare(Bind, "DataType='NativePrepareFixture.Model'", other).AssertSuccess(1);
        Prepare(Bind, "xmlns:vm='clr-namespace:NativePrepareFixture' DataType='vm:Model'", other).AssertSuccess(1);
    }

    [Theory]
    [InlineData("DataType='Unknown'")]
    [InlineData("DataType='Model' x:DataType='local:Model'")]
    [InlineData("DataType='Model' tx:Scope.DataType='local:Model'")]
    public void Invalid_root_annotation_does_not_reach_stock_markup_compilation(string declaration) =>
        Prepare(Bind, declaration).AssertFailure("TX0218");

    [Fact]
    public void Compact_respects_authored_namespaces_and_stock_template_metadata()
    {
        var view = Prepare("""
            <ItemsControl>
              <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:RowModel}"><TextBlock Text="{Binding Name}" /></DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, "DataType='Model' xmlns:tx='urn:unrelated' xmlns:local='clr-namespace:NativePrepareFixture'");
        view.AssertSuccess(0);
        var xml = XDocument.Parse(view.Result.PreparedXaml);
        Assert.Equal("{x:Type local:RowModel}", xml.Descendants(XName.Get("DataTemplate", NativeTestSchema.Presentation))
            .Single().Attribute("DataType")?.Value);
        Assert.Equal("urn:unrelated", xml.Root!.GetNamespaceOfPrefix("tx")?.NamespaceName);
    }

    [Theory]
    [InlineData("<Window x:Class='App.View' />", true)]
    [InlineData("<Page " + Headers + " x:Class='App.View' DataType='ViewModel' />", true)]
    [InlineData("<Window " + Headers + " x:Class='App.View' />", false)]
    [InlineData("<UserControl " + Headers + " x:Class='App.View'><DataTemplate DataType='Model'/></UserControl>", false)]
    [InlineData("<Custom " + Headers + " x:Class='App.View' DataType='Model' />", false)]
    [InlineData("<Window " + Headers + " x:Class='App.View' xmlns:tx='urn:other' Tag='{tx:Bind Name}'/>", false)]
    public void Selection_does_not_claim_stock_pages_without_compact_syntax(string source, bool expected)
    {
        Assert.False(new WpfNativeXamlDiscovery(null).IsAutomaticCandidate(source, false, out _, out _));
        Assert.Equal(expected, new WpfNativeXamlDiscovery(null, true, true, compact: true)
            .IsAutomaticCandidate(source, false, out _, out _));
    }

    [Fact]
    public void Compact_grid_matches_stock_grid_placement_with_spacing()
    {
        var view = Prepare("""
            <Grid Rows="Auto,*" Columns="120,*" RowSpacing="6" ColumnSpacing="8">
                <Grid.Children>
                    <TextBlock Row="1" Column="1" Text="{Bind Name}" />
                    <TextBlock Column="1" Text="Static" />
                </Grid.Children>
            </Grid>
            """);
        view.AssertSuccess(1);
        var xml = XDocument.Parse(view.Result.PreparedXaml);
        XNamespace wpf = NativeTestSchema.Presentation;
        var labels = xml.Descendants(wpf + "TextBlock").ToArray();
        Assert.Equal("2", labels[0].Attribute("Grid.Row")?.Value);
        Assert.Equal("2", labels[0].Attribute("Grid.Column")?.Value);
        Assert.Null(labels[1].Attribute("Grid.Row"));
        Assert.Equal("2", labels[1].Attribute("Grid.Column")?.Value);
        Assert.Equal(3, xml.Descendants(wpf + "RowDefinition").Count());
        Assert.Equal(3, xml.Descendants(wpf + "ColumnDefinition").Count());
    }

    [Fact]
    public void The_grid_does_not_take_real_child_properties()
    {
        var view = Prepare("<Grid><local:CustomBox Row='label' Column='1'/></Grid>",
            "xmlns:local='clr-namespace:NativePrepareFixture'", """
            namespace NativePrepareFixture
            {
                public class CustomBox : System.Windows.Controls.Button { public string Row { get; set; } = ""; }
            }
            """);
        view.AssertSuccess(0);
        var child = XDocument.Parse(view.Result.PreparedXaml).Descendants().Last();
        Assert.Contains(view.Result.Diagnostics, d => d.Id == "TX0235" && !d.IsError && d.Message.Contains("Grid.Row"));
        Assert.Equal("label", child.Attribute("Row")?.Value);
        Assert.Equal("1", child.Attribute("Grid.Column")?.Value);
    }

    [Theory]
    [InlineData("<Grid Rows='*' RowDefinitions='Auto'/>")]
    [InlineData("<Grid Columns='*' tx:Grid.Columns='Auto'/>")]
    [InlineData("<Grid><Button Row='1' Grid.Row='2'/></Grid>")]
    [InlineData("<Grid><Button Column='1' Cell='1,1'/></Grid>")]
    [InlineData("<Grid><Button Row='1,2'/></Grid>")]
    [InlineData("<Grid><Button Column='-1'/></Grid>")]
    public void Conflicting_or_invalid_grid_aliases_are_rejected(string body) =>
        Prepare(body).AssertFailure("TX0218");

    private static NativeFixture Prepare(string body, string declaration = "DataType='Model'", string extraSource = "")
    {
        var fixture = NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource);
        var input = fixture.Input with { Text = $"<UserControl x:Class='NativePrepareFixture.View' {declaration}>{body}</UserControl>" };
        var options = fixture.Options with { ImplicitProjectNamespacesEnabled = true };
        var result = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true)
            .Prepare(input, fixture.Compilation, options, TestContext.Current.CancellationToken);
        return new NativeFixture(fixture.Compilation, input, options, result);
    }
}
