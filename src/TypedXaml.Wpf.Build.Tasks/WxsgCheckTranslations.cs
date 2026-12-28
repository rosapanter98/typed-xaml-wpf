using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Checks the string keys of existing satellite resources without changing runtime fallback.</summary>
public sealed partial class WxsgCheckTranslations : Microsoft.Build.Utilities.Task
{
    private const string DiagnosticId = "TX0244";

    [Required]
    public ITaskItem[] Resources { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] LocalizedFormats { get; set; } = Array.Empty<ITaskItem>();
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
        var sets = ResourceSets().ToArray();
        var pairs = ResourcePairs(sets).ToLookup(resource => resource.Neutral);
        var formats = FormatKeys(sets);
        foreach (var source in sets.Where(set => set.Culture.Length == 0))
        {
            var neutral = source.Item;
            formats.TryGetValue(neutral, out var uses);
            if (uses is null && !pairs.Contains(neutral)) continue;
            var original = ReadStrings(neutral, asError, uses, out var rootLine);
            if (original is null) continue;
            // A generated or hand-written property can outlive its .resx entry.
            // Check only mapped, formatted usages, even when the last string was removed.
            if (uses is not null)
                foreach (var key in uses.Keys)
                    if (!original.Contains(key))
                        Report(neutral, rootLine, asError,
                            $"The neutral resource is missing string key '{key}' used by a formatted localization.");
            if (original.Count == 0) continue;

            foreach (var resource in pairs[neutral])
            {
                var translated = ReadStrings(resource.Item, asError, uses, out var line);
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

    private Dictionary<ITaskItem, Dictionary<string, HashSet<int>>> FormatKeys(
        (string Name, string Culture, ITaskItem Item, bool ExactSuffix)[] sets)
    {
        var result = new Dictionary<ITaskItem, Dictionary<string, HashSet<int>>>();
        if (LocalizedFormats.Length == 0) return result;
        var sources = sets.Where(set => set.Culture.Length == 0)
            .ToLookup(set => set.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var format in LocalizedFormats)
        {
            var name = format.GetMetadata("BaseName");
            var key = format.GetMetadata("ResourceKey");
            if (name.Length == 0 || key.Length == 0 || key.StartsWith(">>", StringComparison.Ordinal) ||
                !int.TryParse(format.GetMetadata("Arguments"), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
                count <= 0) continue;

            var candidates = sources[name];
            var source = candidates.FirstOrDefault(item => item.Name == name && item.ExactSuffix);
            if (source.Item is null && candidates.Count() == 1) source = candidates.First();
            if (source.Item is null) continue;
            if (!result.TryGetValue(source.Item, out var keys))
                result.Add(source.Item, keys = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal));
            if (!keys.TryGetValue(key, out var counts)) keys.Add(key, counts = new HashSet<int>());
            counts.Add(count);
        }
        return result;
    }

    private static IEnumerable<(ITaskItem Neutral, string Culture, ITaskItem Item)> ResourcePairs(
        (string Name, string Culture, ITaskItem Item, bool ExactSuffix)[] sets)
    {
        // ResourceManager looks up the exact manifest name first, then permits
        // a unique case-insensitive match. String keys remain case-sensitive.
        foreach (var group in sets.GroupBy(resource => resource.Name, StringComparer.OrdinalIgnoreCase))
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

    private HashSet<string>? ReadStrings(ITaskItem item, bool asError,
        Dictionary<string, HashSet<int>>? formats, out int insertionLine)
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
                if (string.IsNullOrEmpty(key) || key!.StartsWith(">>", StringComparison.Ordinal)) continue;
                var line = ((IXmlLineInfo)reader).LineNumber;
                if (!IsStringResource(reader, out var fileReference)) continue;
                keys.Add(key);
                if (fileReference || formats is null || !formats.TryGetValue(key, out var counts)) continue;
                var text = ReadValue(reader);
                foreach (var count in counts)
                    if (FormatProblem(text, count) is { } error)
                        Report(item, line, asError, $"Localized format '{key}' {error}");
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

    private static bool IsStringResource(XmlReader reader, out bool fileReference)
    {
        fileReference = false;
        var type = reader.GetAttribute("type");
        if (type is null || type.Length == 0) return true;
        var typeName = type.Split(',')[0].Trim();
        if (typeName == "System.String") return true;
        if (typeName != "System.Resources.ResXFileRef") return false;
        fileReference = true;

        // The designer stores path;type;encoding in the value. The path may
        // itself contain semicolons when quoted. Only the declared type matters.
        var value = ReadValue(reader).Trim();
        var start = value.StartsWith("\"", StringComparison.Ordinal) ? value.LastIndexOf('"') + 1 : 0;
        var separator = value.IndexOf(';', start);
        return separator >= 0 && value.Substring(separator + 1).Split(',', ';')[0].Trim() == "System.String";
    }

    private static string ReadValue(XmlReader reader)
    {
        using var data = reader.ReadSubtree();
        while (data.Read())
            if (data.Depth == 1 && data.NodeType == XmlNodeType.Element && data.Name == "value")
                return data.ReadElementContentAsString();
        return string.Empty;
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
