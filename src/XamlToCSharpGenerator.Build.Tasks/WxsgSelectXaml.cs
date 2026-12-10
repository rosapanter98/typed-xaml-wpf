using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Selects XAML for generation while preserving native Page/App membership.</summary>
public sealed class WxsgSelectXaml : Microsoft.Build.Utilities.Task
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string PresentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    public ITaskItem[] Pages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Applications { get; set; } = Array.Empty<ITaskItem>();
    public string DefaultCompile { get; set; } = "true";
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
                var root = ReadAttributes(reader);
                var rootName = reader.Name;
                var hasClass = root.Keys.Any(name => IsClassAttribute(name, root));
                var automaticSelection = automatic && !explicitSelection &&
                    (hasClass || !isApp && IsPresentationResourceDictionary(rootName, root)) &&
                    HasTypedXamlSignal(reader);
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
                        if (classedResourceDictionaries is not null && IsPresentationResourceDictionary(rootName, root))
                            classedResourceDictionaries.Add(item);
                    }
                    code.RemoveRange(code.Count - 2, 2);
                    if (migrationCandidates is not null && !explicitSelection)
                    {
                        var candidate = new TaskItem(item);
                        candidate.SetMetadata("SourceItemGroup", isApp ? "TypedXamlMigrationApplicationDefinition" : "TypedXamlMigrationPage");
                        migrationCandidates.Add(candidate);
                    }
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
            var resourceContext = hasSelectedInput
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
        foreach (var candidate in migrationCandidates ?? Enumerable.Empty<ITaskItem>())
        {
            var path = candidate.GetMetadata("FullPath");
            if (paths.ContainsKey(path)) continue;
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

    private static bool IsClassAttribute(string name, Dictionary<string, string> attributes)
    {
        var colon = name.IndexOf(':');
        if (colon <= 0 || name.Substring(colon + 1) != "Class") return false;
        var prefix = name.Substring(0, colon);
        if (!attributes.TryGetValue("xmlns:" + prefix, out var ns)) return prefix == "x";
        return ns == XamlNamespace || ns == "http://schemas.microsoft.com/winfx/2009/xaml";
    }

    private static bool IsPresentationResourceDictionary(string name, Dictionary<string, string> attributes)
    {
        var colon = name.IndexOf(':');
        if (colon < 0)
            return name == "ResourceDictionary" &&
                (!attributes.TryGetValue("xmlns", out var defaultNamespace) || defaultNamespace == PresentationNamespace);

        return name.Substring(colon + 1) == "ResourceDictionary" &&
            attributes.TryGetValue("xmlns:" + name.Substring(0, colon), out var xmlNamespace) &&
            xmlNamespace == PresentationNamespace;
    }

    private static bool HasTypedXamlSignal(XmlReader reader)
    {
        var namespaces = new XmlNamespaceManager(reader.NameTable);
        namespaces.AddNamespace("x", XamlNamespace);
        namespaces.AddNamespace(string.Empty, PresentationNamespace);
        try
        {
            do
            {
                if (reader.NodeType == XmlNodeType.EndElement)
                {
                    namespaces.PopScope();
                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element) continue;
                namespaces.PushScope();

                // Any alias for Typed XAML can select the file. Route retired
                // declarations to the compiler so it can report the upgrade error.
                while (reader.MoveToNextAttribute())
                {
                    var name = reader.Name;
                    if (name != "xmlns" && !name.StartsWith("xmlns:", StringComparison.Ordinal)) continue;
                    var uri = reader.Value;
                    if (uri is "urn:typed-xaml" or "urn:wxsg" ||
                        uri.StartsWith("urn:typed-xaml?", StringComparison.Ordinal) ||
                        uri.StartsWith("urn:wxsg?", StringComparison.Ordinal))
                        return true;
                    if (name == "xmlns") namespaces.AddNamespace(string.Empty, uri);
                    if (name.Length > "xmlns:".Length && name is not ("xmlns:xml" or "xmlns:xmlns"))
                        namespaces.AddNamespace(name.Substring("xmlns:".Length), reader.Value);
                }

                reader.MoveToElement();
                while (reader.MoveToNextAttribute())
                {
                    var name = reader.Name;
                    var colon = name.IndexOf(':');
                    if (colon > 0 && name.Substring(colon + 1) == "DataType" &&
                        namespaces.LookupNamespace(name.Substring(0, colon)) is XamlNamespace or "urn:typed-xaml:scope" or "urn:wxsg:scope")
                        return true;
                    if (HasBindingTypeHint(reader.Value, namespaces)) return true;
                }

                reader.MoveToElement();
                if (reader.IsEmptyElement) namespaces.PopScope();
            }
            while (reader.Read());
        }
        catch (XmlException)
        {
            // Unless a signal has already selected the file, leave parse diagnostics to WPF.
        }
        return false;
    }

    // This is an automatic-selection signal. The compiler owns parsing and validation.
    private static bool HasBindingTypeHint(string attribute, XmlNamespaceManager namespaces)
    {
        if (attribute.IndexOf(":DataType", StringComparison.Ordinal) < 0) return false;
        var value = attribute.Trim();
        if (value.Length < 3 || value[0] != '{' || value[value.Length - 1] != '}') return false;

        var start = 1;
        while (start < value.Length && char.IsWhiteSpace(value[start])) start++;
        var end = start;
        while (end < value.Length && !char.IsWhiteSpace(value[end]) && value[end] is not (',' or '}')) end++;
        var head = value.Substring(start, end - start);
        var prefixEnd = head.IndexOf(':');
        var prefix = prefixEnd < 0 ? string.Empty : head.Substring(0, prefixEnd);
        var name = prefixEnd < 0 ? head : head.Substring(prefixEnd + 1);
        if (name is not ("Binding" or "BindingExtension") || namespaces.LookupNamespace(prefix) != PresentationNamespace)
            return false;

        var argumentStart = end;
        var nesting = 0;
        var quote = '\0';
        for (var index = end; index < value.Length - 1; index++)
        {
            var current = value[index];
            if (current == '\\') { index++; continue; }
            if (quote != '\0')
            {
                if (current == quote) quote = '\0';
                continue;
            }
            if (current is '\'' or '"') quote = current;
            else if (current is '{' or '[' or '(') nesting++;
            else if (current is '}' or ']' or ')') nesting--;
            else if (nesting == 0 && current == ',') argumentStart = index + 1;
            else if (nesting == 0 && current == '=')
            {
                var option = value.Substring(argumentStart, index - argumentStart).Trim();
                var colon = option.IndexOf(':');
                if (colon > 0 && option.Substring(colon + 1) == "DataType" &&
                    namespaces.LookupNamespace(option.Substring(0, colon)) == XamlNamespace)
                    return true;
            }
        }
        return false;
    }

    private static Dictionary<string, string> ReadAttributes(XmlReader reader)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.MoveToNextAttribute()) result[reader.Name] = reader.Value;
        reader.MoveToElement();
        return result;
    }
}
