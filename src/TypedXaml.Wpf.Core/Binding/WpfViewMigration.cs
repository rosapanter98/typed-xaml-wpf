using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>A single, explicitly confirmed data contract for an open view.</summary>
internal sealed class WpfViewMigration
{
    internal sealed record Unchanged(int Line, int Column, string Path, string Reason, bool PossibleError);

    private WpfViewMigration(INamedTypeSymbol model, bool addsScope, string evidence, WpfBindingMigrationQuickFix fix,
        ImmutableArray<Unchanged> kept)
    {
        Model = model.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        Assembly = model.ContainingAssembly.Identity.Name;
        AddsScope = addsScope;
        Evidence = evidence;
        Fix = fix;
        Kept = kept;
    }

    internal string Model { get; }
    internal string Assembly { get; }
    internal bool AddsScope { get; }
    internal string Evidence { get; }
    internal WpfBindingMigrationQuickFix Fix { get; }
    internal ImmutableArray<Unchanged> Kept { get; }
    internal int Changes => Fix.Edits.Count(edit => edit.OldText.Length != 0);

    internal bool AgreesWith(WpfViewMigration other) =>
        Model == other.Model && Assembly == other.Assembly && AddsScope == other.AddsScope && Evidence == other.Evidence &&
        Fix.SourceSnapshot == other.Fix.SourceSnapshot && Fix.Edits.SequenceEqual(other.Fix.Edits) &&
        Kept.SequenceEqual(other.Kept);

    private static bool HasRootBinding(WpfBindingMigrationEdits xml, CancellationToken token)
    {
        var parser = new MarkupExpressionParser();
        foreach (var attribute in xml.Root.DescendantsAndSelf().Attributes())
        {
            token.ThrowIfCancellationRequested();
            if (attribute.IsNamespaceDeclaration || !WpfMarkupExtensionSemantics.IsMarkupAttribute(attribute.Value) ||
                !parser.TryParseMarkupExtension(attribute.Value, out var markup) ||
                !(markup.Name == "Binding" || markup.Name.EndsWith(":Binding", StringComparison.Ordinal)) ||
                markup.NamedArguments.Keys.Any(name => name is "ElementName" or "Source" or "RelativeSource" or "XPath")) continue;
            var (line, column) = WpfBindingMigrationEdits.Position(attribute);
            if (xml.InRootScope(line, column)) return true;
        }
        return false;
    }

    internal static WpfViewMigration? Create(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions options, bool implicitProperties, bool implicitExtensions, CancellationToken token,
        bool directBindings = false, bool directTwoWay = false) =>
        Analyze(input, compilation, selection, options, implicitProperties, implicitExtensions, token,
            directBindings, directTwoWay, discoverModel: false, selectedModel: null, out _);

