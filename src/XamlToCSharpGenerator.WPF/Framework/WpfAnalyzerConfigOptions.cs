using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XamlToCSharpGenerator.WPF.Framework;

/// <summary>Adapts WPF project options to the shared compiler's configuration keys.</summary>
internal sealed class WpfAnalyzerConfigOptions(AnalyzerConfigOptions options) : AnalyzerConfigOptions
{
    public override bool TryGetValue(string key, out string value)
    {
        switch (key)
        {
            case "build_property.XamlSourceGenEnabled":
                if (options.TryGetValue("build_property._TypedXamlSourceGenEnabled", out value!))
                    return true;

                // Headless WPF hosts can supply the public settings directly.
                if (options.TryGetValue("build_property.TypedXamlEnabled", out var enabled))
                {
                    value = options.TryGetValue("build_property.TypedXamlBackend", out var backend) &&
                        string.Equals(backend, "SourceGen", StringComparison.OrdinalIgnoreCase) ? enabled : "false";
                    return true;
                }
                break;

            case "build_property.AvaloniaSourceGenGlobalXmlnsPrefixes":
                return options.TryGetValue("build_property._TypedXamlCompilerXmlnsPrefixes", out value!) ||
                    options.TryGetValue("build_property.TypedXamlGlobalXmlnsPrefixes", out value!);
            case "build_property.AvaloniaSourceGenInferClassFromPath":
                return options.TryGetValue("build_property.TypedXamlInferClassFromPath", out value!);

            // WPF's build selects its backend. The shared backend aliases must
            // not bypass the WPF SourceGen activation setting.
            case "build_property.XamlSourceGenBackend":
            case "build_property.AvaloniaXamlCompilerBackend":
            case "build_property.AvaloniaSourceGenCompilerEnabled":
            case "build_property.AvaloniaSourceGenImplicitProjectNamespacesEnabled":
                break;

            default:
                return options.TryGetValue(key, out value!);
        }

        value = string.Empty;
        return false;
    }
}
