using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSearchableTests
{
    [Theory]
    [InlineData("wx:ComboBox.Searchable", false)]
    [InlineData("Searchable", true)]
    public void Combo_search_emits_a_control_local_helper(string property, bool shorthand)
    {
        var fixture = NativeTestSchema.Prepare($"<ComboBox {property}='True' />", implicitProperties: shorthand);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        var attached = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes(),
            attribute => attribute.Name.LocalName.EndsWith(".Searchable", StringComparison.Ordinal));
        Assert.Equal("clr-namespace:NativePrepareFixture", attached.Name.NamespaceName);
        Assert.Equal("True", attached.Value);
    }

    [Theory]
    [InlineData("<ComboBox wx:ComboBox.Searchable='Sometimes' />")]
    [InlineData("<ListBox wx:ComboBox.Searchable='True' />")]
    public void Invalid_search_options_are_reported(string markup) =>
        NativeTestSchema.Prepare(markup).AssertFailure("TX0218");
}
