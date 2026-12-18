using System;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using TypedXaml.Wpf.Build.Tasks;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeXamlSourceMapTests
{
    [Fact]
    public void HeaderlessPreparation_MapsOriginalNamesAndRepeatedValuesAfterRealCompilerRewrites()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel>\r\n  <Button IsEnabled=\"{!Flag}\" />\r\n  <Button Tag=\"first\" />\r\n  <Button\r\n    Tag=\"second\" />\r\n</StackPanel>",
            omittedHeaders: true);
        fixture.AssertSuccess(1);
        var map = Parse(fixture.Result.SourceMap);
        Assert.Equal(fixture.Input.FilePath, map.OriginalPath);
        AssertMapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Input.Text.IndexOf("IsEnabled", StringComparison.Ordinal),
            fixture.Result.PreparedXaml.IndexOf("IsEnabled", StringComparison.Ordinal));
        AssertMapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Input.Text.IndexOf("second", StringComparison.Ordinal),
            fixture.Result.PreparedXaml.IndexOf("second", StringComparison.Ordinal));
        AssertUnmapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Result.PreparedXaml.IndexOf("__WXSG_Binding_", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(" />")]
    [InlineData(">\r\n    </wx:Bind>")]
    public void CollectionChildRename_PreservesCoordinatesOfTheFollowingAuthoredResource(string ending)
    {
        var body = "<StackPanel>\r\n  <TextBlock>\r\n    <TextBlock.Text>\r\n      <PriorityBinding>\r\n" +
            "        <wx:Bind\r\n          Path='Child.Name'\r\n          Mode='OneWay'" + ending +
            "\r\n      </PriorityBinding>\r\n    </TextBlock.Text>\r\n  </TextBlock>\r\n" +
            "  <TextBlock>\r\n    <TextBlock.Tag>\r\n      <StaticResource ResourceKey='MissingPreviewLabel' />\r\n" +
            "    </TextBlock.Tag>\r\n  </TextBlock>\r\n</StackPanel>";
        var fixture = NativeTestSchema.Prepare(body);
        fixture.AssertSuccess(1);
        var original = fixture.Input.Text;
        var prepared = fixture.Result.PreparedXaml;
        var originalResource = original.IndexOf("StaticResource ResourceKey", StringComparison.Ordinal);
        var preparedResource = prepared.IndexOf("StaticResource ResourceKey", StringComparison.Ordinal);
        Assert.Equal(Point(original, originalResource), Point(prepared, preparedResource));

        var map = Parse(fixture.Result.SourceMap);
        AssertMapped(map, original, prepared, originalResource, preparedResource);
        AssertUnmapped(map, original, prepared, prepared.IndexOf("__WXSG_Binding_", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("Id=\"0\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddedAttributeCannotPreserveLayoutWhenItMovesAnAuthoredSibling(bool rename)
    {
        const string original = "<Root xmlns:g='urn:generated'><A/><B/></Root>";
        var document = Document(original);
        var child = document.Root!.Element("A")!;
        if (rename)
            child.Name = XName.Get("LongName", "urn:generated");
        child.SetAttributeValue("Id", "0");
        Assert.Null(NativeXamlSourceMap.TryPreserveAuthoredLayout(original, document));
    }

    [Fact]
    public void HeaderlessSetterProperty_KeepsStockUnknownPropertyDiagnosticAnchors()
    {
        var fixture = NativeTestSchema.Prepare(
            "<UserControl.Resources>\r\n  <Style TargetType=\"Button\">\r\n    <Setter\r\n      Property=\"DefinitelyMissing\" Value=\"bad\" />\r\n  </Style>\r\n</UserControl.Resources>",
            omittedHeaders: true);
        fixture.AssertSuccess(0);
        var map = Parse(fixture.Result.SourceMap);
        foreach (var token in new[] { "Property", "DefinitelyMissing" })
            AssertMapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
                fixture.Input.Text.IndexOf(token, StringComparison.Ordinal),
                fixture.Result.PreparedXaml.IndexOf(token, StringComparison.Ordinal));
    }

    [Fact]
    public void PropertyElementNames_KeepOriginalCoordinatesAfterHeaderAndDirectiveChanges()
    {
        var fixture = NativeTestSchema.Prepare(
            "<Button>\r\n  <Button.ToolTip>plain</Button.ToolTip>\r\n</Button>", omittedHeaders: true);
        fixture.AssertSuccess(0);
        var map = Parse(fixture.Result.SourceMap);
        AssertMapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Input.Text.IndexOf("Button.ToolTip", StringComparison.Ordinal),
            fixture.Result.PreparedXaml.IndexOf("Button.ToolTip", StringComparison.Ordinal));
        AssertMapped(map, fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Input.Text.LastIndexOf("Button.ToolTip", StringComparison.Ordinal),
            fixture.Result.PreparedXaml.LastIndexOf("Button.ToolTip", StringComparison.Ordinal));
    }

    [Fact]
    public void RemovedRepeatedElement_DoesNotStealTheSurvivingElementsOrigin()
    {
        const string original = "<Root>\n  <Item Name=\"same\" />\n  <Item Name=\"same\" />\n</Root>";
        var document = Document(original);
        document.Root!.Elements().First().Remove();
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var map = Parse(NativeXamlSourceMap.Create("Repeated.xaml", original, prepared, document));
        AssertMapped(map, original, prepared,
            original.LastIndexOf("Name", StringComparison.Ordinal), prepared.IndexOf("Name", StringComparison.Ordinal));
        AssertMapped(map, original, prepared,
            original.LastIndexOf("same", StringComparison.Ordinal), prepared.IndexOf("same", StringComparison.Ordinal));
    }

    [Fact]
    public void MultilineAttributeAndUtf16Columns_MapSurvivingCharactersAcrossNormalizedWhitespace()
    {
        const string original = "<Root a=\"😀\" \r\n b = 'first\r\nsecond' />";
        var document = Document(original);
        document.Root!.SetAttributeValue(XNamespace.Xmlns + "generated", "urn:generated");
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var map = Parse(NativeXamlSourceMap.Create("Unicode.xaml", original, prepared, document));
        AssertMapped(map, original, prepared, original.IndexOf("second", StringComparison.Ordinal),
            prepared.IndexOf("second", StringComparison.Ordinal));
        AssertMapped(map, original, prepared, original.IndexOf("😀", StringComparison.Ordinal) + 1,
            prepared.IndexOf("😀", StringComparison.Ordinal) + 1);
        AssertUnmapped(map, original, prepared, prepared.IndexOf("xmlns:generated", StringComparison.Ordinal));
    }

    [Fact]
    public void ExistingQualifiedAttributeReplacement_CopiesOriginButGeneratedNamespaceDoesNot()
    {
        const string original = "<Root xmlns:p=\"urn:old\" p:Owner.Value=\"literal\" />";
        var document = Document(original);
        var previous = document.Root!.Attribute(XName.Get("Owner.Value", "urn:old"))!;
        var replacement = new XAttribute(XName.Get("Owner.Value", "urn:new"), previous.Value);
        NativeXamlSourceMap.CopyOrigin(previous, replacement);
        previous.Remove();
        document.Root.SetAttributeValue(XNamespace.Xmlns + "q", "urn:new");
        document.Root.Add(replacement);
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var map = Parse(NativeXamlSourceMap.Create("Owner.xaml", original, prepared, document));
        AssertMapped(map, original, prepared, original.IndexOf("Owner.Value", StringComparison.Ordinal),
            prepared.IndexOf("Owner.Value", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("q:Owner.Value", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangedValueAndGeneratedAttribute_AreNotMappedByMatchingNearbyText()
    {
        const string original = "<Root Value=\"authored\" />";
        var document = Document(original);
        document.Root!.SetAttributeValue("Value", "generated");
        document.Root.SetAttributeValue("Other", "authored");
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var map = Parse(NativeXamlSourceMap.Create("Generated.xaml", original, prepared, document));
        AssertMapped(map, original, prepared, original.IndexOf("Value", StringComparison.Ordinal),
            prepared.IndexOf("Value", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("generated", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("authored", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangedInputsAndMalformedOrOverlappingMaps_FailClosed()
    {
        const string original = "<Root Value=\"same\" />";
        var document = Document(original);
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var encoded = NativeXamlSourceMap.Create("Hash.xaml", original, prepared, document);
        var map = Parse(encoded);
        var point = Point(prepared, prepared.IndexOf("Value", StringComparison.Ordinal));
        Assert.False(map.TryMap(original.Replace("same", "else"), prepared, point.Line, point.Column, out _, out _));
        Assert.False(map.TryMap(original, prepared.Replace("same", "else"), point.Line, point.Column, out _, out _));
        Assert.False(NativeXamlSourceMap.TryParse("not base64", out _));
        var xml = XDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        xml.Root!.AddFirst(new XElement(xml.Root.Elements().First()));
        Assert.False(NativeXamlSourceMap.TryParse(Convert.ToBase64String(Encoding.UTF8.GetBytes(xml.ToString())), out _));
    }

    [Fact]
    public void HeaderlessMixedPropertyText_MapsTheSurvivingStockMc3069Token()
    {
        var fixture = NativeTestSchema.Prepare(
            "<Border>\r\n  <Border.Child><Button />bad</Border.Child>\r\n</Border>", omittedHeaders: true);
        fixture.AssertSuccess(0);
        AssertMapped(Parse(fixture.Result.SourceMap), fixture.Input.Text, fixture.Result.PreparedXaml,
            fixture.Input.Text.IndexOf("bad", StringComparison.Ordinal),
            fixture.Result.PreparedXaml.IndexOf("bad", StringComparison.Ordinal));
    }

    [Fact]
    public void SurvivingRepeatedText_AfterSiblingRemovalKeepsItsOwnOrigin()
    {
        const string original = "<Root><Item>same</Item><Item>same</Item></Root>";
        var document = Document(original);
        document.Root!.Elements().First().Remove();
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        AssertMapped(Parse(NativeXamlSourceMap.Create("RepeatedText.xaml", original, prepared, document)), original, prepared,
            original.LastIndexOf("same", StringComparison.Ordinal), prepared.IndexOf("same", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("generated")]
    [InlineData("moved")]
    public void ChangedGeneratedOrMovedText_DoesNotBorrowAnAuthoredOrigin(string change)
    {
        const string original = "<Root><Original>authored</Original><Destination /></Root>";
        var document = Document(original);
        var content = Assert.IsType<XText>(document.Root!.Element("Original")!.FirstNode);
        var value = change == "changed" ? "different" : "authored";
        if (change == "changed") content.Value = value;
        else if (change == "generated") content.ReplaceWith(new XText(value));
        else
        {
            content.Remove();
            document.Root.Element("Destination")!.Add(content);
        }
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        AssertUnmapped(Parse(NativeXamlSourceMap.Create("ChangedText.xaml", original, prepared, document)), original, prepared,
            prepared.IndexOf(value, StringComparison.Ordinal));
    }

    [Fact]
    public void AdjacentSurvivingTextMergedBySerialization_IsUnmapped()
    {
        const string original = "<Root>same<!--split-->same</Root>";
        var document = Document(original);
        document.Root!.Nodes().OfType<XComment>().Single().Remove();
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        Assert.Equal(2, document.Root.Nodes().OfType<XText>().Count());
        Assert.Single(Document(prepared).Root!.Nodes().OfType<XText>());
        var map = Parse(NativeXamlSourceMap.Create("MergedText.xaml", original, prepared, document));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("same", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.LastIndexOf("same", StringComparison.Ordinal));
    }

    [Fact]
    public void ExactCDataContentIncludingLiteralEntities_MapsWithoutItsDelimiters()
    {
        const string original = "<Root><![CDATA[first &amp;\r\nsecond]]></Root>";
        var document = Document(original);
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var map = Parse(NativeXamlSourceMap.Create("CData.xaml", original, prepared, document));
        AssertMapped(map, original, prepared, original.IndexOf("&amp;", StringComparison.Ordinal),
            prepared.IndexOf("&amp;", StringComparison.Ordinal));
        AssertMapped(map, original, prepared, original.IndexOf("second", StringComparison.Ordinal),
            prepared.IndexOf("second", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("<![CDATA[", StringComparison.Ordinal));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("]]>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("entity")]
    [InlineData("newline")]
    [InlineData("lossy-cr")]
    public void TextWithDifferentRawSpellingOrLossyValue_IsWhollyUnmapped(string form)
    {
        var original = form switch
        {
            "entity" => "<Root>&#65;tail</Root>",
            "lossy-cr" => "<Root>A&#xD;tail</Root>",
            _ => Document("<Root>A\nB</Root>").ToString(SaveOptions.DisableFormatting).Contains("\r\n")
                ? "<Root>A\nB</Root>" : "<Root>A\r\nB</Root>"
        };
        var document = Document(original);
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        Assert.NotEqual(original, prepared);
        if (form == "lossy-cr") Assert.NotEqual(document.Root!.Value, Document(prepared).Root!.Value);
        else Assert.Equal(document.Root!.Value, Document(prepared).Root!.Value);
        var map = Parse(NativeXamlSourceMap.Create("RawText.xaml", original, prepared, document));
        AssertUnmapped(map, original, prepared, prepared.IndexOf("A", StringComparison.Ordinal));
        var last = form == "newline" ? "B" : "tail";
        AssertUnmapped(map, original, prepared, prepared.IndexOf(last, StringComparison.Ordinal));
    }

    private static XDocument Document(string source) =>
        XDocument.Parse(source, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);

    private static NativeXamlSourceMap Parse(string encoded)
    {
        Assert.True(NativeXamlSourceMap.TryParse(encoded, out var map));
        return Assert.IsType<NativeXamlSourceMap>(map);
    }

    private static void AssertMapped(NativeXamlSourceMap map, string original, string prepared, int expectedOffset, int preparedOffset)
    {
        Assert.True(expectedOffset >= 0 && preparedOffset >= 0);
        var expected = Point(original, expectedOffset);
        var location = Point(prepared, preparedOffset);
        Assert.True(map.TryMap(original, prepared, location.Line, location.Column, out var line, out var column));
        Assert.Equal(expected.Line, line);
        Assert.Equal(expected.Column, column);
    }

    private static void AssertUnmapped(NativeXamlSourceMap map, string original, string prepared, int preparedOffset)
    {
        Assert.True(preparedOffset >= 0);
        var location = Point(prepared, preparedOffset);
        Assert.False(map.TryMap(original, prepared, location.Line, location.Column, out _, out _));
    }

    private static (int Line, int Column) Point(string text, int offset)
    {
        var prefix = text.Substring(0, offset);
        return (prefix.Count(character => character == '\n') + 1, offset - prefix.LastIndexOf('\n'));
    }
}