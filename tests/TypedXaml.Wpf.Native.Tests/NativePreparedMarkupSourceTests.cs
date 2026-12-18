using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public class NativePreparedMarkupSourceTests
{
    private static readonly XName XamlName = XNamespace.Get(NativeTestSchema.Xaml) + "Name";


    [Theory]
    [InlineData("")]
    [InlineData("Tag=\"Before\u2028After > &quot; test\"\n")]
    public void StockSyntaxSelectedForNative_PreservesObjectSourceCoordinates(string declarations)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox
                x:Name="QuantityField"
                Text="{Binding Name, Mode=TwoWay}" />

              <Button
                x:Name="SaveButton"
                Content="Save checkout" />
            </StackPanel>
            """, dataType: null, declarations: declarations);
        fixture.AssertSuccess(0);

        var authored = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml, LoadOptions.SetLineInfo);
        var authoredObjects = authored.Descendants().Where(element => element.Attribute(XamlName) is not null);
        var preparedObjects = prepared.Descendants().Where(element => element.Attribute(XamlName) is not null);
        Assert.Equal(authoredObjects.Select(Location), preparedObjects.Select(Location));

        static (string? Name, int Line, int Column) Location(XElement element)
        {
            var info = (IXmlLineInfo)element;
            return ((string?)element.Attribute(XamlName), info.LineNumber, info.LinePosition);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" wx:Spacing=\"4\"")]
    public void GeneratedBindingPagePreservesAuthoredElementCoordinates(string spacing)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel d:DesignWidth="300" d:DesignHeight="200"{{spacing}}>
              <TextBlock x:Name="Header" Text="Checkout preview" />
              <TextBox x:Name="BoundDraft" Text="{wx:Bind Name, Mode=OneWay, FallbackValue='a &amp; b'}" />
              <Button x:Name="Save" Content="Save &quot;draft&quot;" />
            </StackPanel>
            """, declarations: """
            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
            mc:Ignorable="d"
            """);
        fixture.AssertSuccess(1);

        var original = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml, LoadOptions.SetLineInfo);
        Assert.Equal(original.Root!.DescendantsAndSelf().Select(Position),
            prepared.Root!.DescendantsAndSelf().Select(Position));
        var path = prepared.Descendants().Single(element => (string?)element.Attribute(XamlName) == "BoundDraft");
        Assert.Contains("__WXSG_Binding_", (string?)path.Attribute("Text"), System.StringComparison.Ordinal);
        Assert.Equal(spacing.Length == 0 ? null : "0,4,0,0", (string?)path.Attribute("Margin"));
        Assert.Contains("a & b", fixture.Result.GeneratedSource, System.StringComparison.Ordinal);
        Assert.DoesNotContain("DesignWidth=", fixture.Result.PreparedXaml, System.StringComparison.Ordinal);
        Assert.DoesNotContain("x:DataType=", fixture.Result.PreparedXaml, System.StringComparison.Ordinal);

        static (XName Name, int Line, int Column) Position(XElement element)
        {
            var info = (IXmlLineInfo)element;
            return (element.Name, info.LineNumber, info.LinePosition);
        }
    }

    [Theory]
    [InlineData("<StackPanel Tag=\"{wx:Bind Name}\"><TextBlock Text=\"Unchanged\" /></StackPanel>")]
    [InlineData("<StackPanel><TextBlock Text=\"{wx:Bind Name}\" /><d:TextBlock Text=\"Design only\" /></StackPanel>")]
    public void UnsupportedLayoutProjectionKeepsValidPreparedMarkup(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, declarations: """
            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
            mc:Ignorable="d"
            """);
        fixture.AssertSuccess(1);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Single(prepared.Descendants(XName.Get("TextBlock", NativeTestSchema.Presentation)));
        Assert.DoesNotContain("Design only", fixture.Result.PreparedXaml, System.StringComparison.Ordinal);
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml, System.StringComparison.Ordinal);
    }
}
