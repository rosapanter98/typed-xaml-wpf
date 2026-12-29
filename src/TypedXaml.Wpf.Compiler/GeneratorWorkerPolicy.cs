using System;
using System.IO;
using System.Reflection;

namespace TypedXaml.Wpf.Compiler;

// A compatibility policy for process lifetime, not a security boundary. Observe
// actual C# generators: analyzer-only assemblies and code fixes are not executed.
internal sealed class GeneratorWorkerPolicy(string compilerDirectory)
{
    private const string Toolkit = "CommunityToolkit.Mvvm.SourceGenerators";
    private bool foundToolkit;
    private bool foundSdk;

    internal bool ToolkitEligible => foundToolkit && RejectedGenerator is null;
    internal bool SdkEligible => foundSdk && !foundToolkit && RejectedGenerator is null;
    internal string? RejectedGenerator { get; private set; }

    internal void Observe(Type generator, string path)
    {
        if (RejectedGenerator is not null) return;
        var assembly = generator.Assembly;
        var identity = assembly.GetName();
        Observe(generator.FullName ?? generator.Name, path, identity.Name, identity.Version?.Major,
            Convert.ToHexString(identity.GetPublicKeyToken() ?? []),
            identity.Name == Toolkit ? assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version : null);
    }

    internal void Observe(string generator, string path, string? name, int? major, string token, string? fileVersion)
    {
        if (RejectedGenerator is not null) return;
        if (!string.Equals(Path.GetFileName(path), name + ".dll", StringComparison.OrdinalIgnoreCase) ||
            !KnownGenerator(generator, path, name, major, token, fileVersion))
            RejectedGenerator = generator + " in " + Path.GetFileName(path);
        else if (name == Toolkit) foundToolkit = true;
        else foundSdk = true;
    }

    private bool KnownGenerator(string generator, string path, string? name, int? major, string token, string? fileVersion)
    {
        if (name == Toolkit)
        {
            // The assembly version is shared across 8.4.x. Only the tested
            // Toolkit 8.4.2 distribution qualifies for automatic reuse.
            return token == "4AFF67A105548EE2" && fileVersion == "8.4.2.1";
        }

        if (name is "TypedXaml.Wpf.Components" or "TypedXaml.Wpf.Generator")
        {
            var expected = name == "TypedXaml.Wpf.Components" ? "WpfComponentGenerator" : "WpfXamlSourceGenerator";
            var native = Directory.GetParent(Path.TrimEndingDirectorySeparator(compilerDirectory));
            if (native?.Name == "win-x64") native = native.Parent;
            var package = native?.Parent?.Parent;
            return generator == name + "." + expected && package is not null && string.Equals(path,
                Path.Combine(package.FullName, "tools", "netstandard2.0", name + ".dll"), StringComparison.OrdinalIgnoreCase);
        }

        // A newer generator inside a familiar SDK assembly needs a separate review.
        return major is >= 8 and <= 11 && (name, generator) switch
        {
            ("Microsoft.Interop.ComInterfaceGenerator", "Microsoft.Interop.ComClassGenerator" or
                "Microsoft.Interop.ComInterfaceGenerator" or "Microsoft.Interop.VtableIndexStubGenerator") or
            ("Microsoft.Interop.JavaScript.JSImportGenerator", "Microsoft.Interop.JavaScript.JSExportGenerator" or
                "Microsoft.Interop.JavaScript.JSImportGenerator") or
            ("Microsoft.Interop.LibraryImportGenerator", "Microsoft.Interop.LibraryImportGenerator") or
            ("System.Text.RegularExpressions.Generator", "System.Text.RegularExpressions.Generator.RegexGenerator") =>
                token == "B03F5F7F11D50A3A",
            ("System.Text.Json.SourceGeneration", "System.Text.Json.SourceGeneration.JsonSourceGenerator") =>
                token == "CC7B13FFCD2DDD51",
            ("Microsoft.Extensions.Logging.Generators", "Microsoft.Extensions.Logging.Generators.LoggerMessageGenerator") or
            ("Microsoft.Extensions.Options.SourceGeneration", "Microsoft.Extensions.Options.Generators.OptionsValidatorGenerator") =>
                token == "ADB9793829DDAE60",
            ("System.Windows.Forms.Analyzers.CSharp",
                "System.Windows.Forms.CSharp.Generators.ApplicationConfiguration.ApplicationConfigurationGenerator" or
                "System.Windows.Forms.Generators.ApplicationConfigurationGenerator") => token == "31BF3856AD364E35",
            _ => false
        };
    }
}
