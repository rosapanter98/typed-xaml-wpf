using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeImagePhaseTests
{
    [Theory]
    [InlineData("<Image Phase='1' Source='{Binding Thumbnail}'/>")]
    [InlineData("<Image Source='{Binding Path=Thumbnail}' wx:Image.Phase='1'/>")]
    [InlineData("<ListBox><ListBox.ItemTemplate><DataTemplate><Image Phase='1' Source='{Binding Thumbnail}'/></DataTemplate></ListBox.ItemTemplate></ListBox>")]
    public void Phase_defers_only_the_source_binding(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var image = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("Image", NativeTestSchema.Presentation)).Single();
        Assert.Null(image.Attribute("Source"));
        Assert.Contains(image.Attributes(), a => a.Name.LocalName.EndsWith(".ImagePhase") && a.Value == "Thumbnail");
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("<Image Phase='2' Source='{Binding Thumbnail}'/>")]
    [InlineData("<Image Phase='1'/>")]
    [InlineData("<Image Phase='1' Source='photo.png'/>")]
    [InlineData("<Image Phase='1' Source='{Binding Product.Image}'/>")]
    [InlineData("<Image Phase='1' Source='{Binding Thumbnail, Mode=OneTime}'/>")]
    [InlineData("<Image Phase='1' Source='{Binding ElementName=Sibling}'/>")]
    [InlineData("<Image Phase='1' Source='{Binding Path=Thumbnail, Converter={StaticResource Scale}}'/>")]
    [InlineData("<TextBlock wx:Image.Phase='1'/>")]
    public void Unsupported_phase_requests_are_diagnosed(string body) =>
        NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true).AssertFailure("TX0218");

    [Fact]
    public void Ordinary_images_do_not_emit_phase_helpers()
    {
        var result = NativeTestSchema.Prepare("<Image Source='{Binding Thumbnail}'/>", dataType: null).Result;
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain("ImagePhase", result.GeneratedSource);
        Assert.Contains("{Binding Thumbnail}", result.PreparedXaml);
    }
}
