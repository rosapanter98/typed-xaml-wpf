using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Checks the string keys of existing satellite resources without changing runtime fallback.</summary>
public sealed class WxsgCheckTranslations : Microsoft.Build.Utilities.Task
{
    private const string DiagnosticId = "TX0244";

    [Required]
    public ITaskItem[] Resources { get; set; } = Array.Empty<ITaskItem>();
    public string NoWarn { get; set; } = string.Empty;
    public string WarningsAsErrors { get; set; } = string.Empty;
    public string WarningsNotAsErrors { get; set; } = string.Empty;
    public bool TreatWarningsAsErrors { get; set; }

    public override bool Execute()
    {
        if (IncludesDiagnostic(NoWarn))
            return true;

        var asError = IncludesDiagnostic(WarningsAsErrors) ||
            (TreatWarningsAsErrors && !IncludesDiagnostic(WarningsNotAsErrors));
        foreach (var group in ResourcePairs().GroupBy(resource => resource.Neutral))
        {
            var neutral = group.Key;
            var original = ReadStrings(neutral, asError, out _);
            if (original is null || original.Count == 0)
                continue;

            foreach (var resource in group)
            {
                var translated = ReadStrings(resource.Item, asError, out var line);
                if (translated is null)
                    continue;

                foreach (var key in original)
                    if (!translated.Contains(key))
                        Report(resource.Item, line, asError,
                            $"The '{resource.Culture}' translation is missing string key '{key}' from '{neutral.ItemSpec}'.");
            }
        }
        return !Log.HasLoggedErrors;
    }

    private static bool IncludesDiagnostic(string codes) =>
        codes.Split(new[] { ';', ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Contains(DiagnosticId, StringComparer.OrdinalIgnoreCase);

    private IEnumerable<(ITaskItem Neutral, string Culture, ITaskItem Item)> ResourcePairs()
    {
        // ResourceManager looks up the exact manifest name first, then permits
        // a unique case-insensitive match. String keys remain case-sensitive.
        foreach (var group in ResourceSets().GroupBy(resource => resource.Name, StringComparer.OrdinalIgnoreCase))
        {
            var sources = group.Where(resource => resource.Culture.Length == 0).ToArray();
            if (sources.Length == 0) continue;
            foreach (var culture in group.Where(resource => resource.Culture.Length != 0)
                .GroupBy(resource => resource.Culture, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var source in sources)
                {
                    if (!source.ExactSuffix && sources.Length != 1) continue;
                    var satellite = culture.FirstOrDefault(item => item.Name == source.Name && item.ExactSuffix);
                    if (satellite.Item is null && sources.Length == 1 && culture.Count() == 1)
                        satellite = culture.First();
                    if (satellite.Item is not null)
                        yield return (source.Item, satellite.Culture, satellite.Item);
                }
            }
        }
    }

    // Use MSBuild's identities after AssignCulture and CreateManifestResourceNames.
    // A linked file's physical name can differ from the name ResourceManager looks up.
    private IEnumerable<(string Name, string Culture, ITaskItem Item, bool ExactSuffix)> ResourceSets()
    {
        foreach (var item in Resources)
        {
            if (!item.ItemSpec.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) ||
                !item.GetMetadata("Type").Equals("Resx", StringComparison.OrdinalIgnoreCase) ||
                item.GetMetadata("GenerateResource").Equals("false", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = item.GetMetadata("LogicalName");
            var exactSuffix = true;
            if (name.Length == 0)
                name = item.GetMetadata("ManifestResourceName");
            else if (name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                exactSuffix = name.EndsWith(".resources", StringComparison.Ordinal);
                name = name.Substring(0, name.Length - ".resources".Length);
            }
            else
                continue;

            var culture = string.Empty;
            if (item.GetMetadata("WithCulture").Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                culture = item.GetMetadata("Culture");
                if (culture.Length == 0 || !name.EndsWith("." + culture, StringComparison.OrdinalIgnoreCase))
                    continue;
                exactSuffix &= name.EndsWith("." + culture, StringComparison.Ordinal);
                name = name.Substring(0, name.Length - culture.Length - 1);
            }
            if (name.Length != 0)
                yield return (name, culture, item, exactSuffix);
        }
    }

    private HashSet<string>? ReadStrings(ITaskItem item, bool asError, out int insertionLine)
    {
        insertionLine = 1;
        try
        {
            // Inspect the XML only. Never instantiate types or open linked files from a .resx.
            using var stream = File.OpenRead(item.GetMetadata("FullPath"));
            using var reader = XmlReader.Create(stream,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var keys = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read())
            {
                if (reader.Depth == 0 && reader.Name == "root")
                    insertionLine = ((IXmlLineInfo)reader).LineNumber;
                if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element || reader.Name != "data" ||
                    !string.IsNullOrEmpty(reader.GetAttribute("mimetype")))
                    continue;

                // The Windows Forms designer writes control names and hierarchy as >> metadata.
                var key = reader.GetAttribute("name");
                if (key is { Length: > 0 } && !key.StartsWith(">>", StringComparison.Ordinal) && IsStringResource(reader))
                    keys.Add(key);
            }
            return keys;
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            Report(item, (exception as XmlException)?.LineNumber ?? 1, asError,
                $"Could not check translations in '{item.ItemSpec}'. {exception.Message}");
            return null;
        }
    }

    private static bool IsStringResource(XmlReader reader)
    {
        var type = reader.GetAttribute("type");
        if (type is null || type.Length == 0) return true;
        var typeName = type.Split(',')[0].Trim();
        if (typeName == "System.String") return true;
        if (typeName != "System.Resources.ResXFileRef") return false;

        // The designer stores path;type;encoding in the value. The path may
        // itself contain semicolons when quoted. Only the declared type matters.
        using var data = reader.ReadSubtree();
        while (data.Read())
        {
            if (data.Depth != 1 || data.NodeType != XmlNodeType.Element || data.Name != "value") continue;
            var value = data.ReadElementContentAsString().Trim();
            var start = value.StartsWith("\"", StringComparison.Ordinal) ? value.LastIndexOf('"') + 1 : 0;
            var separator = value.IndexOf(';', start);
            return separator >= 0 && value.Substring(separator + 1).Split(',', ';')[0].Trim() == "System.String";
        }
        return false;
    }

    private void Report(ITaskItem item, int line, bool asError, string message)
    {
        var path = item.GetMetadata("FullPath");
        if (asError)
            Log.LogError(null, DiagnosticId, null, path, line, 1, 0, 0, "{0}", message);
        else
            Log.LogWarning(null, DiagnosticId, null, path, line, 1, 0, 0, "{0}", message);
    }
}
