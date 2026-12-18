using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormReadOnlyTests
{
    [Theory]
    [InlineData("{wx:Bind Flag}")]
    [InlineData("{wx:Not Flag}")]
    public void Form_uses_the_native_inherited_read_only_property(string markup)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <StackPanel wx:Form.IsTextReadOnly="{markup}">
              <TextBox Text="Can copy" />
              <TextBox IsReadOnly="False" />
            </StackPanel>
            """, declarations: """wx:Scope.DefaultBindMode="TwoWay" """);
        fixture.AssertSuccess(1);
        var panel = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Single(x => x.Name.LocalName == "StackPanel");
        Assert.Contains(panel.Attributes(), a => a.Name.LocalName.EndsWith(".IsReadOnly", System.StringComparison.Ordinal)
            && a.Name.NamespaceName == "clr-namespace:NativePrepareFixture");
        Assert.Null(panel.Elements().First().Attribute("IsReadOnly"));
        Assert.Equal("False", (string?)panel.Elements().Last().Attribute("IsReadOnly"));
    }

    [Fact]
    public void Former_form_name_points_to_the_text_only_policy()
    {
        var fixture = NativeTestSchema.Prepare("""<StackPanel wx:Form.IsReadOnly="True" />""");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0218" &&
            diagnostic.Message.Contains("tx:Form.IsTextReadOnly", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<StackPanel wx:Form.IsTextReadOnly='{wx:Bind Name}' />")]
    [InlineData("<Grid wx:Form.IsTextReadOnly='{wx:Bind MissingFlag}' />")]
    [InlineData("<Border wx:Form.IsTextReadOnly='sometimes' />")]
    [InlineData("<TextBox wx:Form.IsTextReadOnly='True' IsReadOnly='False' />")]
    public void Invalid_form_options_report_the_original_attribute(string body)
    {
        var fixture = NativeTestSchema.Prepare(body);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Line == 2 && d.Column == body.IndexOf("wx:", System.StringComparison.Ordinal) + 1);
    }
}
