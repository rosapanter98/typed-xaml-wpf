using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Selects classed XAML for generation while preserving native Page/App membership.</summary>
public sealed class WxsgSelectXaml : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] Pages { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Applications { get; set; } = Array.Empty<ITaskItem>();
    public string DefaultCompile { get; set; } = "true";
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;
    public string ManifestFile { get; set; } = string.Empty;
    public string AssemblyName { get; set; } = string.Empty;
    public bool NativeConstruction { get; set; }
    public bool WriteManifest { get; set; } = true;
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
        if (!bool.TryParse(DefaultCompile.Trim(), out var defaultCompile))
        { Error("WXSG0300", null, "WpfXsgDefaultCompile requires true or false."); return false; }
        var selected = new List<ITaskItem>(); var native = new List<ITaskItem>(); var classless = new List<ITaskItem>();
        var dictionaries = new List<ITaskItem>();
        var selectedApps = new List<ITaskItem>(); var nativeApps = new List<ITaskItem>();
        var code = new List<ITaskItem>(); var manifest = new List<string>();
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
                var metadata = input.GetMetadata("WpfXsgCompile").Trim();
                if (metadata.Length != 0 && !bool.TryParse(metadata, out _))
                { Error("WXSG0300", fullPath, "WpfXsgCompile requires true or false."); continue; }
                var requested = metadata.Length == 0 ? defaultCompile : bool.Parse(metadata);
                var root = ReadRoot(fullPath);
                var hasClass = root.Any(attribute => IsClassAttribute(attribute.Key, root));
                // Classless pages are opt-in even when classed XAML is selected by default.
                // The native compiler verifies the canonical ResourceDictionary root.
                var namespaceOnly = NativeConstruction && !isApp && !hasClass && metadata.Length != 0 && requested;
                if (!hasClass && metadata.Length != 0 && requested && !namespaceOnly)
                {
                    Error("WXSG0301", fullPath, NativeConstruction && isApp
                        ? "WpfXsgCompile=true requires classed ApplicationDefinition XAML (x:Class)."
                        : "WpfXsgCompile=true requires classed XAML (x:Class). Classless dictionaries remain native.");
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
                { Error("WXSG0300", fullPath, "The XAML Link/TargetPath must stay inside the project's resource paths."); continue; }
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
                else { if (isApp) nativeApps.Add(item); else native.Add(item); code.RemoveRange(code.Count - 2, 2); }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
            { Error("WXSG0300", input.ItemSpec, "Cannot classify XAML: " + error.Message); }
        }
        foreach (var app in NativeConstruction ? Array.Empty<ITaskItem>() : nativeApps.ToArray())
        {
            var startup = NormalizeStartupUri(app.GetMetadata("WxsgStartupUri"), app.GetMetadata("TargetPath"));
            if (selected.Any(page => string.Equals(page.GetMetadata("TargetPath"), startup, StringComparison.OrdinalIgnoreCase)))
                Error("WXSG0303", app.ItemSpec, "A native Application StartupUri cannot load a generated view. Select the Application too, or construct the view by type.");
        }
        if (Log.HasLoggedErrors) return false;
        SelectedPages = selected.ToArray(); SelectedResourceDictionaries = dictionaries.ToArray();
        NativePages = native.ToArray(); ClasslessPages = classless.ToArray();
        SelectedApplications = selectedApps.ToArray(); NativeApplications = nativeApps.ToArray(); SelectedGeneratedCode = code.ToArray();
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
        return ns == "http://schemas.microsoft.com/winfx/2006/xaml" || ns == "http://schemas.microsoft.com/winfx/2009/xaml";
    }

    private static Dictionary<string, string> ReadRoot(string path)
    {
        // Namespace resolution belongs to the compiler. Read root attributes structurally
        // without requiring the optional/global xmlns declarations used by simpler XAML.
        using var reader = new XmlTextReader(path) { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        reader.MoveToContent();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.MoveToNextAttribute()) result[reader.Name] = reader.Value;
        return result;
    }
}
