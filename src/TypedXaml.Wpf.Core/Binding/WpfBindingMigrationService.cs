using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Diagnostics;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Finds editor fixes using the same authored XAML and binding rules as migration analysis.</summary>
public static class WpfBindingMigrationService
{
    /// <summary>Creates the parser used to analyze authored Native WPF XAML for migration.</summary>
    public static SimpleXamlDocumentParser CreateParser(Compilation compilation, GeneratorOptions options) =>
        WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options);

    /// <summary>Adds the canonical tx namespace for an unbound typed attribute at the caret.</summary>
    public static WpfBindingMigrationQuickFix? FindNamespaceImport(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options) =>
        CanFindFix(input, compilation, selection) && input.Text.IndexOf("tx:", StringComparison.Ordinal) >= 0
            ? WpfBindingMigrationEdits.TypedImport(input.Text, selection,
                WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes)
            : null;

    /// <summary>Finds one eligible binding whose authored attribute contains the caret or selection.</summary>
    /// <remarks>Pass the current editor text and the compilation that owns this XAML file.</remarks>
    public static WpfBindingMigrationQuickFix? FindQuickFix(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions? options = null, CancellationToken cancellationToken = default)
        => FindQuickFix(input, compilation, selection, options, false, cancellationToken);

    /// <summary>Find a conversion using the current project's markup extension setting.</summary>
    public static WpfBindingMigrationQuickFix? FindQuickFix(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions? options, bool implicitExtensions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection))
            return null;

        options ??= DefaultOptions(compilation);
        var (document, diagnostics) = CreateParser(compilation, options).Parse(input);
        if (document is not { IsValid: true, IsClassBacked: true } || diagnostics.Any(diagnostic => diagnostic.IsError))
            return null;

        WpfBindingMigrationQuickFix? fix = null;
        foreach (var finding in WpfSemanticBinder.ClassifyMigrationBindings(document, input.Text, compilation, implicitExtensions, cancellationToken))
        {
            if (finding.AttributeSpan is not { } attribute || !ContainsSelection(attribute, selection))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(attribute, finding.Edits, input.Text);
        }

        return fix;
    }

    /// <summary>Finds a compiler-proven repair or unique member completion for a typed binding path.</summary>
    /// <remarks>Pass the current editor text and the compilation that owns this XAML file.</remarks>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options = null, CancellationToken cancellationToken = default) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly: false, cancellationToken);

    /// <summary>Finds and revalidates a typed path repair using the selected Native document kind.</summary>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, CancellationToken cancellationToken) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly, implicitExtensions: false, cancellationToken);

    /// <summary>Checks and revalidates a path repair using the project's markup extension setting.</summary>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, bool implicitExtensions, CancellationToken cancellationToken) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly, implicitExtensions, implicitProperties: false, cancellationToken);

    internal static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, bool implicitExtensions, bool implicitProperties,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection)) return null;
        options ??= DefaultOptions(compilation);
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } authored ||
            !authored.HasSelectedBind(selection, implicitExtensions: implicitExtensions))
            return null;
        WpfBindingMigrationQuickFix? fix = null;
        foreach (var candidate in WpfNativeBindingCompiler.FindPathCorrections(input, compilation, options,
                     namespaceOnly, cancellationToken, implicitExtensions, implicitProperties))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.PlanTypo(candidate.Line, candidate.Column, candidate.OriginalValue,
                    candidate.SegmentIndex, candidate.OldMember, candidate.NewMember) is not { } plan ||
                !ContainsSelection(plan.AttributeSpan, selection))
                continue;
            var memberEdit = plan.Edits.Single();
            if (candidate.IsPrefixCompletion &&
                (selection.Start < memberEdit.Start || selection.End > memberEdit.Start + memberEdit.OldText.Length))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(plan.AttributeSpan, plan.Edits, input.Text, candidate.NewMember,
                candidate.IsPrefixCompletion);
        }

        if (fix is null || !fix.TryApply(input.Text, out var updated))
            return null;

        var edit = fix.Edits.Single();
        var updatedAttribute = new TextSpan(fix.AttributeSpan.Start,
            fix.AttributeSpan.Length + edit.NewText.Length - edit.OldText.Length);
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: implicitProperties,
            implicitExtensions: implicitExtensions);
        var updatedInput = input with { Text = updated };
        var repaired = namespaceOnly
            ? compiler.PrepareResourceDictionary(updatedInput, compilation, options, cancellationToken)
            : compiler.Prepare(updatedInput, compilation, options, cancellationToken);
        if (repaired.Success) return fix;

        var lines = SourceText.From(updated).Lines;
        foreach (var diagnostic in repaired.Diagnostics)
        {
            if ((!diagnostic.IsError && WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity != DiagnosticSeverity.Error) ||
                !string.Equals(diagnostic.FilePath, input.FilePath, StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Line <= 0 || diagnostic.Line > lines.Count)
                continue;

            var line = lines[diagnostic.Line - 1];
            if (diagnostic.Column > 0 && diagnostic.Column <= line.SpanIncludingLineBreak.Length + 1 &&
                updatedAttribute.Contains(line.Start + diagnostic.Column - 1))
                return null;
        }

        // A different broken binding can still stop this page from preparing.
        return fix;
    }

    /// <summary>Finds a compiler-proven key repair or unique prefix completion for a {tx:Loc}/{Loc} key (TX0243).</summary>
    public static WpfBindingMigrationQuickFix? FindLocalizationKeyFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options = null, bool namespaceOnly = false, bool implicitExtensions = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection)) return null;
        options ??= DefaultOptions(compilation);
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } authored ||
            !authored.HasSelectedLoc(selection, implicitExtensions))
            return null;

        WpfBindingMigrationQuickFix? fix = null;
        foreach (var candidate in WpfNativeBindingCompiler.FindLocalizationCorrections(input, compilation, options,
                     namespaceOnly, cancellationToken, implicitExtensions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.PlanLocalizationKey(candidate.Line, candidate.Column, candidate.OriginalValue,
                    candidate.RawToken, candidate.OldKey, candidate.NewKey) is not { } plan ||
                !ContainsSelection(plan.AttributeSpan, selection))
                continue;
            var keyEdit = plan.Edits.Single();
            if (candidate.IsPrefixCompletion &&
                (selection.Start < keyEdit.Start || selection.End > keyEdit.Start + keyEdit.OldText.Length))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(plan.AttributeSpan, plan.Edits, input.Text,
                isPrefixCompletion: candidate.IsPrefixCompletion)
            {
                SuggestedLocalizationKey = candidate.NewKey
            };
        }

        if (fix is null || !fix.TryApply(input.Text, out var updated))
            return null;

        var edit = fix.Edits.Single();
        var updatedAttribute = new TextSpan(fix.AttributeSpan.Start,
            fix.AttributeSpan.Length + edit.NewText.Length - edit.OldText.Length);
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: false, implicitProperties: false,
            implicitExtensions: implicitExtensions);
        var updatedInput = input with { Text = updated };
        var repaired = namespaceOnly
            ? compiler.PrepareResourceDictionary(updatedInput, compilation, options, cancellationToken)
            : compiler.Prepare(updatedInput, compilation, options, cancellationToken);
        if (repaired.Success) return fix;

        var lines = SourceText.From(updated).Lines;
        foreach (var diagnostic in repaired.Diagnostics)
        {
            if ((!diagnostic.IsError && WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity != DiagnosticSeverity.Error) ||
                !string.Equals(diagnostic.FilePath, input.FilePath, StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Line <= 0 || diagnostic.Line > lines.Count)
                continue;

            var line = lines[diagnostic.Line - 1];
            if (diagnostic.Column > 0 && diagnostic.Column <= line.SpanIncludingLineBreak.Length + 1 &&
                updatedAttribute.Contains(line.Start + diagnostic.Column - 1))
                return null;
        }

        return fix;
    }

    /// <summary>Finds a verified spelling repair for a stock WPF binding in typed scope.</summary>
    public static WpfBindingMigrationQuickFix? FindOrdinaryTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection))
            return null;

        var (document, diagnostics) = CreateParser(compilation, options).Parse(input);
        return document is null || diagnostics.Any(diagnostic => diagnostic.IsError) ? null :
            WpfBindingPathValidator.FindOrdinaryTypoFix(document, compilation, input.Text, selection, cancellationToken);
    }

    private static bool CanFindFix(XamlFileInput input, Compilation compilation, TextSpan selection) =>
        compilation.Language == LanguageNames.CSharp && input.SourceItemGroup is ("Page" or "ApplicationDefinition") &&
        selection.End <= input.Text.Length;

    private static bool ContainsSelection(TextSpan attribute, TextSpan selection) =>
        selection.IsEmpty ? attribute.Contains(selection.Start) : attribute.Contains(selection);

    private static GeneratorOptions DefaultOptions(Compilation compilation) => GeneratorOptions.From(
        new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty).AnalyzerConfigOptionsProvider.GlobalOptions,
        compilation.AssemblyName);
}

