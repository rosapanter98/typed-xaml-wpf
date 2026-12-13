using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XamlToCSharpGenerator.Generator.WPF;

// The VSIX and the analyzer must agree on which project snapshots are eligible.
internal static class WpfNativeDesignTimeOptions
{
    internal static bool IsEnabled(AnalyzerConfigOptions options) =>
        IsTrue(options, "TypedXamlEnabled") && IsTrue(options, "DesignTimeBuild") &&
        IsTrue(options, "SkipCompilerExecution") &&
        (!options.TryGetValue("build_property.TypedXamlBackend", out var backend) ||
         string.IsNullOrEmpty(backend) || string.Equals(backend, "Native", StringComparison.OrdinalIgnoreCase));

    internal static bool IsTrue(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_property." + name, out var value) && bool.TryParse(value, out var enabled) && enabled;
}
