using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Linq;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Reads only dictionary metadata from the stock WPF BAML 0.96 format.</summary>
internal sealed class NativeBamlResourceCatalog
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Opaque = WpfBamlResourceMetadata.XmlNamespace;
    private const short ComponentResourceKeyType = -95;
    private const short ControlTemplateType = -108;
    private const short StyleType = -620;
    private const short ResourceDictionaryType = -524;
    private readonly BinaryReader reader;
    private readonly Dictionary<short, string> strings = new();
    private readonly Dictionary<short, (short Owner, string Name)> properties = new();

    private NativeBamlResourceCatalog(BinaryReader reader) => this.reader = reader;

    internal static string? Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var binary = new BinaryReader(stream, new UTF8Encoding(false, true));
        try
        {
            var catalog = new NativeBamlResourceCatalog(binary).ReadDocument();
            return catalog.ToString(SaveOptions.DisableFormatting);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private XElement ReadDocument()
    {
        Require(reader.ReadInt32() == 12 && Encoding.Unicode.GetString(reader.ReadBytes(12)) == "MSBAML");
        for (int i = 0; i < 3; i++) Require(reader.ReadUInt16() == 0 && reader.ReadUInt16() == 96);
        Require(Next() == Record.DocumentStart);
        Skip(6);
        var record = Next();
        while (SkipMetadata(record)) record = Next();
        Require(record == Record.ElementStart && reader.ReadInt16() == ResourceDictionaryType && reader.ReadByte() == 0);
        var result = ReadDictionary(0);
        record = Next();
        while (SkipLineMetadata(record)) record = Next();
        Require(record == Record.DocumentEnd && Position == reader.BaseStream.Length);
        return result;
    }

    private XElement ReadDictionary(int depth)
    {
        // Bound recursive inline merges independently of the record length checks.
        Require(depth < 64);
        var dictionary = new XElement(Presentation + "ResourceDictionary");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var record = Next();
            if (SkipMetadata(record)) continue;
            switch (record)
            {
                case Record.ElementEnd:
                    return dictionary;
                case Record.PropertyWithConverter:
                case Record.Property:
                    ReadSource(dictionary, record);
                    break;
                case Record.ListStart:
                    Require(IsDictionaryProperty(reader.ReadInt16(), "MergedDictionaries"));
                    var merges = new XElement(Presentation + "ResourceDictionary.MergedDictionaries");
                    while ((record = Next()) != Record.ListEnd)
                    {
                        if (SkipMetadata(record)) continue;
                        Require(record == Record.ElementStart && reader.ReadInt16() == ResourceDictionaryType && reader.ReadByte() == 0);
                        merges.Add(ReadDictionary(depth + 1));
                    }
                    Require(dictionary.Element(merges.Name) is null);
                    dictionary.Add(merges);
                    break;
                case Record.DeferredContent:
                    ReadDeferredValues(dictionary, keys);
                    break;
                case Record.ElementStart:
                    var type = reader.ReadInt16();
                    var flags = reader.ReadByte();
                    var value = ReadValue((int)reader.BaseStream.Length, readKey: true,
                        targetOwner: flags == 0 ? type : (short)0);
                    AddValue(dictionary, keys, value.Key, type, flags, value.TargetTypeId);
                    break;
                default:
                    throw new InvalidDataException("Unrecognized dictionary record.");
            }
        }
    }

    private void ReadSource(XElement dictionary, Record record)
    {
        var end = VariableEnd();
        Require(IsDictionaryProperty(reader.ReadInt16(), "Source") && dictionary.Attribute("Source") is null);
        var source = reader.ReadString();
        // Source is a literal Uri using WPF's UriTypeConverter or a plain property record.
        if (record == Record.PropertyWithConverter) Require(reader.ReadInt16() == -705);
        Require(Position == end && source.Length != 0 && source[0] != '{');
        dictionary.SetAttributeValue("Source", source);
    }

    private void ReadDeferredValues(XElement dictionary, HashSet<string> keys)
    {
        var size = reader.ReadInt32();
        if (size == 0) return; // Stock dictionaries with only Source or merges have no local entries.
        var end = checked(Position + size);
        Require(size > 0 && end <= reader.BaseStream.Length);
        var entries = new List<(string? Key, int Offset, bool IsNonStringKey)>();
        while (Position < end)
        {
            switch (Next())
            {
                case Record.StringKey:
                    var keyEnd = VariableEnd();
                    Require(strings.TryGetValue(reader.ReadInt16(), out var key));
                    entries.Add((key, reader.ReadInt32(), false));
                    Skip(2);
                    Require(Position == keyEnd);
                    continue;
                case Record.TypeKey:
                    Skip(3);
                    entries.Add((null, reader.ReadInt32(), true));
                    Skip(2);
                    continue;
                case Record.KeyElementStart:
                    var keyType = reader.ReadInt16();
                    var keyFlags = reader.ReadByte();
                    var offset = reader.ReadInt32();
                    Skip(2);
                    ReadValue(end, readKey: false, Record.KeyElementEnd);
                    // WPF's ComponentResourceKey cannot equal a string. Other key
                    // objects, such as x:Static, can evaluate to a string at load time.
                    entries.Add((null, offset, keyType == ComponentResourceKeyType && keyFlags == 0));
                    continue;
                case Record.StaticResourceStart:
                    Require(entries.Count != 0);
                    Skip(3);
                    ReadValue(end, readKey: false, Record.StaticResourceEnd);
                    continue;
                case Record.OptimizedStaticResource:
                    Require(entries.Count != 0);
                    Skip(3);
                    continue;
                case Record.ElementStart:
                    Position--;
                    break;
                default:
                    throw new InvalidDataException("Unrecognized deferred dictionary key.");
            }
            break;
        }

        var values = Position;
        Require(entries.Count != 0 && entries[0].Offset == 0);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var start = checked(values + entry.Offset);
            var next = i + 1 == entries.Count ? end : checked(values + entries[i + 1].Offset);
            Require(start >= values && next <= end && next - start >= 5);
            Position = start;
            Require(Next() == Record.ElementStart);
            var type = reader.ReadInt16();
            var flags = reader.ReadByte();
            var value = ReadValue(next, readKey: false, targetOwner: flags == 0 ? type : (short)0);
            // Debug WPF emits an optional line record after the closing element.
            while (Position < next) Require(SkipLineMetadata(Next()) && Position <= next);
            if (!entry.IsNonStringKey) AddValue(dictionary, keys, entry.Key, type, flags, value.TargetTypeId);
        }
        Position = end;
    }

    private (string? Key, short? TargetTypeId) ReadValue(int limit, bool readKey,
        Record closing = Record.ElementEnd, short targetOwner = 0)
    {
        int depth = 1;
        int propertyDepth = 0;
        string? key = null;
        short? targetTypeId = null;
        var sawTargetType = false;
        var readTargetType = targetOwner is StyleType or ControlTemplateType;
        while (true)
        {
            Require(Position < limit);
            var record = Next();
            if (depth == 1 && record == closing) break;
            if (SkipMetadata(record)) continue;
            switch (record)
            {
                case Record.ElementStart:
                    Skip(3);
                    depth++;
                    break;
                case Record.ElementEnd:
                    Require(depth > 1);
                    depth--;
                    break;
                case Record.DefAttribute when readKey && depth == 1:
                    var end = VariableEnd();
                    var value = reader.ReadString();
                    var directive = reader.ReadInt16();
                    Require(Position == end);
                    if (strings.TryGetValue(directive, out var name) && name == "Key")
                    {
                        Require(key is null);
                        key = value;
                    }
                    break;
                case Record.Property:
                case Record.PropertyCustom:
                case Record.PropertyWithConverter:
                    var propertyEnd = VariableEnd();
                    if (readTargetType && depth == 1 && propertyDepth == 0)
                    {
                        Require(propertyEnd - Position >= sizeof(short));
                        ReadTargetType(reader.ReadInt16());
                    }
                    Position = propertyEnd;
                    break;
                case Record.LiteralContent:
                case Record.RoutedEvent:
                case Record.Text:
                case Record.TextWithId:
                case Record.TextWithConverter:
                case Record.DefAttribute:
                case Record.PresentationOption:
                    Position = VariableEnd();
                    break;
                case Record.ComplexStart:
                case Record.ArrayStart:
                case Record.ListStart:
                case Record.DictionaryStart:
                    ReadTargetType(reader.ReadInt16());
                    propertyDepth++;
                    break;
                case Record.ContentProperty:
                case Record.ConstructorType:
                case Record.StaticResourceId:
                    Skip(2);
                    break;
                case Record.ComplexEnd:
                case Record.ArrayEnd:
                case Record.ListEnd:
                case Record.DictionaryEnd:
                    propertyDepth--;
                    break;
                case Record.ConstructorStart:
                case Record.ConstructorEnd:
                    break;
                case Record.PropertyTypeReference:
                    var propertyId = reader.ReadInt16();
                    ReadTargetType(propertyId, reader.ReadInt16());
                    break;
                case Record.PropertyStringReference:
                case Record.PropertyWithStaticResourceId:
                    ReadTargetType(reader.ReadInt16());
                    Skip(2);
                    break;
                case Record.ConnectionId:
                    Skip(4);
                    break;
                case Record.PropertyWithExtension:
                    ReadTargetType(reader.ReadInt16());
                    Skip(4);
                    break;
                case Record.DeferredContent:
                    var length = reader.ReadInt32();
                    Require(length >= 0 && length <= limit - Position);
                    Skip(length);
                    break;
                default:
                    throw new InvalidDataException("Unrecognized dictionary value record.");
            }
        }
        Require(Position <= limit);
        return (key, targetTypeId);

        void ReadTargetType(short propertyId, short? typeId = null)
        {
            // Only one direct record on the actual style/template value proves
            // its target. Compound values and non-negative custom IDs stay opaque.
            if (!readTargetType || depth != 1 || propertyDepth != 0 ||
                !IsProperty(propertyId, targetOwner, "TargetType")) return;
            targetTypeId = !sawTargetType && typeId is < 0 ? typeId : null;
            sawTargetType = true;
        }
    }

    private static void AddValue(XElement dictionary, HashSet<string> keys, string? key, short type, byte flags,
        short? targetTypeId)
    {
        // Preserve uncertainty for implicit/compound inline keys and runtime-produced values.
        if (key is not null) Require(keys.Add(key));
        XName name = flags <= 1 ? type switch
        {
            -81 => Presentation + "Color",
            ControlTemplateType when flags == 0 => Presentation + "ControlTemplate",
            -110 => Presentation + "CornerRadius",
            -120 when flags == 0 => Presentation + "DataTemplate",
            -255 => Presentation + "GridLength",
            -358 when flags == 0 => Presentation + "LinearGradientBrush",
            -422 when flags == 0 => Xaml + "Null",
            -502 when flags == 0 => Presentation + "RadialGradientBrush",
            -578 => Presentation + "SolidColorBrush",
            StyleType when flags == 0 => Presentation + "Style",
            -651 => Presentation + "Thickness",
            _ => Opaque + "Value"
        } : Opaque + "Value";
        var entry = new XElement(name, new XAttribute(Xaml + "Key",
            key is null ? "{OpaqueBamlKey}" : key.StartsWith("{", StringComparison.Ordinal) ? "{}" + key : key));
        if (targetTypeId is { } id)
            entry.SetAttributeValue(Opaque + WpfBamlResourceMetadata.TargetTypeId, id.ToString(CultureInfo.InvariantCulture));
        dictionary.Add(entry);
    }

    private bool SkipMetadata(Record record)
    {
        switch (record)
        {
            case Record.StringInfo:
                var stringEnd = VariableEnd();
                strings.Add(reader.ReadInt16(), reader.ReadString());
                Require(Position == stringEnd);
                return true;
            case Record.AttributeInfo:
                var attributeEnd = VariableEnd();
                var id = reader.ReadInt16();
                var owner = reader.ReadInt16();
                Skip(1);
                properties.Add(id, (owner, reader.ReadString()));
                Require(Position == attributeEnd);
                return true;
            case Record.AssemblyInfo:
            case Record.TypeInfo:
            case Record.TypeSerializerInfo:
            case Record.Xmlns:
            case Record.PiMapping:
                Position = VariableEnd();
                return true;
            default:
                return SkipLineMetadata(record);
        }
    }

    private bool SkipLineMetadata(Record record)
    {
        switch (record)
        {
            case Record.LineAndPosition:
                Skip(8);
                return true;
            case Record.LinePosition:
                Skip(4);
                return true;
            default:
                return false;
        }
    }

    private bool IsDictionaryProperty(short id, string name) => IsProperty(id, ResourceDictionaryType, name);

    private bool IsProperty(short id, short owner, string name) =>
        properties.TryGetValue(id, out var property) && property.Owner == owner && property.Name == name;

    private Record Next() => (Record)reader.ReadByte();

    private int Position
    {
        get => checked((int)reader.BaseStream.Position);
        set
        {
            Require(value >= 0 && value <= reader.BaseStream.Length);
            reader.BaseStream.Position = value;
        }
    }

    private void Skip(int count) => Position = checked(Position + count);

    private int VariableEnd()
    {
        var start = Position;
        int size = 0;
        for (int shift = 0; shift <= 28; shift += 7)
        {
            byte next = reader.ReadByte();
            Require(shift != 28 || next <= 0x07);
            size |= (next & 0x7f) << shift;
            if ((next & 0x80) != 0) continue;
            var end = checked(start + size);
            Require(end >= Position && end <= reader.BaseStream.Length);
            return end;
        }
        throw new InvalidDataException("Invalid BAML record length.");
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Unrecognized BAML dictionary layout.");
    }

    // Stable record identifiers and payload widths defined by WPF's BamlRecords format.
    private enum Record : byte
    {
        DocumentStart = 1, DocumentEnd = 2, ElementStart = 3, ElementEnd = 4, Property = 5,
        PropertyCustom = 6, ComplexStart = 7, ComplexEnd = 8, ArrayStart = 9, ArrayEnd = 10,
        ListStart = 11, ListEnd = 12, DictionaryStart = 13, DictionaryEnd = 14, LiteralContent = 15, Text = 16,
        TextWithConverter = 17, RoutedEvent = 18, Xmlns = 20, DefAttribute = 25, PiMapping = 27, AssemblyInfo = 28,
        TypeInfo = 29, TypeSerializerInfo = 30, AttributeInfo = 31, StringInfo = 32,
        PropertyStringReference = 33, PropertyTypeReference = 34, PropertyWithExtension = 35,
        PropertyWithConverter = 36, DeferredContent = 37, StringKey = 38, TypeKey = 39,
        KeyElementStart = 40, KeyElementEnd = 41, ConstructorStart = 42, ConstructorEnd = 43, ConstructorType = 44,
        ConnectionId = 45, ContentProperty = 46, StaticResourceStart = 48, StaticResourceEnd = 49,
        StaticResourceId = 50, TextWithId = 51, PresentationOption = 52,
        LineAndPosition = 53, LinePosition = 54, OptimizedStaticResource = 55, PropertyWithStaticResourceId = 56
    }
}
