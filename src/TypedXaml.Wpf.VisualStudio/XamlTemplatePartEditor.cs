using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlTemplatePartEditor(TextSpan span, XAttribute name, XElement template, INamedTypeSymbol owner,
    ImmutableArray<WpfNativeTemplateParts.Part> parts, ImmutableArray<string> available)
{
    internal static bool IsName(string text, int end) =>
        end > 4 && (char.IsWhiteSpace(text[end - 5]) || text[end - 5] == ':') &&
        string.CompareOrdinal(text, end - 4, "Name", 0, 4) == 0;

    internal static XamlTemplatePartEditor? Find(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, CancellationToken token)
    {
        // Quick Actions also runs for ordinary bindings. Only parse a possible Name value.
        var start = selection.Start;
        if (selection.End > input.Text.Length) return null;
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(input.Text[start - 1])) start--;
        if (start == 0 || input.Text[start - 1] is not ('"' or '\'')) return null;
        var end = start - 1;
        while (end > 0 && char.IsWhiteSpace(input.Text[end - 1])) end--;
        if (end == 0 || input.Text[--end] != '=') return null;
        while (end > 0 && char.IsWhiteSpace(input.Text[end - 1])) end--;
        if (!IsName(input.Text, end) || input.Text.IndexOf("Template", 0, end, StringComparison.Ordinal) < 0) return null;

        token.ThrowIfCancellationRequested();
        var capture = new WpfNativeBindingCompiler.CaptureDocument();
        var parser = WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options, observer: capture);
        if (parser.Parse(input).Document is not { } document || capture.Document?.Root is not { } root) return null;
        var xml = new WpfBindingMigrationEdits(input.Text, root);
        var implicitProperties = XamlBindingQuickFixProvider.UsesImplicitProperties(project);
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (attribute.Name.LocalName != "Name" ||
                attribute.Name.NamespaceName is not ("" or WpfXmlNamespaces.Xaml) ||
                !xml.TryGetValueSpan(attribute, out var from, out var to) || from != start || selection.End > to ||
                attribute.Value.Length != to - from || attribute.Parent is not { } element) continue;
            token.ThrowIfCancellationRequested();
            if (element.AncestorsAndSelf().Any(e => capture.IgnoredNamespaces.Contains(e.Name.NamespaceName))) return null;
            var scope = element.Ancestors().FirstOrDefault(e =>
                e.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
                    (e.Name.LocalName == "ControlTemplate" || implicitProperties && e.Name.LocalName == "Template") ||
                e.Name.NamespaceName == WpfXmlNamespaces.TypedXaml && e.Name.LocalName == "Template");
            if (scope is null) return null;

            var used = new HashSet<string>(StringComparer.Ordinal);
            var found = false;
            foreach (var other in WpfNativeCompactStyles.TemplateNames(scope))
            {
                if (other == attribute) found = true;
                else used.Add(other.Value);
            }
            if (!found) return null; // A nested template, style or resource owns the name.
            var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
                ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode, options.CSharpExpressionsEnabled,
                options.ImplicitCSharpExpressionsEnabled);
            if (WpfNativeCompactStyles.ResolveTarget(scope, context) is not { } target ||
                TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName,
                    ImmutableArray<string>.Empty, context) is not { } actual) return null;
            var contracts = WpfNativeTemplateParts.GetParts(target)
                .Where(p => SyntaxFacts.IsValidIdentifier(p.Name)).ToImmutableArray();
            if (contracts.IsEmpty) return null;
            var candidates = contracts.Where(p => !used.Contains(p.Name) && WpfNativeTemplateParts.Accepts(compilation, actual, p))
                .Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToImmutableArray();
            return new XamlTemplatePartEditor(TextSpan.FromBounds(from, to), attribute, scope, target, contracts, candidates);
        }
        return null;
    }

    internal WpfBindingMemberCompletion? Complete(int caret)
    {
        var prefix = name.Value.Substring(0, caret - span.Start);
        var matches = available.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToImmutableArray();
        return matches.IsEmpty ? null : new WpfBindingMemberCompletion(span, matches);
    }

    internal (TextSpan Span, string Content)? Hover(int position)
    {
        if (!span.Contains(position)) return null;
        foreach (var part in parts)
            if (part.Name == name.Value)
                return (span, $"{owner.Name}.{part.Name} — {part.Type.ToDisplayString()}" + Environment.NewLine +
                    (part.Required ? "Required template part" : "Optional template part"));
        return null;
    }

    internal WpfBindingMigrationQuickFix? Fix(string text)
    {
        if (!name.Value.StartsWith("PART_", StringComparison.OrdinalIgnoreCase) || parts.Any(p => p.Name == name.Value))
            return null;
        var spelling = new WpfPropertySpelling(name.Value);
        foreach (var candidate in available) spelling.Consider(candidate);
        if (spelling.IsAmbiguous || spelling.Best is not { } replacement) return null;
        // A one-token edit cannot safely update ElementName, TargetName or other references.
        bool MentionsName(string value) => value.IndexOf(name.Value, StringComparison.Ordinal) >= 0;
        if (template.DescendantsAndSelf().Attributes().Any(a => a != name && MentionsName(a.Value)) ||
            template.DescendantNodes().OfType<XText>().Any(t => MentionsName(t.Value))) return null;
        var edit = new WpfBindingMigrationEdit(span.Start, name.Value, replacement);
        return new WpfBindingMigrationQuickFix(span, ImmutableArray.Create(edit), text) { SuggestedPart = replacement };
    }
}
