using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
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
        WpfDiagnosticCatalog.GetMappedSharedDescriptors().AddRange(WpfDiagnosticCatalog.GetKnownDescriptors());

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static compilation => RegisterXamlAnalysis(compilation));
    }

    private static void RegisterXamlAnalysis(CompilationStartAnalysisContext context)
    {
        if (!WpfNativeDesignTimeOptions.IsEnabled(context.Options.AnalyzerConfigOptionsProvider.GlobalOptions)) return;

        var snapshotGate = new object();
        var initialized = false;
        AnalysisSnapshot? snapshot = null;
        Diagnostic? setupFailure = null;

        context.RegisterAdditionalFileAction(analysis =>
        {
            var file = analysis.AdditionalFile;
            if (!file.Path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) return;
            var prepared = GetSnapshot(analysis);
            if (prepared is null || !prepared.Files.TryGetValue(file, out var fileSnapshot)) return;

            if (fileSnapshot.Failure is { } failure)
                analysis.ReportDiagnostic(failure);
            else if (fileSnapshot.Input is { } input)
                WpfCompilerCallback.Run("analyzing Native design-time XAML", analysis.CancellationToken,
                    analysis.ReportDiagnostic, () => AnalyzeInput(analysis, prepared, input), file.Path);
        });
        context.RegisterCompilationEndAction(analysis =>
        {
            if (setupFailure is { } failure)
                analysis.ReportDiagnostic(failure);
        });

        AnalysisSnapshot? GetSnapshot(AdditionalFileAnalysisContext analysis)
        {
            var cancellationToken = analysis.CancellationToken;
            lock (snapshotGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (initialized) return snapshot;

                AnalysisSnapshot? prepared = null;
                Diagnostic? failure = null;
                WpfCompilerCallback.Run("setting up Native design-time analysis", cancellationToken,
                    diagnostic => failure = diagnostic,
                    () => prepared = PrepareSnapshot(analysis.Compilation, analysis.Options, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
                snapshot = prepared;
                setupFailure = failure;
                initialized = true;
                return snapshot;
            }
        }
    }

    private static AnalysisSnapshot? PrepareSnapshot(Compilation compilation, AnalyzerOptions analyzerOptions,
        CancellationToken cancellationToken)
    {
        var provider = analyzerOptions.AnalyzerConfigOptionsProvider;
        var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, provider,
            analyzerOptions.AdditionalFiles, WpfFrameworkProfile.Instance, out var issues, cancellationToken);
        if (issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)) return null;

        var validatePaths = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlValidateBindings");
        var implicitProperties = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlImplicitProperties");
        var implicitExtensions = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlImplicitExtensions");
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        // Design-time discovery follows the project property used by MSBuild.
        // The actual parser above still receives the merged compiler settings.
        new WpfAnalyzerConfigOptions(provider.GlobalOptions)
            .TryGetValue("build_property.AvaloniaSourceGenGlobalXmlnsPrefixes", out var projectAliases);
        var files = new ConditionalWeakTable<AdditionalText, FileSnapshot>();
        var documents = new Dictionary<string, XamlDocumentModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in WpfNativeDesignTimeSupport.GetInputs(analyzerOptions.AdditionalFiles, provider,
                     cancellationToken, (file, diagnostic) => files.GetValue(file, _ => new FileSnapshot(null, diagnostic)),
                     includeResourceContext: true, discovery: new WpfNativeXamlDiscovery(projectAliases, implicitProperties, implicitExtensions)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!input.ContextOnly)
                files.GetValue(input.File, _ => new FileSnapshot(input, null));
            try
            {
                if (parser.Parse(input.Input).Document is { } document)
                    documents.Add(input.Input.FilePath, document);
            }
            catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
            {
                // Selected inputs report their own parse errors when prepared below.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        var referenced = ReadReferencedResources(compilation, parser, provider.GlobalOptions, cancellationToken);
        provider.GlobalOptions.TryGetValue("build_property._TypedXamlDesignTimeResourceConstants", out var constantFingerprints);
        var bindings = new WpfNativeBindingCompiler(useBatchedValidation: true, documents.Values.ToImmutableArray(), referenced,
            preferStockBindings: false, sharedSupportOwner: null, constantFingerprints, implicitProperties,
            implicitExtensions: implicitExtensions);
        return new AnalysisSnapshot(files, documents, bindings, options, validatePaths, implicitProperties);
    }

    private static void AnalyzeInput(AdditionalFileAnalysisContext context, AnalysisSnapshot prepared,
        WpfNativeDesignTimeSupport.DesignTimeInput snapshot)
    {
        var (input, text) = (snapshot.Input, snapshot.Text);
        if (snapshot.NamespaceOnly)
        {
            var dictionary = prepared.Bindings.PrepareForEditor(input, context.Compilation, prepared.Options,
                namespaceOnly: true, cancellationToken: context.CancellationToken);
            foreach (var diagnostic in dictionary.Diagnostics)
                ReportBindingDiagnostic(dictionary, diagnostic);
            if (dictionary.Success && prepared.ValidatePaths &&
                prepared.Documents.TryGetValue(input.FilePath, out var parsedDictionary) && parsedDictionary.IsValid)
            {
                ReportOrdinaryBindingDiagnostics(parsedDictionary, dictionary, resourceDictionary: true);
            }
            return;
        }

        var declaration = prepared.Declarations.Prepare(input, context.Compilation, prepared.Options, context.CancellationToken);
        foreach (var diagnostic in declaration.Diagnostics)
            context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.FilePath, text));
        if (!declaration.Success) return;
        var result = prepared.Bindings.PrepareForEditor(input, context.Compilation, prepared.Options,
            namespaceOnly: false, cancellationToken: context.CancellationToken);
        foreach (var diagnostic in result.Diagnostics.Except(declaration.Diagnostics))
            ReportBindingDiagnostic(result, diagnostic);
        if (!prepared.ValidatePaths || !result.Success) return;
        if (!prepared.Documents.TryGetValue(input.FilePath, out var document) || !document.IsValid || !document.IsClassBacked) return;
        ReportOrdinaryBindingDiagnostics(document, result, resourceDictionary: false);

        void ReportOrdinaryBindingDiagnostics(XamlDocumentModel parsed, WpfNativeBindingCompilation preparation, bool resourceDictionary)
        {
            foreach (var (diagnostic, span) in WpfSemanticBinder.ValidateNativeBindingPaths(
                         parsed, context.Compilation, input.Text, resourceDictionary, preparation, context.CancellationToken))
                context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.FilePath, text, span));
        }

        void ReportBindingDiagnostic(WpfNativeBindingCompilation compilation, DiagnosticInfo diagnostic)
        {
            TextSpan? span = compilation.DiagnosticSpans.TryGetValue(diagnostic, out var authored) ? authored : null;
            context.ReportDiagnostic(WpfNativeDesignTimeSupport.CreateDiagnostic(diagnostic, input.FilePath, text, span));
        }
    }

    private sealed class FileSnapshot(WpfNativeDesignTimeSupport.DesignTimeInput? input, Diagnostic? failure)
    {
        public WpfNativeDesignTimeSupport.DesignTimeInput? Input { get; } = input;
        public Diagnostic? Failure { get; } = failure;
    }

    private sealed class AnalysisSnapshot(ConditionalWeakTable<AdditionalText, FileSnapshot> files,
        IReadOnlyDictionary<string, XamlDocumentModel> documents, WpfNativeBindingCompiler bindings,
        GeneratorOptions options, bool validatePaths, bool implicitProperties)
    {
        public WpfNativeDesignTimeCompiler Declarations { get; } = new() { ImplicitProperties = implicitProperties };
        public ConditionalWeakTable<AdditionalText, FileSnapshot> Files { get; } = files;
        public IReadOnlyDictionary<string, XamlDocumentModel> Documents { get; } = documents;
        public WpfNativeBindingCompiler Bindings { get; } = bindings;
        public GeneratorOptions Options { get; } = options;
        public bool ValidatePaths { get; } = validatePaths;
    }

    private static ImmutableArray<WpfNativeReferencedResourceDictionary> ReadReferencedResources(
        Compilation compilation, SimpleXamlDocumentParser parser, AnalyzerConfigOptions options,
        CancellationToken cancellationToken)
    {
        if (!options.TryGetValue("build_property._TypedXamlDesignTimeResourceCatalog", out var snapshot) ||
            string.IsNullOrWhiteSpace(snapshot))
            return ImmutableArray<WpfNativeReferencedResourceDictionary>.Empty;

        var identities = compilation.SourceModule.ReferencedAssemblySymbols
            .GroupBy(assembly => assembly.Identity.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Single().Identity.GetDisplayName(), group => group.Key, StringComparer.OrdinalIgnoreCase);
        var dictionaries = ImmutableArray.CreateBuilder<WpfNativeReferencedResourceDictionary>();
        foreach (var entry in snapshot.Split(','))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = entry.Split(':');
            if (fields.Length != 4) continue;
            try
            {
                string Decode(string field) => Encoding.UTF8.GetString(Convert.FromBase64String(field));
                if (!identities.TryGetValue(Decode(fields[2]), out var assemblyName)) continue;
                var input = new XamlFileInput(Decode(fields[0]), Decode(fields[1]), "Page", Decode(fields[3]));
                if (parser.Parse(input).Document is { IsValid: true } dictionary)
                    dictionaries.Add(new WpfNativeReferencedResourceDictionary(assemblyName, dictionary));
            }
            catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Unavailable reference metadata falls back to WPF resource resolution.
            }
        }
        return dictionaries.ToImmutable();
    }
}
