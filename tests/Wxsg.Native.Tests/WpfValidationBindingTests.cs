using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class WpfValidationBindingTests
{
    private const string Model = """
        namespace NativePrepareFixture;
        public interface IForm : System.ComponentModel.INotifyDataErrorInfo
        {
            string Email { get; }
        }

        public sealed class Form : IForm
        {
            public string Email { get; set; } = "";
            public string Password { private get; set; } = "";
            public static string StaticValue => "";
            bool System.ComponentModel.INotifyDataErrorInfo.HasErrors => false;
            System.Collections.IEnumerable System.ComponentModel.INotifyDataErrorInfo.GetErrors(string? propertyName)
                => System.Array.Empty<object>();
            event System.EventHandler<System.ComponentModel.DataErrorsChangedEventArgs>?
                System.ComponentModel.INotifyDataErrorInfo.ErrorsChanged
            { add { } remove { } }
        }
        """;

    [Theory]
    [InlineData("local:Form")]
    [InlineData("local:IForm")]
    public void Native_wires_error_text_and_visibility_to_the_typed_source(string dataType)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Error Email}" Visibility="{wx:Visible HasError(Email)}" />
              <TextBlock Text="{wx:Error Path=Email, FallbackValue=Unavailable}"
                         Visibility="{wx:Visible HasError(Email), Hidden=True}" />
            </StackPanel>
            """, dataType: dataType, extraSource: Model);
        fixture.AssertSuccess(4);
        Assert.DoesNotContain("{wx:Error", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("HasError(", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Unavailable", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Text", "{wx:Error Emali}", "local:Form")]
    [InlineData("Visibility", "{wx:Visible HasError(Emali)}", "local:Form")]
    [InlineData("Text", "{wx:Error Password}", "local:Form")]
    [InlineData("Text", "{wx:Error StaticValue}", "local:Form")]
    [InlineData("Text", "{wx:Error Email.Length}", "local:Form")]
    [InlineData("Text", "{wx:Error Email}", "local:Model")]
    [InlineData("Text", "{wx:Error Email, ElementName=Another}", "local:Form")]
    [InlineData("Text", "{wx:Visible HasError(Email)}", "local:Form")]
    [InlineData("Visibility", "{wx:Error Email}", "local:Form")]
    public void Invalid_validation_checks_point_to_the_authored_attribute(string property, string markup, string dataType)
    {
        var fixture = NativeTestSchema.Prepare($"""<TextBlock {property}="{markup}" />""",
            dataType: dataType, extraSource: Model);
        fixture.AssertFailure("TX0201");
        XNamespace wpf = NativeTestSchema.Presentation;
        var attribute = (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(wpf + "TextBlock").Single().Attribute(property)!;
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, finding => finding.Id == "TX0201");
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal(attribute.LineNumber, diagnostic.Line);
        Assert.Equal(attribute.LinePosition, diagnostic.Column);
    }
}