/// <summary>An exact binding rewrite for one authored XAML snapshot.</summary>
public sealed class WpfBindingMigrationQuickFix
{
    internal WpfBindingMigrationQuickFix(TextSpan attributeSpan, ImmutableArray<WpfBindingMigrationEdit> edits,
        string sourceSnapshot, string? suggestedMember = null, bool isPrefixCompletion = false)
    {
        AttributeSpan = attributeSpan;
        Edits = edits;
        SourceSnapshot = sourceSnapshot;
        SuggestedMember = suggestedMember;
        IsPrefixCompletion = isPrefixCompletion;
    }

    /// <summary>The full authored attribute from its name through its closing quote.</summary>
    public TextSpan AttributeSpan { get; }

    /// <summary>Edits whose offsets refer to the source snapshot.</summary>
    public ImmutableArray<WpfBindingMigrationEdit> Edits { get; }

    /// <summary>The complete XAML text used to verify the binding and choose its edits.</summary>
    public string SourceSnapshot { get; }

    /// <summary>The proposed member token, or null for a binding conversion.</summary>
    public string? SuggestedMember { get; }

    /// <summary>The proposed localization key for a TX0243 repair, if applicable.</summary>
    public string? SuggestedLocalizationKey { get; internal init; }

    internal string? SuggestedTemplate { get; init; }
    internal string? SuggestedPart { get; init; }
    internal string? AddedPart { get; init; }
    internal string? CompactSpelling { get; init; }

    /// <summary>Whether applying this action includes a declaration of the Typed XAML namespace.</summary>
    public bool ImportsTypedNamespace { get; internal init; }

    /// <summary>Whether the suggested member completes a unique property prefix.</summary>
    public bool IsPrefixCompletion { get; }

    /// <summary>Applies the edits only if the complete current text still matches the analyzed snapshot.</summary>
    public bool TryApply(string currentSource, out string updatedSource)
    {
        updatedSource = currentSource;
        if (!string.Equals(SourceSnapshot, currentSource, StringComparison.Ordinal))
            return false;

        updatedSource = SourceText.From(currentSource).WithChanges(Edits.OrderBy(edit => edit.Start)
            .Select(edit => new TextChange(new TextSpan(edit.Start, edit.OldText.Length), edit.NewText))).ToString();
        return true;
    }
}
