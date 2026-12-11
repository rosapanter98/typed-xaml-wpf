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
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;
    public string ManifestFile { get; set; } = string.Empty;
    public string AssemblyName { get; set; } = string.Empty;
    public bool NativeConstruction { get; set; }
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
    [Output] public ITaskItem[] SelectedGeneratedCode { get; set; } = Array.Empty<ITaskItem>();
    [Output] public bool HasGenerated { get; set; }
    [Output] public bool SelectionChanged { get; set; }

    public override bool Execute()
    {
        var defaultValue = DefaultCompile.Trim();
        var automatic = NativeConstruction && defaultValue.Equals("auto", StringComparison.OrdinalIgnoreCase);
        if (!bool.TryParse(defaultValue, out var defaultCompile) && !automatic)
        {
            Error("TX0300", null, NativeConstruction
                ? "TypedXamlDefaultCompile requires true, false, or auto."
                : "TypedXamlDefaultCompile requires true or false.");
            return false;
        }
        var discovery = new WpfNativeXamlDiscovery(automatic ? GlobalXmlnsPrefixes : null);
        var selected = new List<ITaskItem>(); var native = new List<ITaskItem>(); var classless = new List<ITaskItem>();
        var dictionaries = new List<ITaskItem>();
        var selectedApps = new List<ITaskItem>(); var nativeApps = new List<ITaskItem>();
        var code = new List<ITaskItem>(); var manifest = new List<string>();
        var migrationCandidates = CollectDesignTimeInputs && automatic ? new List<ITaskItem>() : null;
        var classedResourceDictionaries = CollectDesignTimeInputs ? new List<ITaskItem>() : null;
        var project = Path.GetFullPath(ProjectDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var intermediate = Path.GetFullPath(Path.IsPathRooted(IntermediateDirectory) ? IntermediateDirectory : Path.Combine(project, IntermediateDirectory))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var input in Pages.Concat(Applications))
        {
            var isApp = Applications.Contains(input);
            try
            {
                var fullPath = input.GetMetadata("FullPath");
                if (string.IsNullOrEmpty(fullPath)) fullPath = Path.GetFullPath(Path.Combine(project, input.ItemSpec));
                var metadata = input.GetMetadata("TypedXamlCompile").Trim();

                var requested = defaultCompile;
                var explicitSelection = metadata.Length != 0;
                if (explicitSelection && !bool.TryParse(metadata, out requested))
                {
                    Error("TX0300", fullPath, "TypedXamlCompile requires true or false.");
                    continue;
                }

                // Simpler XAML permits an implicit WPF root namespace and omitted prefix
                // declarations. Resolve the local declarations we need during classification.
                using var inputStream = NativeInputFile.OpenRead(fullPath);
                using var reader = new XmlTextReader(fullPath, inputStream)
                    { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                reader.MoveToContent();
                var root = WpfNativeXamlDiscovery.ReadAttributes(reader);
                var rootName = reader.Name;
                var hasClass = root.Keys.Any(name => discovery.IsClassAttribute(name, root));
                var isResourceDictionary = !isApp && (automatic || CollectDesignTimeInputs) &&
                    discovery.IsPresentationResourceDictionary(rootName, root);
                var automaticSelection = automatic && !explicitSelection &&
                    (hasClass || isResourceDictionary) &&
                    discovery.HasTypedXamlSignal(reader);
                requested |= automaticSelection;

                // The native compiler still verifies the resolved ResourceDictionary type.
                var namespaceOnly = NativeConstruction && !isApp && !hasClass && requested &&
                    (explicitSelection || automaticSelection);
                if (!hasClass && explicitSelection && requested && !namespaceOnly)
                {
                    Error("TX0301", fullPath, NativeConstruction && isApp
                        ? "TypedXamlCompile=true requires classed ApplicationDefinition XAML (x:Class)."
                        : "TypedXamlCompile=true requires classed XAML (x:Class). Classless dictionaries remain native.");
                    continue;
                }
                var item = new TaskItem(input);
                if (NativeConstruction) item.SetMetadata("WxsgNamespaceOnly", namespaceOnly ? "true" : "false");
                if (CollectDesignTimeInputs && automaticSelection) item.SetMetadata("TypedXamlAutomaticSelection", "true");
                var relative = fullPath.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? fullPath.Substring(project.Length) : Path.GetFileName(fullPath);
                var link = input.GetMetadata("Link");
                var target = input.GetMetadata("TargetPath");
                // Native WPF resolves Page identity from LogicalName/Link/source, not TargetPath.
                var physicalTarget = !string.IsNullOrEmpty(link) ? link : !NativeConstruction && !string.IsNullOrEmpty(target) ? target : relative;
                var logical = input.GetMetadata("LogicalName");
                target = string.IsNullOrEmpty(logical) ? physicalTarget : logical;
                if (Path.IsPathRooted(physicalTarget) || physicalTarget.Replace('\\', '/').Split('/').Any(part => part == ".."))
                { Error("TX0300", fullPath, "The XAML Link/TargetPath must stay inside the project's resource paths."); continue; }
                if (NativeConstruction) item.SetMetadata("WxsgOriginalTargetPath", input.GetMetadata("TargetPath"));
                item.SetMetadata("WxsgPhysicalTargetPath", physicalTarget.Replace('\\', '/'));
                item.SetMetadata("TargetPath", target.Replace('\\', '/'));
                item.SetMetadata("WxsgBamlFile", Path.Combine(intermediate, Path.ChangeExtension(relative, ".baml")));
                code.Add(new TaskItem(Path.Combine(intermediate, Path.ChangeExtension(relative, ".g.cs"))));
                code.Add(new TaskItem(Path.Combine(intermediate, Path.ChangeExtension(relative, ".g.i.cs"))));
                if (root.TryGetValue("StartupUri", out var startup)) item.SetMetadata("WxsgStartupUri", startup);
                var selection = (isApp ? "App" : "Page") + "|" + fullPath + "|" +
                    (namespaceOnly ? "PreparedDictionary" : hasClass && requested ? "Generated" : "Native") + "|" + target;
                if (NativeConstruction)
                    selection += "|" + string.Join("|", new[] { physicalTarget, link, input.GetMetadata("TargetPath"), logical }
                        .Select(value => value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value));
                manifest.Add(selection);
                if (namespaceOnly) { dictionaries.Add(item); code.RemoveRange(code.Count - 2, 2); }
                else if (!hasClass) { if (isApp) nativeApps.Add(item); else classless.Add(item); code.RemoveRange(code.Count - 2, 2); }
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
                    code.RemoveRange(code.Count - 2, 2);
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
        foreach (var app in NativeConstruction ? Array.Empty<ITaskItem>() : nativeApps.ToArray())
        {
            var startup = NormalizeStartupUri(app.GetMetadata("WxsgStartupUri"), app.GetMetadata("TargetPath"));
            if (selected.Any(page => string.Equals(page.GetMetadata("TargetPath"), startup, StringComparison.OrdinalIgnoreCase)))
                Error("TX0303", app.ItemSpec, "A native Application StartupUri cannot load a generated view. Select the Application too, or construct the view by type.");
        }
        if (Log.HasLoggedErrors) return false;
        SelectedPages = selected.ToArray(); SelectedResourceDictionaries = dictionaries.ToArray();
        NativePages = native.ToArray(); ClasslessPages = classless.ToArray();
        SelectedApplications = selectedApps.ToArray(); NativeApplications = nativeApps.ToArray(); SelectedGeneratedCode = code.ToArray();
        if (CollectDesignTimeInputs)
        {
            var hasSelectedInput = selected.Count + selectedApps.Count + dictionaries.Count != 0;
            var resourceContext = hasSelectedInput || migrationCandidates is { Count: > 0 }
                ? classless.Concat(classedResourceDictionaries!).Concat(nativeApps)
                : Array.Empty<ITaskItem>();
            CollectEditorFiles(migrationCandidates, resourceContext);
        }
        HasGenerated = selected.Count + selectedApps.Count != 0;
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

    private string? NormalizeStartupUri(string value, string appTarget)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
        var path = value.Trim().Replace('\\', '/');
        const string pack = "pack://application:,,,/";
        var rooted = path.StartsWith(pack, StringComparison.OrdinalIgnoreCase) || path.StartsWith("/", StringComparison.Ordinal);
        if (path.StartsWith(pack, StringComparison.OrdinalIgnoreCase)) path = path.Substring(pack.Length);
        else if (path.IndexOf("://", StringComparison.Ordinal) >= 0) return null;
        path = path.TrimStart('/');
        var component = path.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (component >= 0)
        {
            var assembly = path.Substring(0, component).Split(';')[0];
            if (!string.Equals(assembly, AssemblyName, StringComparison.OrdinalIgnoreCase)) return null;
            path = path.Substring(component + ";component/".Length);
            rooted = true;
        }
        if (!Uri.TryCreate(new Uri("http://wxsg.invalid/" + (rooted ? "" : appTarget.Replace('\\', '/'))), path, out var uri)) return null;
        return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
    }

    private void Error(string code, string? file, string message)
        => Log.LogError(null, code, null, file, 0, 0, 0, 0, message);
}
