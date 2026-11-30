using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Diagnostics;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Diagnostics;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>Native IntelliSense declarations; deliberately excluded from executable compilations.</summary>
internal static class WpfNativeDesignTimeSupport
{
    internal static void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var inputs = context.CompilationProvider.Combine(context.AnalyzerConfigOptionsProvider)
            .Combine(context.AdditionalTextsProvider.Collect());
        context.RegisterSourceOutput(inputs, static (production, payload) =>
        {
            var compilation = payload.Left.Left;
            var provider = payload.Left.Right;
            var files = payload.Right;
            if (!IsEnabled(provider.GlobalOptions) || compilation.Language != LanguageNames.CSharp) return;
            var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, provider, files,
                out var issues, production.CancellationToken);
            // The shared host reports configuration issues even when graph generation is disabled.
            if (issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)) return;
            var compiler = new WpfNativeDesignTimeCompiler();
            var selected = GetInputs(files, provider, production.CancellationToken).ToImmutableArray();
            var profile = WpfFrameworkProfile.Instance;
            var settings = profile.BuildParserSettings(compilation, options);
            var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
                settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
            var documents = selected.Select(input => parser.Parse(input.Input).Document)
                .OfType<XamlDocumentModel>().ToImmutableArray();
            foreach (var input in selected)
            {
                // Namespace-only dictionaries have no C# owner or design-time declarations.
                // Their original buffers are checked by the post-generation analyzer.
                if (input.NamespaceOnly) continue;
                var result = compiler.Prepare(input.Input, compilation, options, production.CancellationToken, documents);
                // The analyzer owns XAML diagnostics after peer generators have supplied real symbols.
                if (result.Success)
                    production.AddSource(result.HintName, SourceText.From(result.GeneratedSource, Encoding.UTF8));
            }
        });
    }

    internal static bool IsEnabled(AnalyzerConfigOptions options) =>
        IsTrue(options, "WpfXsgEnabled") && IsTrue(options, "DesignTimeBuild") &&
        IsTrue(options, "SkipCompilerExecution") &&
        options.TryGetValue("build_property.WpfXsgBackend", out var backend) &&
        string.Equals(backend, "Native", StringComparison.OrdinalIgnoreCase);

    internal static bool IsTrue(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_property." + name, out var value) && bool.TryParse(value, out var enabled) && enabled;

    internal static IEnumerable<(AdditionalText File, SourceText Text, XamlFileInput Input, bool NamespaceOnly)> GetInputs(
        ImmutableArray<AdditionalText> files, AnalyzerConfigOptionsProvider provider, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = provider.GetOptions(file);
            if (!file.Path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                !metadata.TryGetValue("build_metadata.AdditionalFiles.SourceItemGroup", out var group) ||
                (!string.Equals(group, "WxsgNativePage", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(group, "WxsgNativeApplicationDefinition", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(group, "WxsgNativeResourceDictionary", StringComparison.OrdinalIgnoreCase)) ||
                !seen.Add(file.Path.Replace('\\', '/'))) continue;
            var text = file.GetText(cancellationToken);
            if (text is null) continue;
            metadata.TryGetValue("build_metadata.AdditionalFiles.TargetPath", out var target);
            yield return (file, text, new XamlFileInput(file.Path,
                string.IsNullOrWhiteSpace(target) ? Path.GetFileName(file.Path) : target!,
                string.Equals(group, "WxsgNativeApplicationDefinition", StringComparison.OrdinalIgnoreCase) ? "ApplicationDefinition" : "Page",
                text.ToString()), string.Equals(group, "WxsgNativeResourceDictionary", StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static Diagnostic CreateDiagnostic(DiagnosticInfo diagnostic, string path, SourceText text)
    {
        var descriptor = WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id) ??
            DiagnosticCatalog.GetDescriptor(diagnostic.Id) ?? DiagnosticCatalog.InternalError;
        var line = Math.Max(0, Math.Min(text.Lines.Count - 1, diagnostic.Line - 1));
        var sourceLine = text.Lines[line];
        var column = Math.Max(0, Math.Min(sourceLine.Span.Length, diagnostic.Column - 1));
        var start = sourceLine.Start + column;
        var span = new TextSpan(start, start < sourceLine.End ? 1 : 0);
        var location = Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
        var severity = diagnostic.IsError ? DiagnosticSeverity.Error : descriptor.DefaultSeverity;
        return Diagnostic.Create(descriptor, location, severity, null, null, diagnostic.Message);
    }
}
