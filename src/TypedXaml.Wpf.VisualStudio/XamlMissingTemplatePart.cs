using System;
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

internal static class XamlMissingTemplatePart
{
    internal static WpfBindingMigrationQuickFix? Find(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, CancellationToken token)
    {
        var text = input.Text;
        if (selection.Start >= text.Length) return null;
        var start = text.LastIndexOf('<', selection.Start);
        if (start < 0) return null;
        var end = start + 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '>') end++;
        if (end == text.Length || !text.Substring(start, end - start).EndsWith("Template", StringComparison.Ordinal) ||
            text.IndexOf('>', start) < selection.End) return null;

        token.ThrowIfCancellationRequested();
        // Require authored namespaces. A speculative or globally injected prefix
        // need not be usable in the file that the user takes away from the editor.
        if (WpfBindingMigrationEdits.TryRead(text) is not { } xml) return null;
        var source = SourceText.From(text);
        var position = source.Lines.GetLinePosition(start + 1);
        var template = xml.Root.DescendantsAndSelf().FirstOrDefault(e =>
            WpfBindingMigrationEdits.Position(e) == (position.Line + 1, position.Character + 1));
        if (template is null || template.Attribute("TargetType") is null ||
            !(template.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
                (template.Name.LocalName == "ControlTemplate" || template.Name.LocalName == "Template" &&
                    XamlBindingQuickFixProvider.UsesImplicitProperties(project)) ||
              template.Name == XName.Get("Template", WpfXmlNamespaces.TypedXaml))) return null;
        var roots = template.Elements().Where(e => !e.Name.LocalName.Contains(".")).ToArray();
        if (roots.Length != 1 || roots[0] is not { } panel ||
            panel.Name.NamespaceName != WpfXmlNamespaces.Presentation ||
            panel.Name.LocalName is not ("StackPanel" or "Grid" or "WrapPanel" or "DockPanel" or "Canvas" or "UniformGrid") ||
            panel.Elements().Any(e => e.Name.LocalName.EndsWith(".Children", StringComparison.Ordinal)) ||
            new[] { template, panel }.Any(e => e.Attribute(XName.Get("FactoryMethod", WpfXmlNamespaces.Xaml)) != null ||
                e.Element(XName.Get("Arguments", WpfXmlNamespaces.Xaml)) != null) ||
            panel.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
            panel.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml) is not { Length: > 0 } xaml) return null;

        var capture = new WpfNativeBindingCompiler.CaptureDocument();
        var parser = WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options, observer: capture);
        if (parser.Parse(input).Document is not { IsValid: true } document ||
            panel.AncestorsAndSelf().Any(e => capture.IgnoredNamespaces.Contains(e.Name.NamespaceName) ||
                e.Name.NamespaceName == WpfXmlNamespaces.MarkupCompatibility)) return null;
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode, options.CSharpExpressionsEnabled,
            options.ImplicitCSharpExpressionsEnabled);
        if (WpfNativeCompactStyles.ResolveTarget(template, context) is not { } owner ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Control", compilation, out var control) ||
            control is null || !TypeMemberFinder.IsSameOrDerivedFrom(owner, control) ||
            !compilation.IsSymbolAccessibleWithin(owner, compilation.Assembly)) return null;
        var used = WpfNativeCompactStyles.TemplateNames(template).Select(n => n.Value).ToArray();
        var missing = WpfNativeTemplateParts.GetParts(owner).Where(p => p.Required && !used.Contains(p.Name)).Take(2).ToArray();
        if (missing.Length != 1) return null;
        var part = missing[0];
        var spelling = new WpfPropertySpelling(part.Name);
        foreach (var name in used) spelling.Consider(name);
        if (spelling.Best is not null || !SyntaxFacts.IsValidIdentifier(part.Name) ||
            part.Type is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Microsoft.CodeAnalysis.Accessibility.Public,
                IsAbstract: false, IsGenericType: false, ContainingType: null } type ||
            !type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public && c.Parameters.IsEmpty) ||
            !WpfNativeTemplateBindings.IsVisualElement(type, context) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var frameworkElement) ||
            frameworkElement is null || !TypeMemberFinder.IsSameOrDerivedFrom(type, frameworkElement)) return null;

        foreach (var declaration in panel.AncestorsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration))
        {
            token.ThrowIfCancellationRequested();
            var prefix = declaration.Name.Namespace == XNamespace.None ? "" : declaration.Name.LocalName;
            var active = prefix.Length == 0 ? panel.GetDefaultNamespace() : panel.GetNamespaceOfPrefix(prefix);
            if (active?.NamespaceName != declaration.Value || capture.IgnoredNamespaces.Contains(declaration.Value) ||
                !SymbolEqualityComparer.Default.Equals(type, TypeResolver.ResolveTypeSymbol(declaration.Value,
                    type.Name, ImmutableArray<string>.Empty, context))) continue;
            var tag = prefix.Length == 0 ? type.Name : prefix + ":" + type.Name;
            var child = $"<{tag} {xaml}:Name=\"{part.Name}\" />";
            if (Insert(source, xml, panel, child) is not { } edit) return null;
            return new WpfBindingMigrationQuickFix(TextSpan.FromBounds(start, text.IndexOf('>', start) + 1),
                ImmutableArray.Create(edit), text) { AddedPart = part.Name };
        }
        return null;
    }

    private static WpfBindingMigrationEdit? Insert(SourceText text, WpfBindingMigrationEdits xml, XElement panel, string child)
    {
        // Preserve existing property elements, comments, indentation and newlines verbatim.
        var first = panel.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains("."));
        var (line, column) = WpfBindingMigrationEdits.Position(first ?? panel);
        var row = text.Lines[line - 1];
        var start = row.Start + column - 2;
        if (first is not null)
        {
            var indent = text.ToString(TextSpan.FromBounds(row.Start, start));
            var separator = line > 1 && string.IsNullOrWhiteSpace(indent)
                ? text.ToString(TextSpan.FromBounds(text.Lines[line - 2].End, start)) : "";
            return new WpfBindingMigrationEdit(start, "", child + separator);
        }
        if (panel.HasElements) return null;
        var end = start + 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('/' or '>')) end++;
        var tag = text.ToString(TextSpan.FromBounds(start + 1, end));
        if (panel.LastAttribute is { } attribute)
        {
            if (!xml.TryGetValueSpan(attribute, out _, out var last)) return null;
            end = last + 1;
        }
        var close = end;
        while (close < text.Length && char.IsWhiteSpace(text[close])) close++;
        if (!panel.IsEmpty) return new WpfBindingMigrationEdit(close + 1, "", child);
        return new WpfBindingMigrationEdit(end, text.ToString(TextSpan.FromBounds(end, close + 2)),
            ">" + child + "</" + tag + ">");
    }

    internal static string Preview(WpfBindingMigrationQuickFix fix)
    {
        var edit = fix.Edits.Single();
        if (edit.OldText.Length == 0) return edit.NewText.TrimEnd();
        fix.TryApply(fix.SourceSnapshot, out var updated);
        var text = SourceText.From(updated);
        return text.Lines.GetLineFromPosition(edit.Start).ToString().Trim();
    }
}
