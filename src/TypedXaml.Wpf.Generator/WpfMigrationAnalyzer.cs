using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Generator;

/// <summary>Reports WPF binding migration findings during a requested project build.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WpfMigrationAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Coverage = Create(
        "TX0700", "XAML migration scan completed", "Analyzed {0} XAML file(s) in {1} ({2}). Valid={3} Broken={4} Convertible={5} Unverified={6}.");
    private static readonly DiagnosticDescriptor Valid = Create("TX0701", "Valid WPF binding", "{0}");
    private static readonly DiagnosticDescriptor Broken = Create("TX0702", "Broken WPF binding", "{0}");
    private static readonly DiagnosticDescriptor Convertible = Create("TX0703", "WPF binding conversion candidate", "{0}");
    private static readonly DiagnosticDescriptor Unverified = Create("TX0704", "Unverified WPF binding", "{0}");
    private static readonly DiagnosticDescriptor Incomplete = Create(
        "TX0705", "XAML migration scan could not complete", "{0}", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Coverage, Valid, Broken, Convertible, Unverified, Incomplete);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationAction(static analysis => Analyze(analysis));
    }

    private static void Analyze(CompilationAnalysisContext context)
    {
        var provider = context.Options.AnalyzerConfigOptionsProvider;
        if (!WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlAnalyzeMigration")) return;
        var path = "";
        try
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (!provider.GlobalOptions.TryGetValue("build_property.TypedXamlMigrationProject", out var project) ||
                string.IsNullOrWhiteSpace(project) ||
                !provider.GlobalOptions.TryGetValue("build_property.TargetFramework", out var framework) ||
                string.IsNullOrWhiteSpace(framework))
            {
                context.ReportDiagnostic(Diagnostic.Create(Incomplete, Location.None,
                    "The migration scan requires a project path and target framework."));
                return;
            }

            var options = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(context.Compilation, provider,
                context.Options.AdditionalFiles, WpfFrameworkProfile.Instance, out var configurationIssues, context.CancellationToken);
            var configurationError = configurationIssues.FirstOrDefault(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error);
            if (configurationError is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Incomplete, Location.None, configurationError.Message));
                return;
            }
            var compact = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlAnalyzeCompact")
                ? new CompactPreview(context.Compilation, context.CancellationToken) : null;
            var parser = WpfFrameworkProfile.Instance.CreateNativeParser(context.Compilation, options, observer: compact);
            var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<WpfBindingMigrationKind, int>();
            var resources = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlAnalyzeResources")
                ? new WpfNativeResourceLookup.ResourceInventory() : null;

            provider.GlobalOptions.TryGetValue("build_property.TypedXamlRenamePreviewProperty", out var propertyName);
            provider.GlobalOptions.TryGetValue("build_property.TypedXamlRenamePreviewNewName", out var newName);
            var preview = !string.IsNullOrEmpty(propertyName) &&
                provider.GlobalOptions.TryGetValue("build_property.TypedXamlRenamePreviewProjectHash", out var previewProjectHash) &&
                previewProjectHash == HashText(Path.GetFullPath(project!).ToUpperInvariant())
                    ? new List<RenamePreviewEdit>() : null;
            var implicitExtensions = WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlImplicitExtensions");
            var renameProperty = preview is not null
                ? FindDeclaredProperty(context.Compilation, propertyName!, context.CancellationToken) : null;
            if (preview is not null && (string.IsNullOrEmpty(newName) || !SyntaxFacts.IsValidIdentifier(newName) ||
                SyntaxFacts.GetKeywordKind(newName) != SyntaxKind.None || newName.StartsWith("@", StringComparison.Ordinal)))
            {
                ReportIncomplete(context, path, "The rename preview requires a new C# property identifier.");
                return;
            }
            if (renameProperty is not null && WpfBindingRenameService.ValidatePropertyRename(renameProperty, newName!, context.Compilation) is { } error)
            {
                ReportIncomplete(context, path, error);
                return;
            }

            foreach (var file in context.Options.AdditionalFiles.OrderBy(file => file.Path, StringComparer.Ordinal))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (!provider.GetOptions(file).TryGetValue("build_metadata.AdditionalFiles.TypedXamlMigrationItem", out var group) ||
                    group is not ("Page" or "ApplicationDefinition") || !scanned.Add(file.Path)) continue;
                path = file.Path;
                var text = file.GetText(context.CancellationToken);
                if (text is null)
                {
                    ReportIncomplete(context, path, "The compiler did not supply the authored XAML text.");
                    return;
                }

                var authored = text.ToString();
                var input = new XamlFileInput(path, Path.GetFileName(path), group, authored);
                var (document, _) = parser.Parse(input);
                if (document is not { IsValid: true })
                {
                    ReportIncomplete(context, path, "The migration scan could not read the XAML document.");
                    return;
                }

                if (resources is not null)
                    WpfNativeResourceLookup.CollectInventory(document, context.Compilation, resources, context.CancellationToken);

                string? sourceHash = null;
                ImmutableArray<WpfBindingMigrationFinding> findings;
                if (preview is not null && renameProperty is not null)
                {
                    foreach (var edit in WpfBindingRenameService.PreviewPropertyRename(input, context.Compilation,
                                 renameProperty, newName!, options, implicitExtensions, context.CancellationToken, document, out findings,
                                 WpfNativeDesignTimeOptions.IsTrue(provider.GlobalOptions, "TypedXamlImplicitProperties")))
                    {
                        var location = text.Lines.GetLinePosition(edit.Span.Start);
                        preview.Add(new RenamePreviewEdit(path, location.Line + 1, location.Character + 1,
                            edit.OldText, edit.NewText, edit.Span.Start, sourceHash ??= HashText(authored),
                            edit.IsStock, edit.DiagnosticId, edit.Reason));
                    }
                }
                else
                    findings = WpfSemanticBinder.ClassifyMigrationBindings(document, authored,
                        context.Compilation, implicitExtensions, context.CancellationToken);

                foreach (var finding in findings)
                {
                    var descriptor = finding.Kind switch
                    {
                        WpfBindingMigrationKind.Valid => Valid,
                        WpfBindingMigrationKind.Broken => Broken,
                        WpfBindingMigrationKind.Convertible => Convertible,
                        WpfBindingMigrationKind.Unverified => Unverified,
                        _ => throw new InvalidOperationException("Unknown binding migration finding.")
                    };
                    var location = WpfNativeDesignTimeSupport.GetLocation(path, text, finding.Line, finding.Column);
                    var message = finding.Path.Length == 0 ? finding.Message : finding.Path + ": " + finding.Message;
                    var properties = finding.Kind == WpfBindingMigrationKind.Convertible && !finding.Edits.IsDefaultOrEmpty
                        ? ImmutableDictionary<string, string?>.Empty
                            .Add("TypedXamlEdits", JsonSerializer.Serialize(finding.Edits))
                            .Add("TypedXamlSourceHash", sourceHash ??= HashText(authored))
                        : null;
                    if (finding.Kind == WpfBindingMigrationKind.Broken && finding.SourceType is not null && finding.TargetMember is not null)
                        properties = ImmutableDictionary<string, string?>.Empty
                            .Add("TypedXamlBindingSource", finding.SourceType)
                            .Add("TypedXamlBindingTarget", finding.TargetMember)
                            .Add("TypedXamlBindingPath", finding.Path);
                    context.ReportDiagnostic(Diagnostic.Create(descriptor, location, properties, message));
                    counts.TryGetValue(finding.Kind, out var count);
                    counts[finding.Kind] = count + 1;
                }
            }

            var coverageProperties = ImmutableDictionary<string, string?>.Empty
                .Add("TypedXamlFiles", JsonSerializer.Serialize(scanned.OrderBy(file => file, StringComparer.Ordinal).ToArray()))
                .Add("TypedXamlMigrationEditProof", "StableClrPropertyV1");
            if (compact is not null)
                coverageProperties = coverageProperties.Add("TypedXamlCompactPreview", JsonSerializer.Serialize(compact.Findings));
            if (resources is not null)
                coverageProperties = coverageProperties.Add("TypedXamlResourceInventory", JsonSerializer.Serialize(resources));
            if (preview is not null)
                coverageProperties = coverageProperties.Add("TypedXamlRenamePreview",
                    JsonSerializer.Serialize(new { SchemaVersion = 1, Found = renameProperty is not null, Edits = preview }));
            context.ReportDiagnostic(Diagnostic.Create(Coverage, Location.None, coverageProperties, scanned.Count, project, framework,
                Count(WpfBindingMigrationKind.Valid), Count(WpfBindingMigrationKind.Broken),
                Count(WpfBindingMigrationKind.Convertible), Count(WpfBindingMigrationKind.Unverified)));

            string Count(WpfBindingMigrationKind kind) =>
                (counts.TryGetValue(kind, out var count) ? count : 0).ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
        {
            ReportIncomplete(context, path, error.GetType().Name + ": " + error.Message);
        }
    }

    private sealed record RenamePreviewEdit(string File, int Line, int Column, string OldText, string? NewText,
        int Start, string SourceHash, bool IsStock, string? DiagnosticId, string? Reason);

    private static IPropertySymbol? FindDeclaredProperty(Compilation compilation, string qualifiedName, System.Threading.CancellationToken token)
    {
        var separator = qualifiedName.LastIndexOf('.');
        if (separator <= 0 || separator == qualifiedName.Length - 1)
            return null;

        var type = compilation.Assembly.GetTypeByMetadataName(qualifiedName.Substring(0, separator));
        if (type is not { TypeKind: TypeKind.Class })
            return null;

        var members = type.GetMembers(qualifiedName.Substring(separator + 1));
        return members.Length == 1 &&
            members[0] is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } property &&
            property.DeclaringSyntaxReferences.Length == 1 &&
            property.DeclaringSyntaxReferences[0].GetSyntax(token) is PropertyDeclarationSyntax ? property : null;
    }

    private static string HashText(string text)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }

    private static DiagnosticDescriptor Create(string id, string title, string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Info) =>
        new(id, title, message, "Typed XAML Migration", severity, isEnabledByDefault: true,
            helpLinkUri: "https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md#migration-diagnostics",
            customTags: new[] { WellKnownDiagnosticTags.NotConfigurable });

    private static void ReportIncomplete(CompilationAnalysisContext context, string path, string message)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var location = path.Length == 0 ? Location.None : Location.Create(path, default, default);
        context.ReportDiagnostic(Diagnostic.Create(Incomplete, location, message));
    }
}
