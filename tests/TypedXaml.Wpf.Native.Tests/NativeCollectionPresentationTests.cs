using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCollectionPresentationTests
{
    [Fact]
    public void Headers_are_split_only_on_request_and_preserve_acronyms()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid wx:DataGrid.RowType="local:Report">
                <Column Bind="ItemURLPath" AutoHeader="True"/>
                <Column Bind="ItemURLPath"/>
                <Column Bind="ItemURLPath" Header="Location"/>
            </DataGrid>
            """, implicitProperties: true,
            extraSource: "namespace NativePrepareFixture { public class Report { public string ItemURLPath => string.Empty; } }");
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var columns = XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Where(c => c.Name.LocalName == "DataGridTextColumn").ToArray();
        Assert.Equal(new[] { "Item URL Path", "ItemURLPath", "Location" }, columns.Select(c => c.Attribute("Header")!.Value));
        Assert.DoesNotContain("AutoHeader", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("QueryState", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("<ListBox LoadingText='Wait'/>")]
    [InlineData("<ListBox Loading='{Bind Name}'/>")]
    [InlineData("<DataGrid wx:Items.Loading='Maybe'/>")]
    [InlineData("<DataGrid wx:DataGrid.RowType='local:Model'><Column Bind='Name' AutoHeader='True' Header='Item'/></DataGrid>")]
    public void Reject_ambiguous_options(string body) =>
        NativeTestSchema.Prepare(body, implicitProperties: true, implicitExtensions: true).AssertFailure("TX0218");

    [Fact]
    public void Loading_accepts_a_typed_flag_without_query_helpers()
    {
        var result = NativeTestSchema.Prepare("""
            <ListView LoadingText="Please wait" Loading="{Bind Flag}" EmptyText="No rows"/>
            """, implicitProperties: true, implicitExtensions: true);
        Assert.True(result.Result.Success, string.Join("\n", result.Result.Diagnostics));
        Assert.Contains("GetLoadingText", result.Result.GeneratedSource);
        Assert.DoesNotContain("QueryState", result.Result.GeneratedSource);
        NativeFixture.AssertCompiles(result.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(result.Result.GeneratedSource)));
    }
}
