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
            WpfCompilerCallback.Run("setting up Native design-time generation", production.CancellationToken,
                production.ReportDiagnostic, () => Generate(production, payload.Left.Left, payload.Left.Right, payload.Right)));
    }

    private static void Generate(SourceProductionContext production, Compilation compilation,
        AnalyzerConfigOptionsProvider provider, ImmutableArray<AdditionalText> files)
    {
        if (!IsEnabled(provider.GlobalOptions) || compilation.Language != LanguageNames.CSharp) return;
        var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, provider, files,
            WpfFrameworkProfile.Instance, out var issues, production.CancellationToken);
        // The shared host reports configuration issues even when graph generation is disabled.
        if (issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)) return;
        var compiler = new WpfNativeDesignTimeCompiler();
        // The companion analyzer reports unreadable inputs once, alongside its XAML diagnostics.
        var selected = GetInputs(files, provider, production.CancellationToken, (_, diagnostic) => production.ReportDiagnostic(diagnostic),
            reportReadFailures: false).ToImmutableArray();
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        var documents = ImmutableArray.CreateBuilder<XamlDocumentModel>();
        var failedDocuments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in selected)
        {
            production.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (parser.Parse(input.Input).Document is not { } document) continue;
                documents.Add(document);
                // The companion analyzer reports invalid declarations against their authored XAML.
                var source = WpfNativeResourceKeyClass.GetDeclarations(document, production.CancellationToken);
                if (source.Length != 0)
                    production.AddSource(WpfNativeResourceKeyClass.HintName(document), SourceText.From(source, Encoding.UTF8));
            }
            catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
            {
                failedDocuments.Add(input.Input.FilePath);
                production.ReportDiagnostic(WpfCompilerCallback.CreateFailure("parsing Native design-time XAML",
                    error, production.CancellationToken, input.Input.FilePath));
            }
        }
        var knownDocuments = documents.ToImmutable();
        foreach (var input in selected)
        {
            // Classless dictionaries have no view members to generate.
            if (input.NamespaceOnly || failedDocuments.Contains(input.Input.FilePath)) continue;
            WpfCompilerCallback.Run("generating Native design-time declarations", production.CancellationToken,
                production.ReportDiagnostic, () =>
                {
                    var result = compiler.Prepare(input.Input, compilation, options, production.CancellationToken, knownDocuments);
                    // The analyzer owns XAML diagnostics after peer generators have supplied real symbols.
                    if (result.Success)
                        production.AddSource(result.HintName, SourceText.From(result.GeneratedSource, Encoding.UTF8));
                }, input.Input.FilePath);
        }
    }

    internal static bool IsEnabled(AnalyzerConfigOptions options) =>
        IsTrue(options, "TypedXamlEnabled") && IsTrue(options, "DesignTimeBuild") &&
        IsTrue(options, "SkipCompilerExecution") &&
        options.TryGetValue("build_property.TypedXamlBackend", out var backend) &&
        string.Equals(backend, "Native", StringComparison.OrdinalIgnoreCase);

    internal static bool IsTrue(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_property." + name, out var value) && bool.TryParse(value, out var enabled) && enabled;

    internal readonly struct DesignTimeInput(AdditionalText file, SourceText text,
        XamlFileInput input, bool namespaceOnly, bool contextOnly)
    {
        internal AdditionalText File { get; } = file;
        internal SourceText Text { get; } = text;
        internal XamlFileInput Input { get; } = input;
        internal bool NamespaceOnly { get; } = namespaceOnly;
        internal bool ContextOnly { get; } = contextOnly;
    }

    internal static IEnumerable<DesignTimeInput> GetInputs(
        ImmutableArray<AdditionalText> files, AnalyzerConfigOptionsProvider provider, CancellationToken cancellationToken,
        Action<AdditionalText, Diagnostic> reportFailure, bool reportReadFailures = true, bool includeResourceContext = false,
        WpfNativeXamlDiscovery? discovery = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = file.Path;
            if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) continue;
            DesignTimeInput input;
            var contextOnly = false;
            try
            {
                var metadata = provider.GetOptions(file);
                metadata.TryGetValue("build_metadata.AdditionalFiles.SourceItemGroup", out var group);
                var application = string.Equals(group, "WxsgNativeApplicationDefinition", StringComparison.OrdinalIgnoreCase);
                var dictionary = string.Equals(group, "WxsgNativeResourceDictionary", StringComparison.OrdinalIgnoreCase);
                var selected = application || dictionary || string.Equals(group, "WxsgNativePage", StringComparison.OrdinalIgnoreCase);
                var useMigrationSidecar = false;
                if (discovery is not null && !selected &&
                    metadata.TryGetValue("build_metadata._TypedXamlMigrationContext.SourceItemGroup", out var migrationGroup) && !string.IsNullOrWhiteSpace(migrationGroup))
                {
                    group = migrationGroup;
                    useMigrationSidecar = true;
                }
                var migrationApplication = discovery is not null &&
                    string.Equals(group, "TypedXamlMigrationApplicationDefinition", StringComparison.OrdinalIgnoreCase);
                var migration = migrationApplication || discovery is not null &&
                    (string.Equals(group, "TypedXamlMigrationPage", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(group, "TypedXamlMigrationResourceDictionary", StringComparison.OrdinalIgnoreCase));
                var automatic = migration || discovery is not null && selected &&
                    metadata.TryGetValue("build_metadata.AdditionalFiles.TypedXamlAutomaticSelection", out var automaticSelection) &&
                    bool.TryParse(automaticSelection, out var runDiscovery) && runDiscovery;
                application |= migrationApplication;
                string? target;
                if (selected || migration)
                {
                    var key = useMigrationSidecar
                        ? "build_metadata._TypedXamlMigrationContext.TargetPath"
                        : "build_metadata.AdditionalFiles.TargetPath";
                    metadata.TryGetValue(key, out target);
                }
                else
                {
                    if (!includeResourceContext ||
                        !metadata.TryGetValue("build_metadata._TypedXamlResourceContext.TargetPath", out target) ||
                        string.IsNullOrWhiteSpace(target)) continue;
                    contextOnly = true;
                }

                if (!seen.Add(path.Replace('\\', '/'))) continue;
                var text = ReadXamlText(file, cancellationToken,
                    reportReadFailures && !contextOnly && selected ? diagnostic => reportFailure(file, diagnostic) : null);
                if (text is null) continue;

                var source = text.ToString();
                // Selection for executable builds and editor declarations still follows the saved file.
                // Recheck only diagnostics against the live buffer so the first or last marker takes effect immediately.
                if (automatic)
                {
                    if (discovery!.IsAutomaticCandidate(source, application, out var isResourceDictionary, out var hasClass))
                    {
                        dictionary = isResourceDictionary && !hasClass;
                    }
                    else
                    {
                        if (!application && !isResourceDictionary) continue;
                        contextOnly = true;
                    }
                }
                input = new DesignTimeInput(file, text, new XamlFileInput(path,
                    string.IsNullOrWhiteSpace(target) ? Path.GetFileName(path) : target!,
                    application ? "ApplicationDefinition" : "Page", source), dictionary, contextOnly);
            }
            catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!contextOnly)
                    reportFailure(file, WpfCompilerCallback.CreateFailure("reading Native design-time XAML", error, cancellationToken, path));
                continue;
            }
            yield return input;
        }
    }

    internal static SourceText? ReadXamlText(AdditionalText file, CancellationToken cancellationToken,
        Action<Diagnostic>? reportReadFailure)
    {
        SourceText? text;
        try
        {
            text = file.GetText(cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Report(error.Message);
            return null;
        }

        if (text is null) Report("The compiler host supplied no text for the file.");
        return text;

        void Report(string reason)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reportReadFailure?.Invoke(Diagnostic.Create(WpfDiagnosticCatalog.XamlInputReadFailed,
                Location.Create(file.Path, default, default), "Cannot read XAML input. " + reason));
        }
    }

    internal static Diagnostic CreateDiagnostic(DiagnosticInfo diagnostic, string path, SourceText text,
        TextSpan? authoredSpan = null)
    {
        var descriptor = WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id) ??
            WpfDiagnosticCatalog.MapDiagnosticDescriptor(
                DiagnosticCatalog.GetDescriptor(diagnostic.Id) ?? DiagnosticCatalog.InternalError);
        var location = authoredSpan is { Length: > 0 } span && span.End <= text.Length
            ? Location.Create(path, span, text.Lines.GetLinePositionSpan(span))
            : GetLocation(path, text, diagnostic.Line, diagnostic.Column);
        var severity = diagnostic.IsError ? DiagnosticSeverity.Error : descriptor.DefaultSeverity;
        return Diagnostic.Create(descriptor, location, severity, null, null, diagnostic.Message);
    }

    internal static Location GetLocation(string path, SourceText text, int line, int column)
    {
        var sourceLine = text.Lines[Math.Max(0, Math.Min(text.Lines.Count - 1, line - 1))];
        var offset = Math.Max(0, Math.Min(sourceLine.Span.Length, column - 1));
        var start = sourceLine.Start + offset;
        var span = new TextSpan(start, start < sourceLine.End ? 1 : 0);
        return Location.Create(path, span, text.Lines.GetLinePositionSpan(span));
    }
}
