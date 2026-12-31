using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Tool;

internal static class Doctor
{
    private static readonly Regex SlnProject = new(@"Project\([^)]+\)\s*=\s*""[^""]+"",\s*""([^""]+\.csproj)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    internal sealed record ProjectHealth(
        string Project,
        string TargetFrameworks,
        bool UseWpf,
        string? CoreVersion,
        string? ControlsVersion,
        string? Compact,
        string? HotReload,
        IReadOnlyList<string> Issues);

    internal static string ToolVersion => typeof(Doctor).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? typeof(Doctor).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    internal static int Run(string input, bool json)
    {
        var toolVersion = ToolVersion;
        var projects = DiscoverProjects(input);
        var centralCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var reports = new List<ProjectHealth>();

        foreach (var projectPath in projects)
        {
            if (!File.Exists(projectPath))
            {
                Console.Error.WriteLine($"Skipping {projectPath} because the file does not exist.");
                continue;
            }
            var projectDir = Path.GetDirectoryName(projectPath)!;
            if (!centralCache.TryGetValue(projectDir, out var centralVersions))
            {
                centralVersions = ReadCentralPackageVersions(projectDir);
                centralCache[projectDir] = centralVersions;
            }
            reports.Add(InspectProject(projectPath, toolVersion, centralVersions));
        }

        var wpfReports = reports.Where(r => r.UseWpf || r.CoreVersion is not null || r.ControlsVersion is not null).ToList();
        var issueCount = wpfReports.Sum(r => r.Issues.Count);

        if (json)
        {
            var payload = new
            {
                schemaVersion = 1,
                toolVersion,
                input,
                wpfProjectCount = wpfReports.Count,
                issueCount,
                projects = wpfReports
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return issueCount == 0 ? 0 : 1;
        }

        Console.WriteLine($"TypedXaml.Wpf.Tool {toolVersion}");
        Console.WriteLine($"Target: {input}");
        Console.WriteLine($"WPF projects inspected: {wpfReports.Count}");
        Console.WriteLine();

        if (wpfReports.Count == 0)
        {
            Console.WriteLine("No WPF projects found.");
            return 0;
        }

        foreach (var report in wpfReports)
        {
            var status = report.Issues.Count == 0 ? "OK" : $"{report.Issues.Count} issue(s)";
            Console.WriteLine($"[{status}] {Path.GetFileName(report.Project)} ({report.TargetFrameworks})");
            Console.WriteLine($"  TypedXaml.Wpf: {report.CoreVersion ?? "(none)"} | Controls: {report.ControlsVersion ?? "(none)"} | Compact: {report.Compact ?? "default"} | HotReload: {report.HotReload ?? "off"}");
            foreach (var issue in report.Issues)
                Console.WriteLine($"  ! {issue}");
        }

        Console.WriteLine();
        Console.WriteLine(issueCount == 0 ? "Doctor check passed with 0 issues." : $"Doctor found {issueCount} issue(s).");
        return issueCount == 0 ? 0 : 1;
    }

    private static List<string> DiscoverProjects(string input)
    {
        var ext = Path.GetExtension(input).ToLowerInvariant();
        if (ext == ".csproj") return [input];

        var root = Path.GetDirectoryName(input)!;
        var results = new List<string>();
        if (ext == ".sln")
        {
            foreach (Match match in SlnProject.Matches(File.ReadAllText(input)))
            {
                var full = Path.GetFullPath(Path.Combine(root, match.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar)));
                results.Add(full);
            }
        }
        else if (ext == ".slnx")
        {
            var doc = XDocument.Load(input);
            foreach (var elem in doc.Descendants("Project"))
            {
                var rel = (string?)elem.Attribute("Path");
                if (!string.IsNullOrWhiteSpace(rel) && rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                    results.Add(Path.GetFullPath(Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar))));
            }
        }
        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Dictionary<string, string> ReadCentralPackageVersions(string startDir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var current = new DirectoryInfo(startDir);
        while (current is not null)
        {
            var props = Path.Combine(current.FullName, "Directory.Packages.props");
            if (File.Exists(props))
            {
                var hasParentImport = false;
                try
                {
                    var doc = XDocument.Load(props);
                    foreach (var item in doc.Descendants().Where(e => e.Name.LocalName == "PackageVersion"))
                    {
                        var id = ((string?)item.Attribute("Include") ?? (string?)item.Attribute("Update"))?.Trim();
                        var ver = ((string?)item.Attribute("Version") ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value)?.Trim();
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(ver) && !map.ContainsKey(id))
                            map[id] = ver;
                    }
                    hasParentImport = doc.Descendants().Any(e => e.Name.LocalName == "Import");
                }
                catch { }
                if (!hasParentImport) break;
            }
            current = current.Parent;
        }
        return map;
    }

    private static bool InheritsUseWpfFromDirectoryProps(string startDir)
    {
        var current = new DirectoryInfo(startDir);
        while (current is not null)
        {
            var props = Path.Combine(current.FullName, "Directory.Build.props");
            if (File.Exists(props))
            {
                var hasParentImport = false;
                try
                {
                    var doc = XDocument.Load(props);
                    var val = doc.Descendants()
                        .Where(e => e.Name.LocalName == "PropertyGroup")
                        .SelectMany(g => g.Elements())
                        .LastOrDefault(e => e.Name.LocalName.Equals("UseWPF", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                    if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                        return true;
                    hasParentImport = doc.Descendants().Any(e => e.Name.LocalName == "Import");
                }
                catch { }
                if (!hasParentImport) break;
            }
            current = current.Parent;
        }
        return false;
    }

    private static ProjectHealth InspectProject(string path, string toolVersion, Dictionary<string, string> centralVersions)
    {
        var doc = XDocument.Load(path);
        var allGroups = doc.Descendants().Where(e => e.Name.LocalName == "PropertyGroup").ToList();
        var unconditionalProps = allGroups
            .Where(g => g.Attribute("Condition") is null)
            .SelectMany(g => g.Elements())
            .Where(e => e.Attribute("Condition") is null)
            .ToList();
        var allProps = allGroups.SelectMany(g => g.Elements()).ToList();
        string? UnconditionalProp(string name) => unconditionalProps.LastOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
        string? AnyProp(string name) => UnconditionalProp(name) ?? allProps.LastOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();

        var tfm = AnyProp("TargetFrameworks") ?? AnyProp("TargetFramework") ?? "(unspecified)";
        var projectDir = Path.GetDirectoryName(path) ?? ".";
        var useWpf = bool.TryParse(AnyProp("UseWPF"), out var projectUseWpf)
            ? projectUseWpf
            : InheritsUseWpfFromDirectoryProps(projectDir);
        var compact = AnyProp("TypedXamlCompact");
        var hotReload = AnyProp("TypedXamlHotReload");
        var backend = UnconditionalProp("TypedXamlBackend");

        string? PackageVer(string id)
        {
            var elem = doc.Descendants()
                .Where(e => e.Name.LocalName == "PackageReference")
                .FirstOrDefault(e => string.Equals(((string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))?.Trim(), id, StringComparison.OrdinalIgnoreCase));
            if (elem is null) return null;
            var v = ((string?)elem.Attribute("VersionOverride") ??
                     elem.Elements().FirstOrDefault(e => e.Name.LocalName == "VersionOverride")?.Value ??
                     (string?)elem.Attribute("Version") ??
                     elem.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value)?.Trim();
            if (string.IsNullOrWhiteSpace(v) && centralVersions.TryGetValue(id, out var central))
                v = central;
            return string.IsNullOrWhiteSpace(v) ? "(implicit)" : v;
        }

        var coreVersion = PackageVer("TypedXaml.Wpf");
        var controlsVersion = PackageVer("TypedXaml.Wpf.Controls");
        var issues = new List<string>();
        var resolvedCore = ResolvedVersion(projectDir, "TypedXaml.Wpf", coreVersion);
        var resolvedControls = ResolvedVersion(projectDir, "TypedXaml.Wpf.Controls", controlsVersion);

        if ((coreVersion is not null || controlsVersion is not null) && !useWpf)
            issues.Add("References TypedXaml.Wpf* but <UseWPF>true</UseWPF> is not set in the project file.");
        if (resolvedCore is not null && resolvedControls is not null &&
            !string.Equals(resolvedCore, resolvedControls, StringComparison.OrdinalIgnoreCase))
            issues.Add($"Version mismatch: TypedXaml.Wpf ({resolvedCore}) != TypedXaml.Wpf.Controls ({resolvedControls}).");
        if (string.Equals(backend, "SourceGen", StringComparison.OrdinalIgnoreCase))
            issues.Add("TypedXamlBackend=SourceGen was retired in 1.0; remove TypedXamlBackend to use Native mode.");
        if (resolvedCore is not null && !string.Equals(resolvedCore, toolVersion, StringComparison.OrdinalIgnoreCase))
            issues.Add($"CLI tool version ({toolVersion}) differs from TypedXaml.Wpf ({resolvedCore}).");

        return new ProjectHealth(path, tfm, useWpf, coreVersion, controlsVersion, compact, hotReload, issues);
    }

    // Returns null when the project file alone does not decide the version.
    private static string? ResolvedVersion(string projectDir, string id, string? declared)
    {
        if (declared is null || declared == "(implicit)" || declared.Contains('$')) return null;
        if (declared.IndexOfAny(['[', '(', ']', ')', ',', '*']) < 0) return declared;
        if (declared.StartsWith('[') && declared.EndsWith(']') && !declared.Contains(',')) return declared[1..^1].Trim();
        // Only a restore knows which version a range or floating version selects.
        try
        {
            using var stream = File.OpenRead(Path.Combine(projectDir, "obj", "project.assets.json"));
            using var assets = JsonDocument.Parse(stream);
            return assets.RootElement.GetProperty("libraries").EnumerateObject().Select(library => library.Name.Split('/'))
                .FirstOrDefault(name => name.Length == 2 && name[0].Equals(id, StringComparison.OrdinalIgnoreCase))?[1];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
