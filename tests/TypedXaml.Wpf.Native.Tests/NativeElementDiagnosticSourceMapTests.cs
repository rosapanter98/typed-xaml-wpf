using System;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using TypedXaml.Wpf.Build.Tasks;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeElementDiagnosticSourceMapTests
{
    private const string Prefix = "generated";
    private const string Namespace = "urn:prepared";

    [Fact]
    public void Generated_prefix_opening_name_maps_to_the_authored_unprefixed_name_start()
    {
        const string original = "<Root><Mystery /></Root>";
        var fixture = Rewrite(original, document => Qualify(document.Root!.Elements().Single(), document));
        AssertOpeningMapped(fixture, original.IndexOf("Mystery", StringComparison.Ordinal), Opening(fixture.Prepared));
    }

    [Fact]
    public void Renamed_authored_prefix_maps_to_the_authored_prefix_start_not_its_local_name()
    {
        const string original = "<Root xmlns:old=\"urn:authored\"><old:Mystery /></Root>";
        var fixture = Rewrite(original, document =>
        {
            document.Root!.Attribute(XNamespace.Xmlns + "old")!.Remove();
            Qualify(document.Root.Elements().Single(), document);
        });
        AssertOpeningMapped(fixture, original.IndexOf("old:Mystery", StringComparison.Ordinal), Opening(fixture.Prepared));
    }

    [Fact]
    public void Removing_equal_siblings_keeps_the_surviving_elements_own_origin()
    {
        const string original = "<Root>\n <Mystery />\n <Mystery />\n <Mystery />\n</Root>";
        int expected = original.IndexOf("Mystery", original.IndexOf("Mystery", StringComparison.Ordinal) + 1, StringComparison.Ordinal);
        var fixture = Rewrite(original, document =>
        {
            var elements = document.Root!.Elements().ToArray();
            elements[0].Remove(); elements[2].Remove();
            Qualify(elements[1], document);
        });
        AssertOpeningMapped(fixture, expected, Opening(fixture.Prepared));
    }

    [Fact]
    public void Multiline_names_use_UTF16_columns_after_non_BMP_content()
    {
        const string original = "<Root Note=\"one\r\ntwo\">\r\n  \U0001F600<Mystery\r\n    Value=\"same\" />\r\n</Root>";
        var fixture = Rewrite(original, document => Qualify(document.Root!.Elements().Single(), document));
        int expected = original.IndexOf("Mystery", StringComparison.Ordinal);
        Assert.Equal(6, Point(original, expected).Column);
        AssertOpeningMapped(fixture, expected, Opening(fixture.Prepared));
    }

    [Fact]
    public void Attribute_closing_and_interior_positions_do_not_gain_element_start_mapping()
    {
        const string original = "<Root xmlns:old=\"urn:authored\"><old:Mystery old:Owner.Value=\"data\"></old:Mystery></Root>";
        var fixture = Rewrite(original, document =>
        {
            var element = document.Root!.Elements().Single();
            var attribute = element.Attributes().Single();
            var replacement = new XAttribute(XName.Get(attribute.Name.LocalName, Namespace), attribute.Value);
            NativeXamlSourceMap.CopyOrigin(attribute, replacement);
            attribute.Remove(); element.Add(replacement);
            document.Root.Attribute(XNamespace.Xmlns + "old")!.Remove();
            Qualify(element, document);
        });
        int start = Opening(fixture.Prepared);
        AssertOpeningMapped(fixture, original.IndexOf("old:Mystery", StringComparison.Ordinal), start);
        foreach (int offset in new[]
        {
            fixture.Prepared.IndexOf(Prefix + ":Owner.Value", StringComparison.Ordinal),
            fixture.Prepared.LastIndexOf(Prefix + ":Mystery", StringComparison.Ordinal),
            start - 1, start + 1, start + Prefix.Length, start + Prefix.Length + 1, start + Prefix.Length + 2
        }) AssertUnmapped(fixture, offset);
    }

    [Fact]
    public void New_and_replaced_elements_without_original_line_info_do_not_borrow_matching_names()
    {
        const string original = "<Root><Mystery /></Root>";
        foreach (bool replace in new[] { false, true })
        {
            var fixture = Rewrite(original, document =>
            {
                if (replace) document.Root!.Elements().Single().Remove();
                var generated = new XElement(XName.Get("Mystery", Namespace));
                document.Root!.Add(generated);
                document.Root.SetAttributeValue(XNamespace.Xmlns + Prefix, Namespace);
            });
            AssertUnmapped(fixture, Opening(fixture.Prepared));
        }
    }

    [Fact]
    public void A_surviving_partial_local_token_does_not_prove_a_changed_element_name()
    {
        const string original = "<Root><Mystery /></Root>";
        var fixture = Rewrite(original, document =>
        {
            var element = document.Root!.Elements().Single();
            element.Name = XName.Get("MysteryExtra", Namespace);
            document.Root.SetAttributeValue(XNamespace.Xmlns + Prefix, Namespace);
        });
        int start = fixture.Prepared.IndexOf(Prefix + ":MysteryExtra", StringComparison.Ordinal);
        int localStart = start + Prefix.Length + 1;
        var forged = WithOnlySpan(fixture, localStart, original.IndexOf("Mystery", StringComparison.Ordinal), "Mystery".Length);
        var point = Point(fixture.Prepared, localStart);
        Assert.True(forged.TryMap(original, fixture.Prepared, point.Line, point.Column, out _, out _));
        AssertUnmapped(fixture with { Map = forged }, start);
    }

    [Fact]
    public void Either_stale_input_fails_closed_even_when_the_name_and_length_still_match()
    {
        const string original = "<Root><Mystery Value=\"same\" /></Root>";
        var fixture = Rewrite(original, document => Qualify(document.Root!.Elements().Single(), document));
        int start = Opening(fixture.Prepared);
        var point = Point(fixture.Prepared, start);
        AssertOpeningMapped(fixture, original.IndexOf("Mystery", StringComparison.Ordinal), start);
        Assert.False(fixture.Map.TryMapElementNameStart(original.Replace("same", "else"), fixture.Prepared,
            point.Line, point.Column, out _, out _));
        Assert.False(fixture.Map.TryMapElementNameStart(original, fixture.Prepared.Replace("same", "else"),
            point.Line, point.Column, out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_local_name_span_pointing_at_an_attribute_name_or_value_is_not_element_provenance(bool value)
    {
        const string original = "<Root Mystery=\"Mystery\"><Authored /></Root>";
        var fixture = Rewrite(original, document =>
        {
            document.Root!.Elements().Single().Name = XName.Get("Mystery", Namespace);
            document.Root.SetAttributeValue(XNamespace.Xmlns + Prefix, Namespace);
        });
        int start = Opening(fixture.Prepared);
        int localStart = start + Prefix.Length + 1;
        int wrongOrigin = value ? original.LastIndexOf("Mystery", StringComparison.Ordinal) : original.IndexOf("Mystery", StringComparison.Ordinal);
        var forged = WithOnlySpan(fixture, localStart, wrongOrigin, "Mystery".Length);
        var point = Point(fixture.Prepared, localStart);
        Assert.True(forged.TryMap(original, fixture.Prepared, point.Line, point.Column, out _, out _));
        AssertUnmapped(fixture with { Map = forged }, start);
    }

    private static Fixture Rewrite(string original, Action<XDocument> rewrite)
    {
        var document = XDocument.Parse(original, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        rewrite(document);
        string prepared = document.ToString(SaveOptions.DisableFormatting);
        return new Fixture(original, prepared, Parse(NativeXamlSourceMap.Create("Authored.xaml", original, prepared, document)));
    }

    private static void Qualify(XElement element, XDocument document)
    {
        element.Name = XName.Get(element.Name.LocalName, Namespace);
        document.Root!.SetAttributeValue(XNamespace.Xmlns + Prefix, Namespace);
    }

    private static NativeXamlSourceMap WithOnlySpan(Fixture fixture, int preparedStart, int originalStart, int length)
    {
        var document = XDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(
            NativeXamlSourceMap.Create("Forged.xaml", fixture.Original, fixture.Prepared,
                XDocument.Parse(fixture.Prepared, LoadOptions.PreserveWhitespace)))));
        document.Root!.Elements().Remove();
        document.Root.Add(new XElement("Span", new XAttribute("PreparedStart", preparedStart),
            new XAttribute("OriginalStart", originalStart), new XAttribute("Length", length)));
        return Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting))));
    }

    private static NativeXamlSourceMap Parse(string encoded)
    {
        Assert.True(NativeXamlSourceMap.TryParse(encoded, out var map));
        return Assert.IsType<NativeXamlSourceMap>(map);
    }

    private static int Opening(string prepared)
    {
        int index = prepared.IndexOf("<" + Prefix + ":Mystery", StringComparison.Ordinal);
        Assert.True(index >= 0, prepared);
        return index + 1;
    }

    private static void AssertOpeningMapped(Fixture fixture, int originalOffset, int preparedOffset)
    {
        var expected = Point(fixture.Original, originalOffset);
        var point = Point(fixture.Prepared, preparedOffset);
        Assert.True(fixture.Map.TryMapElementNameStart(fixture.Original, fixture.Prepared,
            point.Line, point.Column, out var line, out var column));
        Assert.Equal(expected.Line, line); Assert.Equal(expected.Column, column);
        Assert.False(fixture.Map.TryMap(fixture.Original, fixture.Prepared, point.Line, point.Column, out _, out _));
    }

    private static void AssertUnmapped(Fixture fixture, int offset)
    {
        Assert.True(offset >= 0);
        var point = Point(fixture.Prepared, offset);
        Assert.False(fixture.Map.TryMapElementNameStart(fixture.Original, fixture.Prepared,
            point.Line, point.Column, out _, out _));
    }

    private static (int Line, int Column) Point(string text, int offset)
    {
        string prefix = text.Substring(0, offset);
        return (prefix.Count(character => character == '\n') + 1, offset - prefix.LastIndexOf('\n'));
    }

    private sealed record Fixture(string Original, string Prepared, NativeXamlSourceMap Map);
}