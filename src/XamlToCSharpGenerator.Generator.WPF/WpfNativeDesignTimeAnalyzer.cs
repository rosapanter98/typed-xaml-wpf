using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Diagnostics;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Diagnostics;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>Checks original native XAML against the compilation after peer source generators run.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WpfNativeDesignTimeAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        DiagnosticCatalog.GetKnownDescriptors().AddRange(WpfDiagnosticCatalog.GetKnownDescriptors());

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationAction(Analyze);
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        var provider = context.Options.AnalyzerConfigOptionsProvider;
        if (!WpfNativeDesignTimeSupport.IsEnabled(provider.GlobalOptions)) return;
        var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(context.Compilation, provider,
            context.Options.AdditionalFiles, out var issues, context.CancellationToken);
        if (issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)) return;
        var declarations = new WpfNativeDesignTimeCompiler();
        var bindings = new WpfNativeBindingCompiler();
        var validatePaths = WpfNativeDesignTimeSupport.IsTrue(provider.GlobalOptions, "WpfXsgValidateBindings");
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(context.Compilation, options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        foreach (var input in WpfNativeDesignTimeSupport.GetInputs(context.Options.AdditionalFiles, provider, context.CancellationToken))
        {
            if (input.NamespaceOnly)
            {
                var dictionary = bindings.PrepareResourceDictionary(input.Input, context.Compilation, options, context.CancellationToken);
                foreach (var diagnostic in dictionary.Diagnostics)
                    context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.File.Path, input.Text));
                if (dictionary.Success && validatePaths)
                {
                    var dictionaryParsed = parser.Parse(input.Input);
                    if (dictionaryParsed.Document is { IsValid: true } dictionaryDocument)
                        foreach (var diagnostic in WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(
                                     dictionaryDocument, context.Compilation, context.CancellationToken))
                            context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.File.Path, input.Text));
                }
                continue;
            }
            var declaration = declarations.Prepare(input.Input, context.Compilation, options, context.CancellationToken);
            foreach (var diagnostic in declaration.Diagnostics)
                context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.File.Path, input.Text));
            if (!declaration.Success) continue;
            var result = bindings.Prepare(input.Input, context.Compilation, options, context.CancellationToken);
            foreach (var diagnostic in result.Diagnostics.Except(declaration.Diagnostics))
                context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.File.Path, input.Text));
            if (!validatePaths || !result.Success) continue;
            var parsed = parser.Parse(input.Input);
            if (parsed.Document is not { IsValid: true, IsClassBacked: true } document) continue;
            foreach (var diagnostic in WpfSemanticBinder.ValidateNativeBindingPaths(document, context.Compilation, context.CancellationToken))
                context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.File.Path, input.Text));
        }
    }
}
