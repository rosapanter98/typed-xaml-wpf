using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Diagnostics;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>Validate typed native bindings after source generators have supplied model properties and commands.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WpfBindingPathAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor InvalidPath = WpfDiagnosticCatalog.InvalidTypedBindingPath;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(InvalidPath);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationAction(Analyze);
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        var provider = context.Options.AnalyzerConfigOptionsProvider;
        if (!provider.GlobalOptions.TryGetValue("build_property.WpfXsgValidateBindings", out var enabled) ||
            !bool.TryParse(enabled, out var validate) || !validate) return;
        var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(context.Compilation, provider,
            context.Options.AdditionalFiles, context.CancellationToken);
        if (!options.IsEnabled) return;
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(context.Compilation, options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateDocumentEnrichers());
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in context.Options.AdditionalFiles.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (!profile.BuildContract.IsXamlPath(file.Path)) continue;
            var metadata = provider.GetOptions(file);
            metadata.TryGetValue(profile.BuildContract.SourceItemGroupMetadataName, out var group);
            if (!profile.BuildContract.IsXamlSourceItemGroup(group) || !seen.Add(file.Path.Replace('\\', '/'))) continue;
            var text = file.GetText(context.CancellationToken);
            if (text is null) continue;
            metadata.TryGetValue(profile.BuildContract.TargetPathMetadataName, out var target);
            var (document, _) = parser.Parse(new XamlFileInput(file.Path, string.IsNullOrWhiteSpace(target) ? Path.GetFileName(file.Path) : target!,
                profile.BuildContract.NormalizeSourceItemGroup(group), text.ToString()));
            if (document is not { IsValid: true, IsClassBacked: true } || document.Precompile == false) continue;
            foreach (var diagnostic in WpfSemanticBinder.ValidateBindingPaths(document, context.Compilation, context.CancellationToken))
                context.ReportDiagnostic(Diagnostic.Create(InvalidPath, GetLocation(file.Path, text, diagnostic), diagnostic.Message));
        }
    }

    private static Location GetLocation(string path, SourceText text, DiagnosticInfo diagnostic)
    {
        var line = Math.Max(0, Math.Min(text.Lines.Count - 1, diagnostic.Line - 1));
        var sourceLine = text.Lines[line];
        var column = Math.Max(0, Math.Min(sourceLine.Span.Length, diagnostic.Column - 1));
        var start = sourceLine.Start + column;
        var span = new TextSpan(start, start < sourceLine.End ? 1 : 0);
        return Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
    }
}
