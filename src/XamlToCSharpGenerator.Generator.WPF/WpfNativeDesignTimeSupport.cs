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
using XamlToCSharpGenerator.WPF.Parsing;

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
        if (compilation.Language != LanguageNames.CSharp || !WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlEnabled")) return;
        var designTime = WpfNativeDesignTimeOptions.IsEnabled(provider.GlobalOptions);
        // Native validates configuration before and after peer generation and replays
        // warnings on cache hits. Selection alone is insufficient: CoreCompile can
        // run without the markup pass. Only a successful publication contributes
        // its context source, and a publication without selected pages can be empty.
        if (!designTime &&
            compilation.SyntaxTrees.Any(static tree => tree.FilePath.EndsWith(@"\wxsg\native.context.g.cs", StringComparison.OrdinalIgnoreCase) ||
                tree.FilePath.EndsWith("/wxsg/native.context.g.cs", StringComparison.OrdinalIgnoreCase)) &&
            files.Any(file => file.Path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
                WpfNativeDesignTimeItem.Read(provider.GetOptions(file), includeMigration: false)?.Selected == true))
            return;

        var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, provider, files,
            WpfFrameworkProfile.Instance, out var issues, production.CancellationToken);
        foreach (var issue in issues)
        {
            var severity = issue.Severity switch
            {
                XamlSourceGenConfigurationIssueSeverity.Error => DiagnosticSeverity.Error,
                XamlSourceGenConfigurationIssueSeverity.Warning => DiagnosticSeverity.Warning,
                _ => DiagnosticSeverity.Info
            };
            var descriptor = new DiagnosticDescriptor(issue.Code, "Typed XAML configuration", "{0}",
                "TypedXaml.Configuration", severity, isEnabledByDefault: true);
            var source = string.IsNullOrWhiteSpace(issue.SourceName) ? "Configuration" : issue.SourceName;
            var message = $"[{source}] {WpfDiagnosticCatalog.MapConfigurationMessage(issue)}";
            production.ReportDiagnostic(Diagnostic.Create(WpfDiagnosticCatalog.MapDiagnosticDescriptor(descriptor),
                Location.None, message));
        }
        if (!designTime) return;
        if (issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)) return;
        var compiler = new WpfNativeDesignTimeCompiler
        {
            ImplicitProperties = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlImplicitProperties")
        };
        // The companion analyzer reports unreadable inputs once, alongside its XAML diagnostics.
        var selected = GetInputs(files, provider, production.CancellationToken, (_, diagnostic) => production.ReportDiagnostic(diagnostic),
            reportReadFailures: false).ToImmutableArray();
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers(compilation, options));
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
        WpfNativeXamlDiscovery? discovery = null, Compilation? compilation = null)
    {
        // Query the editor's current C# snapshot lazily, only for an inferable root.
        Func<string, bool>? hasCompanion = compilation is null ? null : path => WpfCompactViewClass.HasCompanion(compilation, path);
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
                var item = WpfNativeDesignTimeItem.Read(metadata, includeMigration: discovery is not null);
                var selected = item?.Selected == true;
                var application = item?.Application == true;
                var dictionary = item is { Selected: true, Dictionary: true };
                var automatic = item is not null && discovery is not null && (!selected ||
                    metadata.TryGetValue("build_metadata.AdditionalFiles.TypedXamlAutomaticSelection", out var automaticSelection) &&
                    bool.TryParse(automaticSelection, out var runDiscovery) && runDiscovery);
                var target = item?.TargetPath;
                if (item is null)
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
                    if (discovery!.IsAutomaticCandidate(source, application, out var isResourceDictionary, out var hasClass,
                            path, hasCompanion))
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

    internal static ImmutableArray<WpfNativeReferencedResourceDictionary> ReadReferencedResources(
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
