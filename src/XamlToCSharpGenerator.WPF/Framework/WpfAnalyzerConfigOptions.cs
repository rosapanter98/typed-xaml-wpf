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
                // The shared compiler supplies configuration and diagnostics only.
                value = "false";
                return true;

            case "build_property.AvaloniaSourceGenGlobalXmlnsPrefixes":
                return options.TryGetValue("build_property._TypedXamlCompilerXmlnsPrefixes", out value!) ||
                    options.TryGetValue("build_property.TypedXamlGlobalXmlnsPrefixes", out value!);

            // Ignore options specific to the retired backend.
            case "build_property.AvaloniaSourceGenInferClassFromPath":
            case "build_property.XamlSourceGenBackend":
            case "build_property.AvaloniaXamlCompilerBackend":
            case "build_property.AvaloniaSourceGenCompilerEnabled":
                break;

            case "build_property.AvaloniaSourceGenImplicitProjectNamespacesEnabled":
                return options.TryGetValue("build_property.TypedXamlCompact", out value!);

            default:
                return options.TryGetValue(key, out value!);
        }

        value = string.Empty;
        return false;
    }
}
