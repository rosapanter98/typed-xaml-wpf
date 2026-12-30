using System.Globalization;
using System.Xml;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record EjectionPage(string OriginalPath, string PreparedPath, string ItemKind,
        NativeXamlSourceMap Provenance, string? GeneratedSource)
    {
        public string? AdapterPath => GeneratedSource is null ? null :
            Path.Combine(Path.GetDirectoryName(OriginalPath)!, "TypedXaml.Ejected." + Path.GetFileName(GeneratedSource));
    }
    private sealed record EjectionExport(string Framework, IReadOnlyList<EjectionPage> Pages, string? SharedSource,
        string? HotReloadSource, bool IncludeBindingBatch);

    private static IReadOnlyList<EjectionExport> ReadEjectionExports(string directory, string buildRoot, string project, bool expand = false)
    {
        const string noExports = "The build produced no Native ejection exports for the requested project.";
        if (!Directory.Exists(directory))
            throw new InvalidDataException(noExports);

        EnsureOrdinaryEjectionDirectory(directory);
        var receipts = Directory.GetFiles(directory, "*.eject");
        if (receipts.Length == 0)
            throw new InvalidDataException(noExports);

        EnsureOrdinaryEjectionDirectory(buildRoot);
        var projectPath = Path.GetFullPath(project);
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        var projectName = Path.GetFileNameWithoutExtension(projectPath);
        var exports = new List<EjectionExport>(receipts.Length);
        var frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var intermediateDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var receipt in receipts)
        {
            EnsureOrdinaryFile(receipt);
            var lines = File.ReadAllLines(receipt);
            var fields = lines.Length == 1 ? lines[0].Split('|') : [];
            if (fields.Length != 7 || fields[6] is not ("" or "true") ||
                fields[0] != "Project" || !SameFullPath(fields[1], projectPath) ||
                string.IsNullOrWhiteSpace(fields[2]) || !frameworks.Add(fields[2]) ||
                !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var pageCount) ||
                !int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out var sourceCount))
                throw new InvalidDataException($"Invalid or duplicate Native ejection receipt {Path.GetFileName(receipt)}.");

            var framework = fields[2];
            var intermediate = Path.TrimEndingDirectorySeparator(NativePublicationStore.Confined(buildRoot,
                ReadEjectionPath(fields[3])));
            EnsureOrdinaryEjectionDirectory(intermediate);
            if (!intermediateDirectories.Add(intermediate))
                throw new InvalidDataException($"Multiple Native ejection receipts use {intermediate}.");

            var store = new NativePublicationStore(intermediate);
            // A fresh isolated build should never need to recover an older publication.
            var latest = store.RecordPaths().OrderByDescending(Path.GetFileName, StringComparer.Ordinal).FirstOrDefault();
            var publication = latest is null ? null : store.ReadRecord(latest);
            var outputs = publication?.Document.DocumentElement;
            if (outputs is null || !SameFullPath(outputs.GetAttribute("ProjectDirectory"), projectDirectory) ||
                !string.Equals(outputs.GetAttribute("ProjectName"), projectName, StringComparison.Ordinal))
                throw new InvalidDataException($"No complete Native publication owned by {projectName} [{framework}].");

            var originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pages = new List<EjectionPage>();
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? sharedSource = null;
            if (expand && outputs.SelectSingleNode("Source[@Kind='BindingSupport']") is XmlElement support)
            {
                sharedSource = NativePublicationStore.Confined(store.ContentRoot, ReadEjectionPath(support.GetAttribute("Path")));
                if (!sharedSource.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unexpected shared binding support file [{framework}].");
                sources.Add(sharedSource);
            }
            string? hotReloadSource = null;
            if (expand && outputs.SelectSingleNode("Source[@Kind='HotReloadSupport']") is XmlElement hotReload)
            {
                hotReloadSource = NativePublicationStore.Confined(store.ContentRoot, ReadEjectionPath(hotReload.GetAttribute("Path")));
                if (!hotReloadSource.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unexpected hot-reload support file [{framework}].");
                sources.Add(hotReloadSource);
            }
            foreach (XmlElement page in outputs.SelectNodes("Page")!)
            {
                var original = ReadEjectionPath(page.GetAttribute("OriginalPath"));
                var prepared = NativePublicationStore.Confined(store.ContentRoot, ReadEjectionPath(page.GetAttribute("Path")));
                if (!Path.GetExtension(original).Equals(".xaml", StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetExtension(prepared).Equals(".xaml", StringComparison.OrdinalIgnoreCase) ||
                    page.GetAttribute("SourceItemGroup") is not ("Page" or "ApplicationDefinition") ||
                    !originals.Add(original))
                    throw new InvalidDataException($"Invalid or duplicate XAML page in Native publication [{framework}].");

                EnsureOrdinaryFile(original);
                if (!NativeXamlSourceMap.TryParse(page.GetAttribute("SourceMap"), out var provenance) ||
                    provenance is null || !SameFullPath(provenance.OriginalPath, original))
                    throw new InvalidDataException($"The Native publication has no matching XAML source map for {original}.");
                // Native writes a page's optional adapter immediately after the Page record.
                // Publication preserves that order even when moving both files into the content store.
                string? generated = null;
                if (page.SelectSingleNode("following-sibling::*[1]") is XmlElement { Name: "Source" } source &&
                    (!expand || !source.HasAttribute("Kind")))
                {
                    generated = NativePublicationStore.Confined(store.ContentRoot, ReadEjectionPath(source.GetAttribute("Path")));
                    if (source.HasAttribute("Kind") || !generated.EndsWith(".native-bindings.g.cs", StringComparison.OrdinalIgnoreCase) ||
                        !sources.Add(generated))
                        throw new InvalidDataException($"Invalid or duplicate Native adapter for {original} [{framework}].");
                }
                pages.Add(new EjectionPage(original, prepared, page.GetAttribute("SourceItemGroup"), provenance, generated));
            }

            if (pages.Count != pageCount || sources.Count != sourceCount || sources.Count != outputs.SelectNodes("Source")!.Count)
                throw new InvalidDataException($"The Native publication does not match the ejection receipt [{framework}].");

            exports.Add(new EjectionExport(framework, pages, sharedSource, hotReloadSource, fields[6] == "true"));
        }

        return exports.OrderBy(export => export.Framework, StringComparer.Ordinal).ToArray();
    }

    private static void EnsureOrdinaryEjectionDirectory(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Native ejection requires an existing directory without filesystem redirects: {path}.");
    }

    private static string ReadEjectionPath(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Native ejection paths must be absolute.");

        return Path.GetFullPath(path);
    }

    private static bool SameFullPath(string first, string second) => Path.IsPathFullyQualified(first) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);
}
