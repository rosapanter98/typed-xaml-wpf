using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Selects XAML for generation while preserving native Page/App membership.</summary>
public sealed class WxsgSelectXaml : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] Pages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Applications { get; set; } = Array.Empty<ITaskItem>();
    public string DefaultCompile { get; set; } = "true";
    public string GlobalXmlnsPrefixes { get; set; } = string.Empty;
    public string Compact { get; set; } = "false";
    public string ImplicitProperties { get; set; } = "false";
    public string ImplicitExtensions { get; set; } = "false";
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    public string ManifestFile { get; set; } = string.Empty;
    public bool WriteManifest { get; set; } = true;
    public bool CollectDesignTimeInputs { get; set; }
    public ITaskItem[] ExistingDesignTimeAdditionalFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] DesignTimeAdditionalFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] DesignTimeResourceContext { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] DesignTimeMigrationContext { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] SelectedPages { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] SelectedResourceDictionaries { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] NativePages { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] ClasslessPages { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] SelectedApplications { get; set; } = Array.Empty<ITaskItem>();
    [Output] public ITaskItem[] NativeApplications { get; set; } = Array.Empty<ITaskItem>();
    [Output] public bool SelectionChanged { get; set; }

    public override bool Execute()
    {
        var defaultValue = DefaultCompile.Trim();
        var automatic = defaultValue.Equals("auto", StringComparison.OrdinalIgnoreCase);
        if (!bool.TryParse(defaultValue, out var defaultCompile) && !automatic)
        {
            Error("TX0300", null, "TypedXamlDefaultCompile requires true, false, or auto.");
            return false;
        }
        if (!bool.TryParse(Compact, out var compact))
        {
            Error("TX0300", null, "TypedXamlCompact requires true or false.");
            return false;
        }
        if (!bool.TryParse(ImplicitProperties, out var implicitProperties))
        {
            Error("TX0300", null, "TypedXamlImplicitProperties requires true or false.");
            return false;
        }
        if (!bool.TryParse(ImplicitExtensions, out var implicitExtensions))
        {
            Error("TX0300", null, "TypedXamlImplicitExtensions requires true or false.");
            return false;
        }
        var discovery = new WpfNativeXamlDiscovery(automatic ? GlobalXmlnsPrefixes : null, implicitProperties, implicitExtensions, compact);
        var selected = new List<ITaskItem>(); var native = new List<ITaskItem>(); var classless = new List<ITaskItem>();
        var dictionaries = new List<ITaskItem>();
        var selectedApps = new List<ITaskItem>(); var nativeApps = new List<ITaskItem>();
        var manifest = new List<string>();
        var migrationCandidates = CollectDesignTimeInputs && automatic ? new List<ITaskItem>() : null;
        var classedResourceDictionaries = CollectDesignTimeInputs ? new List<ITaskItem>() : null;
        var project = Path.GetFullPath(ProjectDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        // Snapshot MSBuild metadata on the task thread. Only independent file reads and
        // XML parsing run in parallel, and results and diagnostics keep project order.
        var inputs = Pages.Concat(Applications).Select(input =>
            new Selection(input, Applications.Contains(input), project, defaultCompile)).ToArray();
        var inspectDictionaries = automatic || CollectDesignTimeInputs;
        foreach (var selectionResult in NativeFileBatch.Process(inputs,
            input => input.Classify(discovery, automatic, inspectDictionaries)))
        {
            var input = selectionResult.Item;
            var fullPath = selectionResult.FullPath;
            var isApp = selectionResult.IsApplication;
            var explicitSelection = selectionResult.Explicit;
            var hasClass = selectionResult.HasClass;
            var isResourceDictionary = selectionResult.IsDictionary;
            var automaticSelection = selectionResult.Automatic;
            var requested = selectionResult.Requested || automaticSelection;
            if (selectionResult.Failure is { } failure)
            {
                Error("TX0300", selectionResult.InvalidMetadata ? fullPath : input.ItemSpec, failure);
                continue;
            }
            try
            {

                // The native compiler still verifies the resolved ResourceDictionary type.
                var namespaceOnly = !isApp && !hasClass && requested &&
                    (explicitSelection || automaticSelection);
                if (!hasClass && explicitSelection && requested && !namespaceOnly)
                {
                    Error("TX0301", fullPath, "TypedXamlCompile=true requires classed ApplicationDefinition XAML (x:Class).");
                    continue;
                }
                var item = new TaskItem(input);
                item.SetMetadata("WxsgNamespaceOnly", namespaceOnly ? "true" : "false");
                if (CollectDesignTimeInputs && automaticSelection) item.SetMetadata("TypedXamlAutomaticSelection", "true");
                var relative = fullPath.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? fullPath.Substring(project.Length) : Path.GetFileName(fullPath);
                var link = input.GetMetadata("Link");
                // Native WPF resolves Page identity from LogicalName/Link/source, not TargetPath.
                var physicalTarget = !string.IsNullOrEmpty(link) ? link : relative;
                var logical = input.GetMetadata("LogicalName");
                var target = string.IsNullOrEmpty(logical) ? physicalTarget : logical;
                if (Path.IsPathRooted(physicalTarget) || physicalTarget.Replace('\\', '/').Split('/').Any(part => part == ".."))
                { Error("TX0300", fullPath, "The XAML Link/TargetPath must stay inside the project's resource paths."); continue; }
                item.SetMetadata("WxsgOriginalTargetPath", input.GetMetadata("TargetPath"));
                item.SetMetadata("WxsgPhysicalTargetPath", physicalTarget.Replace('\\', '/'));
                item.SetMetadata("TargetPath", target.Replace('\\', '/'));
                var selection = (isApp ? "App" : "Page") + "|" + fullPath + "|" +
                    (namespaceOnly ? "PreparedDictionary" : hasClass && requested ? "Generated" : "Native") + "|" + target;
                selection += "|" + string.Join("|", new[] { physicalTarget, link, input.GetMetadata("TargetPath"), logical }
                    .Select(value => value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value));
                manifest.Add(selection);
                if (namespaceOnly) dictionaries.Add(item);
                else if (!hasClass) { if (isApp) nativeApps.Add(item); else classless.Add(item); }
                else if (requested) { if (isApp) selectedApps.Add(item); else selected.Add(item); }
                else
                {
                    if (isApp) nativeApps.Add(item);
                    else
                    {
                        native.Add(item);
                        if (classedResourceDictionaries is not null && isResourceDictionary)
                            classedResourceDictionaries.Add(item);
                    }
                }
                if (!requested && !explicitSelection && migrationCandidates is not null && (hasClass || isResourceDictionary))
                {
                    var candidate = new TaskItem(item);
                    candidate.SetMetadata("SourceItemGroup", isApp ? "TypedXamlMigrationApplicationDefinition" :
                        hasClass ? "TypedXamlMigrationPage" : "TypedXamlMigrationResourceDictionary");
                    migrationCandidates.Add(candidate);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
            { Error("TX0300", input.ItemSpec, "Cannot classify XAML: " + error.Message); }
        }
        if (Log.HasLoggedErrors) return false;
        SelectedPages = selected.ToArray(); SelectedResourceDictionaries = dictionaries.ToArray();
        NativePages = native.ToArray(); ClasslessPages = classless.ToArray();
        SelectedApplications = selectedApps.ToArray(); NativeApplications = nativeApps.ToArray();
        if (CollectDesignTimeInputs)
        {
            var hasSelectedInput = selected.Count + selectedApps.Count + dictionaries.Count != 0;
            var resourceContext = hasSelectedInput || migrationCandidates is { Count: > 0 }
                ? classless.Concat(classedResourceDictionaries!).Concat(nativeApps)
                : Array.Empty<ITaskItem>();
            CollectEditorFiles(migrationCandidates, resourceContext);
        }
        if (WriteManifest && !string.IsNullOrEmpty(ManifestFile))
        {
            var contents = string.Join("\n", manifest.OrderBy(line => line, StringComparer.OrdinalIgnoreCase)) + "\n";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(ManifestFile))!);
            SelectionChanged = !File.Exists(ManifestFile) || File.ReadAllText(ManifestFile) != contents;
            if (SelectionChanged) File.WriteAllText(ManifestFile, contents, new UTF8Encoding(false));
        }
        return true;
    }

    private void CollectEditorFiles(List<ITaskItem>? migrationCandidates, IEnumerable<ITaskItem> resourceContext)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ExistingDesignTimeAdditionalFiles)
        {
            var path = file.GetMetadata("FullPath");
            paths[path] = path;
        }

        var additions = new List<ITaskItem>();
        var migrationSidecars = new List<ITaskItem>();
        foreach (var candidate in migrationCandidates ?? Enumerable.Empty<ITaskItem>())
        {
            var path = candidate.GetMetadata("FullPath");
            if (paths.TryGetValue(path, out var additionalPath))
            {
                // Preserve the user's AdditionalFiles item and its metadata.
                var sidecar = new TaskItem(additionalPath);
                sidecar.SetMetadata("SourceItemGroup", candidate.GetMetadata("SourceItemGroup"));
                sidecar.SetMetadata("TargetPath", candidate.GetMetadata("TargetPath"));
                migrationSidecars.Add(sidecar);
                continue;
            }
            paths.Add(path, path);
            additions.Add(new TaskItem(candidate) { ItemSpec = path });
        }

        // Keep the user's AdditionalFiles item and use its path spelling for
        // Roslyn's case-sensitive editorconfig lookup.
        var sidecars = new List<ITaskItem>();
        foreach (var group in resourceContext.GroupBy(resource => resource.GetMetadata("FullPath"), StringComparer.OrdinalIgnoreCase))
        {
            var path = group.Key;
            if (!paths.TryGetValue(path, out var additionalPath))
            {
                additionalPath = path;
                paths.Add(path, path);
                additions.Add(new TaskItem(path));
            }
            var sidecar = new TaskItem(additionalPath);
            sidecar.SetMetadata("TargetPath", group.First().GetMetadata("TargetPath"));
            sidecars.Add(sidecar);
        }
        DesignTimeAdditionalFiles = additions.ToArray();
        DesignTimeResourceContext = sidecars.ToArray();
        DesignTimeMigrationContext = migrationSidecars.ToArray();
    }

    private sealed class Selection
    {
        internal readonly ITaskItem Item;
        internal readonly bool IsApplication, Explicit, Requested, InvalidMetadata;
        internal readonly string FullPath = string.Empty;
        internal bool HasClass, IsDictionary, Automatic;
        internal string? Failure;

        internal Selection(ITaskItem input, bool isApplication, string project, bool defaultCompile)
        {
            Item = input;
            IsApplication = isApplication;
            try
            {
                FullPath = input.GetMetadata("FullPath");
                if (FullPath.Length == 0) FullPath = Path.GetFullPath(Path.Combine(project, input.ItemSpec));
                var metadata = input.GetMetadata("TypedXamlCompile").Trim();
                Explicit = metadata.Length != 0;
                Requested = defaultCompile;
                if (Explicit && !bool.TryParse(metadata, out Requested))
                {
                    InvalidMetadata = true;
                    Failure = "TypedXamlCompile requires true or false.";
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { Failure = "Cannot classify XAML: " + error.Message; }
        }

        internal Selection Classify(WpfNativeXamlDiscovery discovery, bool automatic, bool inspectDictionaries)
        {
            if (Failure is not null) return this;
            try
            {
                // Implicit namespaces and omitted prefix declarations are valid in Simpler XAML.
                using var stream = NativeInputFile.OpenRead(FullPath);
                using var reader = new XmlTextReader(FullPath, stream)
                    { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                reader.MoveToContent();
                var root = WpfNativeXamlDiscovery.ReadAttributes(reader);
                var declared = root.Keys.Any(name => discovery.IsClassAttribute(name, root));
                var infer = !declared && !IsApplication && discovery.CanInferClass(reader.Name, root);
                var companion = infer && File.Exists(FullPath + ".cs");
                IsDictionary = !IsApplication && inspectDictionaries && discovery.IsPresentationResourceDictionary(reader.Name, root);
                // A stock classless Page remains native even with DefaultCompile=true. A compact
                // signal still routes missing companions to Roslyn for TX0236.
                var probe = automatic && !Explicit;
                // Omitting only x:Class is enough when the companion exists. Roslyn
                // checks the matching partial class before WPF compiles the markup.
                var signal = companion || (probe && (declared || IsDictionary || infer) || infer && Requested && !Explicit) &&
                    discovery.HasTypedXamlSignal(reader, allowCustomGridPlacement: !infer);
                HasClass = declared || infer && (signal || Explicit && Requested);
                Automatic = probe && signal;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
            { Failure = "Cannot classify XAML: " + error.Message; }
            return this;
        }
    }

    private void Error(string code, string? file, string message)
        => Log.LogError(null, code, null, file, 0, 0, 0, 0, message);
}
