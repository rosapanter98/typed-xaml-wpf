using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeRememberLayoutTests
{
    [Theory]
    [InlineData("wx:DataGrid.RememberLayout", false)]
    [InlineData("RememberLayout", true)]
    public void Layout_key_is_forwarded_to_a_view_local_grid_helper(string attribute, bool shorthand)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid {attribute}="Employees" wx:DataGrid.RowType="local:Model">
                <wx:Column Bind="Child.Name" Header="Employee" />
                <wx:Column Bind="Flag" />
            </DataGrid>
            """, implicitProperties: shorthand);
        fixture.AssertSuccess(2);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("DataGrid", NativeTestSchema.Presentation)).Single();
        var layout = Assert.Single(grid.Attributes(), a => a.Name.LocalName.EndsWith(".RememberLayout", StringComparison.Ordinal));
        Assert.Equal("clr-namespace:NativePrepareFixture", layout.Name.NamespaceName);
        Assert.Equal("Employees", layout.Value);
        Assert.Equal(["Child.Name", "Flag"], grid.Descendants().Attributes("SortMemberPath").Select(a => a.Value));
    }

    [Fact]
    public void Grid_layout_does_not_require_typed_rows_and_stays_opt_in()
    {
        var fixture = NativeTestSchema.Prepare("<DataGrid wx:DataGrid.RememberLayout='Employees' />", dataType: null);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        var plain = NativeTestSchema.Prepare("<DataGrid RememberLayout='Employees' />");
        plain.AssertSuccess(0);
        Assert.Equal("Employees", XDocument.Parse(plain.Result.PreparedXaml).Descendants().Attributes("RememberLayout").Single().Value);
    }

    [Theory]
    [InlineData("<DataGrid wx:DataGrid.RememberLayout='  ' />")]
    [InlineData("<DataGrid RememberLayout='{Binding Name}' />")]
    [InlineData("<DataGrid wx:DataGrid.RememberLayout='{StaticResource Key}' />")]
    [InlineData("<DataGrid wx:DataGrid.RememberLayout='One' RememberLayout='Two' />")]
    [InlineData("<ListView wx:DataGrid.RememberLayout='Employees' />")]
    public void Layout_needs_one_literal_key_on_a_grid(string markup) =>
        NativeTestSchema.Prepare(markup, implicitProperties: true).AssertFailure("TX0218");

    [Fact]
    public void Remember_layout_emits_csharp9_code_without_control_instantiation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid RememberLayout="Employees" wx:DataGrid.RowType="local:Model">
                <Column Bind="Child.Name" Header="Employee" />
                <Column Bind="Flag" />
            </DataGrid>
            """, implicitProperties: true);
        fixture.AssertSuccess(2);
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Layout9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)));
    }
}