    internal static WpfViewMigration? Analyze(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions options, bool implicitProperties, bool implicitExtensions, CancellationToken token,
        bool directBindings, bool directTwoWay, bool discoverModel, string? selectedModel, out bool needsChoice)
    {
        needsChoice = false;
        token.ThrowIfCancellationRequested();
        if (input.SourceItemGroup != "Page" || compilation.Language != LanguageNames.CSharp ||
            input.Text.IndexOf("Binding", StringComparison.Ordinal) < 0) return null;

        var parser = WpfBindingMigrationService.CreateParser(compilation, options);
        var (document, diagnostics) = parser.Parse(input);
        if (document is not { IsValid: true, IsClassBacked: true } || diagnostics.Any(d => d.IsError) ||
            WpfBindingMigrationEdits.TryRead(input.Text, document.XmlNamespaces) is not { } xml ||
            !xml.TryGetRootOpeningTagSpan(out var rootTag) || !rootTag.Contains(selection) ||
            selection.Start >= rootTag.End) return null;

        var edits = ImmutableArray.CreateBuilder<WpfBindingMigrationEdit>();
        var addsScope = document.RootObject.DataType is null;
        if (selectedModel is not null && (!addsScope || !discoverModel)) return null;
        var evidence = "Declared on the root element.";
        WpfViewModelSource? constructor = null;
        WpfViewModelSource? proposedModel = null;
        if (addsScope)
        {
            var design = xml.Root.Attribute(XName.Get("DataContext", WpfXmlNamespaces.BlendDesign));
            if (discoverModel && selectedModel is null)
            {
                // The chooser must never override a declared contract or target a
                // document containing only nested bindings or literal text.
                needsChoice = HasRootBinding(xml, token);
                if (!needsChoice) return null;
                constructor = WpfViewModelSource.FromConstructor(compilation, document.ClassFullName!, token, out var uncertain);
                if (uncertain || xml.Root.Attributes().Any(a => !a.IsNamespaceDeclaration &&
                        (a.Name == "DataContext" || a.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal))) ||
                    xml.Root.Elements().Any(e => e.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal))) return null;
            }
            if (selectedModel is not null || design is null)
            {
                proposedModel = selectedModel is null ? constructor : WpfViewModelSource.Selected(compilation, selectedModel, token);
                if (proposedModel is null || !proposedModel.AddScope(compilation, input.Text, ref document, xml, edits)) return null;
                evidence = proposedModel.Evidence;
            }
            else
            {
                if (WpfBindingPathValidator.ReadDesignType(design) is not { Length: > 0 } proposed ||
                    !xml.AddRootScope(edits, design, proposed)) return null;
                // Reclassify under the proposed runtime contract, keeping the original
                // UTF-16 coordinates. In particular, a design hint alone cannot type an editor.
                document = document with { RootObject = document.RootObject with { DataType = proposed } };
                evidence = "Suggested by designer data.";
            }
        }

        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), false, false, false);
        var scope = WpfSemanticBinder.ResolveObjectScope(document.RootObject, context);
        if (scope.Context.DataType is not { TypeKind: TypeKind.Class, Arity: 0 } model ||
            !compilation.IsSymbolAccessibleWithin(model, compilation.Assembly)) return null;
        if ((proposedModel ?? constructor) is { } expected &&
            !SymbolEqualityComparer.Default.Equals(expected.Type, model)) return null;
        needsChoice = false;

        var kept = ImmutableArray.CreateBuilder<Unchanged>();
        var inScope = new HashSet<(int, int)>();
        var findings = WpfBindingPathValidator.ClassifyMigrationBindings(document, input.Text, compilation, token,
            observe: (assignment, source, _) =>
            {
                if (SymbolEqualityComparer.Default.Equals(source, model))
                    inScope.Add((assignment.Line, assignment.Column));
            }, implicitExtensions: implicitExtensions, authored: xml);
        foreach (var finding in findings)
        {
            token.ThrowIfCancellationRequested();
            var separate = !xml.InRootScope(finding.Line, finding.Column);
            if (finding.Kind == WpfBindingMigrationKind.Convertible && !separate &&
                inScope.Contains((finding.Line, finding.Column)))
            {
                edits.AddRange(finding.Edits);
                continue;
            }

            var reason = finding.ReviewReason ?? (separate || finding.Kind == WpfBindingMigrationKind.Convertible
                ? "Outside the root data scope." : finding.Message);
            kept.Add(new Unchanged(finding.Line, finding.Column, finding.Path, reason,
                !separate && finding.Kind == WpfBindingMigrationKind.Broken));
        }

        if (kept.Count == findings.Length) return null;
        var changes = edits.Distinct().OrderBy(edit => edit.Start).ToImmutableArray();
        var end = -1;
        foreach (var change in changes)
        {
            if (change.Start < end || change.Start < 0 || change.Start > input.Text.Length - change.OldText.Length ||
                string.CompareOrdinal(input.Text, change.Start, change.OldText, 0, change.OldText.Length) != 0) return null;
            end = change.Start + Math.Max(change.OldText.Length, 1);
        }

        var fix = new WpfBindingMigrationQuickFix(rootTag, changes, input.Text);
        if (!fix.TryApply(input.Text, out var updated)) return null;
        // Check the actual combined XAML, including the shared namespace, scope,
        // unchanged bindings and current compact syntax settings.
        var compiler = new WpfNativeBindingCompiler(false, implicitProperties, implicitExtensions)
        {
            DirectBindings = directBindings,
            DirectTwoWayBindings = directTwoWay
        };
        var prepared = compiler.PrepareForEditor(input with { Text = updated }, compilation, options, false, token);
        if (!prepared.Success || prepared.BindingCount < findings.Length - kept.Count) return null;
        return new WpfViewMigration(model, addsScope, evidence, fix, kept.ToImmutable());
    }
}
