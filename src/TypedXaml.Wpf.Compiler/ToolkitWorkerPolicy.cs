using System.Reflection;

namespace TypedXaml.Wpf.Compiler;

// A compatibility policy for process lifetime, not a security boundary. Observe
// actual C# generators: analyzer-only assemblies and code fixes are not executed.
internal sealed class ToolkitWorkerPolicy
{
    private bool foundToolkit;
    private bool unsupported;
    private string? rejected;

    internal bool Eligible => foundToolkit && !unsupported;
    internal string? RejectedGenerator => unsupported ? rejected : null;

    internal void Observe(Type generator, string path)
    {
        if (unsupported) return;
        Check(generator, path);
        if (unsupported) rejected = generator.FullName + " in " + Path.GetFileName(path);
    }

    private void Check(Type generator, string path)
    {
        var assembly = generator.Assembly;
        var identity = assembly.GetName();
        var name = identity.Name;
        if (!string.Equals(Path.GetFileName(path), name + ".dll", StringComparison.OrdinalIgnoreCase))
        {
            unsupported = true;
            return;
        }

        var token = Convert.ToHexString(identity.GetPublicKeyToken() ?? []);
        if (name == "CommunityToolkit.Mvvm.SourceGenerators")
        {
            // The assembly version is shared across 8.4.x. Only the tested
            // Toolkit 8.4.2 distribution qualifies for automatic reuse.
            if (token == "4AFF67A105548EE2" &&
                assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version == "8.4.2.1")
                foundToolkit = true;
            else
                unsupported = true;
            return;
        }

        if (name is "TypedXaml.Wpf.Components" or "TypedXaml.Wpf.Generator")
        {
            var native = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            if (native?.Name == "win-x64") native = native.Parent;
            var package = native?.Parent?.Parent;
            unsupported = package is null || !string.Equals(path,
                Path.Combine(package.FullName, "tools", "netstandard2.0", name + ".dll"), StringComparison.OrdinalIgnoreCase);
            return;
        }

        unsupported = identity.Version?.Major is not (>= 8 and <= 11) || name switch
        {
            "Microsoft.Interop.ComInterfaceGenerator" or "Microsoft.Interop.JavaScript.JSImportGenerator" or
            "Microsoft.Interop.LibraryImportGenerator" or "System.Text.RegularExpressions.Generator" =>
                token != "B03F5F7F11D50A3A",
            "System.Text.Json.SourceGeneration" => token != "CC7B13FFCD2DDD51",
            "Microsoft.Extensions.Logging.Generators" or "Microsoft.Extensions.Options.SourceGeneration" =>
                token != "ADB9793829DDAE60",
            // A WPF library can reference Windows Forms transitively. Only the
            // SDK's application configuration generator has been exercised here.
            "System.Windows.Forms.Analyzers.CSharp" =>
                token != "31BF3856AD364E35" ||
                generator.FullName is not (
                    "System.Windows.Forms.CSharp.Generators.ApplicationConfiguration.ApplicationConfigurationGenerator" or
                    "System.Windows.Forms.Generators.ApplicationConfigurationGenerator"),
            _ => true
        };
    }
}
