using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static async Task MigrateSourceGenAsync(string project, string scratch, bool apply, CancellationToken token)
    {
        var edit = PrepareBackendSwitch(project);
        var sdk = new ProjectHookChecks(project);
        var inputs = await CheckBackendInputsAsync(project, sdk, token);
        if (!apply)
            await CheckBackendInputsAsync(project, sdk, token, inputs, preview: true);
        var (framework, files) = inputs;
        Console.WriteLine($"{project} [{framework}] TypedXamlBackend: SourceGen → Native");
        if (!apply)
        {
            Console.WriteLine($"Preview only. To switch, run dotnet typed-xaml migrate \"{project}\" --sourcegen --apply");
            return;
        }

        await ApplyMigrationsAsync([edit], token, async (_, verificationToken) =>
        {
            Console.WriteLine("Verifying the Native build. A failed check will revert the project edit.");
            await CheckBackendInputsAsync(project, sdk, verificationToken, inputs);
            using var run = new ToolRun(scratch);
            var result = await run.BuildAndReadAsync(project, verificationToken);
            var scans = result.Reports.Where(scan => string.Equals(scan.Project, project, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (scans is not [{ NativePages: not null } scan] || scan.Framework != framework || !files.SetEquals(scan.Files))
                throw new InvalidDataException("The Native build changed the project framework or XAML inputs. Reverting the switch.");
        });
        Console.WriteLine("Switched to Native. Test the affected views and resources in the running app.");
    }

    private sealed record BackendInputs(string Framework, HashSet<string> Files);

    private static async Task<BackendInputs> CheckBackendInputsAsync(
        string project, ProjectHookChecks sdk, CancellationToken token, BackendInputs? original = null, bool preview = false)
    {
        // An unconditional property changes every configuration. Keep the automatic
        // path to projects with the same inputs in the default, Debug and Release builds.
        const string unsupported = "Automatic switching requires one C# WPF target framework, a direct TypedXaml.Wpf reference and the same XAML inputs in Debug and Release.";
        string? framework = original?.Framework;
        HashSet<string>? files = original?.Files;
        string? defaultConfiguration = null;
        foreach (var configuration in new[] { "", "Debug", "Release" })
        {
            if (configuration == defaultConfiguration) continue;
            var arguments = new List<string>
            {
                "msbuild", project, "-nologo", "-nr:false",
                "-getProperty:Configuration,Configurations,TargetFramework,TargetFrameworks,UseWPF," + SourceGenReport.Properties,
                "-getItem:Page,ApplicationDefinition,PackageReference"
            };
            if (configuration.Length != 0) arguments.Add($"-p:Configuration={configuration}");
            // Preview simulates the switch. Apply checks the edited file without overriding imports.
            if (preview) arguments.Add("-p:TypedXamlBackend=Native");
            var output = await sdk.QuerySdkAsync($"Could not evaluate {project}.", arguments, token);
            using var result = JsonDocument.Parse(output);
            var properties = result.RootElement.GetProperty("Properties");
            var items = result.RootElement.GetProperty("Items");
            string Value(string name) => properties.GetProperty(name).GetString()?.Trim() ?? "";
            defaultConfiguration ??= Value("Configuration");
            framework ??= Value("TargetFramework");
            if (framework.Length == 0 || framework != Value("TargetFramework") || Value("TargetFrameworks").Length != 0 ||
                !Value("UseWPF").Equals("true", StringComparison.OrdinalIgnoreCase) ||
                Value("Configurations").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Any(name => name is not ("Debug" or "Release")) ||
                items.GetProperty("PackageReference").EnumerateArray().Count(item =>
                    string.Equals(item.GetProperty("Identity").GetString(), "TypedXaml.Wpf", StringComparison.OrdinalIgnoreCase)) != 1)
                throw new InvalidDataException(unsupported);

            if (original is null)
            {
                if (!new SourceGenReport(switching: true).Inspect(new Evaluation(project, framework), properties, items, token))
                    throw new InvalidDataException(unsupported);
            }
            else if (!Value("TypedXamlBackend").Equals("Native", StringComparison.OrdinalIgnoreCase) ||
                     Value("TypedXamlEnabled").Equals("false", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Native is inactive for {project} [{Value("Configuration")}].");

            var paths = items.GetProperty("Page").EnumerateArray().Concat(items.GetProperty("ApplicationDefinition").EnumerateArray())
                .Select(ProjectHookChecks.ReadFullPath).ToArray();
            files ??= paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (paths.Length == 0 || paths.Length != files.Count || !files.SetEquals(paths))
                throw new InvalidDataException(unsupported);
        }
        return new BackendInputs(framework!, files!);
    }

    private static PreparedMigration PrepareBackendSwitch(string project)
    {
        var input = ReadSourceDocument(project);
        using var reader = XmlReader.Create(new StringReader(input.Text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        var ns = root.Name.Namespace;
        var settings = root.Descendants().Where(item =>
            item.Name.LocalName.Equals("TypedXamlBackend", StringComparison.OrdinalIgnoreCase)).ToArray();
        var packages = root.Descendants(ns + "PackageReference").Where(item => HasPackageId(item, "TypedXaml.Wpf")).ToArray();
        if (root.Name.LocalName != "Project" || string.IsNullOrWhiteSpace(root.Attribute("Sdk")?.Value) ||
            packages is not [var package] || package.Parent?.Name != ns + "ItemGroup" || package.Parent.Parent != root ||
            package.Parent.Attribute("Condition") != null || package.Attribute("Condition") != null ||
            !string.Equals(package.Attribute("Include")?.Value, "TypedXaml.Wpf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Switching requires an SDK-style project with a single unconditional TypedXaml.Wpf package reference.");

        const string message = "Switching requires one unconditional, literal <TypedXamlBackend>SourceGen</TypedXamlBackend> in the project file.";
        if (settings is not [var backend] || backend.Name.Namespace != ns || backend.HasAttributes ||
            backend.Parent?.Name != ns + "PropertyGroup" || backend.Parent.Parent != root || backend.Parent.Attribute("Condition") != null ||
            backend.Nodes().ToArray() is not [XText value] || value is XCData ||
            !value.Value.Equals("SourceGen", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(message);

        // Only change the authored value. Avoid serializing the surrounding XML.
        var location = (IXmlLineInfo)value;
        var start = ProjectLineStarts(input.Text)[location.LineNumber - 1] + location.LinePosition - 1;
        if (!input.Text.AsSpan(start).StartsWith("SourceGen", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(message);
        var changed = input.Text.Remove(start, "SourceGen".Length).Insert(start, "Native");
        return new PreparedMigration(project, input.Bytes, input.Encode(changed));
    }
}
