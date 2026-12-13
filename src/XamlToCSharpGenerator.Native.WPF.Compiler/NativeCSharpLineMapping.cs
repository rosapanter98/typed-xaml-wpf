using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

/// <summary>Plans diagnostic-only edits; the MSBuild task owns generated-file installation.</summary>
internal static class NativeCSharpLineMapping
{
    internal static int Run(string requestPath, string responsePath)
    {
        requestPath = Path.GetFullPath(requestPath);
        responsePath = Path.GetFullPath(responsePath);
        if (new FileInfo(requestPath).Length > 64L * 1024 * 1024)
            throw new InvalidDataException("Native C# line-map request is too large.");
        XDocument request;
        using (var reader = XmlReader.Create(requestPath, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 }))
            request = XDocument.Load(reader);
        var root = request.Root;
        if (root?.Name != "NativeCSharpLines" || (string?)root.Attribute("Version") != "2")
            throw new InvalidDataException("Unknown Native C# line-map request.");
        var intermediate = (string?)root.Attribute("IntermediateDirectory") ?? "";
        if (!Path.IsPathFullyQualified(intermediate))
            throw new InvalidDataException("Native C# mapping requires an absolute intermediate directory.");
        var store = new NativePublicationStore(intermediate);
        store.CheckPrivatePath(requestPath);
        store.CheckPrivatePath(responsePath);
        var stage = Path.GetDirectoryName(requestPath)!;
        if (!string.Equals(stage, Path.GetDirectoryName(responsePath), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(stage), store.StagingRoot, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(stage).Length != 32 || !Path.GetFileName(stage).All(Uri.IsHexDigit)
            || Path.GetFileName(requestPath) != "csharp-lines.inputs.xml"
            || Path.GetFileName(responsePath) != "csharp-lines.outputs.xml")
            throw new InvalidDataException("Native C# mapping files must have their private staging roles.");

        var languageText = (string?)root.Attribute("LangVersion") ?? "";
        var language = LanguageVersion.Default;
        if (languageText.Length != 0 && !LanguageVersionFacts.TryParse(languageText, out language))
            throw new InvalidDataException("Unknown C# language version for Native generated-code mapping.");
        var defines = ((string?)root.Attribute("DefineConstants") ?? "")
            .Split(new[] { ';', ',', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var options = new CSharpParseOptions(languageVersion: language, preprocessorSymbols: defines);
        var pages = root.Element("Pages")?.Elements("Page").Select(page => new NativeCSharpMappingPage(
            Required(page, "OriginalPath"), Decode(Required(page, "OriginalText")),
            Required(page, "OriginalByteSHA256"), Required(page, "PreparedPath"),
            Decode(Required(page, "PreparedText")), Required(page, "SourceMap"),
            (string?)page.Attribute("CSharpEventProof") ?? "")).ToArray()
            ?? Array.Empty<NativeCSharpMappingPage>();
        var byName = pages.GroupBy(page => Path.GetFileNameWithoutExtension(page.PreparedPath) + ".g.cs", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var response = new XElement("NativeCSharpLines", new XAttribute("Version", "2"),
            new XAttribute("RequestSHA256", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(requestPath)))));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in root.Element("Sources")?.Elements("Source") ?? Enumerable.Empty<XElement>())
        {
            var path = Required(source, "Path");
            var text = Decode(Required(source, "Text"));
            var context = Required(source, "Context");
            var identity = Required(source, "Identity");
            if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
                || !seen.Add(path) || !byName.TryGetValue(Path.GetFileName(path), out var matchingPages)
                || NativeCSharpLineEdits.ComputeIdentity(context, text) != identity)
                throw new InvalidDataException("Invalid Native generated C# snapshot.");
            var mapped = NativeCSharpLineMapper.Map(path, text, matchingPages, identity, options);
            response.Add(new XElement("Source", new XAttribute("Path", path),
                new XAttribute("SHA256", Required(source, "SHA256")), new XAttribute("Identity", identity),
                new XAttribute("MappedHookups", mapped.MappedHookups),
                new XAttribute("Text", Convert.ToBase64String(Encoding.UTF8.GetBytes(mapped.Text)))));
        }
        File.WriteAllText(responsePath, new XDocument(response).ToString(SaveOptions.DisableFormatting),
            new UTF8Encoding(false));
        return 0;
    }

    private static string Required(XElement element, string name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value
            ? value : throw new InvalidDataException("Missing Native C# mapping field: " + name);
    private static string Decode(string text) => new UTF8Encoding(false, true).GetString(Convert.FromBase64String(text));
}