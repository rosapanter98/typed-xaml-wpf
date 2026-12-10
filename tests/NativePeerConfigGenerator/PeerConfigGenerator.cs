using System;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace NativePeerConfigGenerator;

[Generator]
public sealed class PeerConfigGenerator : ISourceGenerator
{
    public void Initialize(GeneratorInitializationContext context) { }

    public void Execute(GeneratorExecutionContext context)
    {
        var options = context.AnalyzerConfigOptions;
        if (!options.GlobalOptions.Keys.Contains("build_property.RootNamespace", StringComparer.OrdinalIgnoreCase))
            return;

        var keys = context.Compilation.GetTypeByMetadataName("NativeReactiveUiPeerSmoke.ThemeKeys");
        if (keys?.GetMembers("Accent").OfType<IFieldSymbol>().Any(field => field.ConstantValue is "Accent") == true)
        {
            context.AddSource("PeerThemeKey.g.cs", """
                namespace NativeReactiveUiPeerSmoke
                {
                    public sealed partial class PeerModel { public string AccentKey => ThemeKeys.Accent; }
                }
                """);
        }

        foreach (var file in context.AdditionalFiles)
        {
            var metadata = options.GetOptions(file);
            const string marker = "build_metadata.AdditionalFiles.PeerSource";
            if (metadata.Keys.Contains(marker, StringComparer.OrdinalIgnoreCase) &&
                metadata.TryGetValue(marker, out var enabled) && enabled == "true" &&
                file.GetText(context.CancellationToken) is { } source)
                context.AddSource("PeerLabel.g.cs", source.ToString());
        }
    }
}
