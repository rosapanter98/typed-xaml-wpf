using System;
using System.Collections.Immutable;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlCompactAction
{
    // Offer the shortcut only on the qualified name. The member itself still belongs
    // to navigation and typo fixes. Avoid preparing a view on ordinary caret movement.
    internal static WpfBindingMigrationQuickFix? Find(XamlFileInput input, Compilation compilation,
        GeneratorOptions options, bool dictionary, TextSpan selection, bool properties, bool extensions,
        bool supportsSelectionShorthand, Project project, CancellationToken token)
    {
        var text = input.Text;
        if ((!properties && !extensions) || selection.End > text.Length) return null;
        var start = selection.Start;
        var end = selection.End;
        while (start > 0 && NamePart(text[start - 1])) start--;
        while (end < text.Length && NamePart(text[end])) end++;
        var qualified = text.Substring(start, end - start);
        var separator = qualified.IndexOf(':');
        var attached = qualified is "Grid.Row" or "Grid.Column";
        if (!attached && separator <= 0) return null;
        var localName = qualified.Substring(separator + 1);
        var extension = start > 0 && text[start - 1] == '{';
        if (!XamlFormProperties.Supports(project, localName)) return null;
        var alias = extension
            ? extensions && WpfNativeXamlDiscovery.IsImplicitExtensionName(localName) ? localName : null
            : !properties ? null
            : supportsSelectionShorthand && localName is "ListBox.SelectedItems" or "DataGrid.SelectedItems" ? "SelectedItems"
            : WpfImplicitPropertyAliases.GetAlias(localName);
        if (alias is null) return null;

        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        var xml = WpfBindingMigrationEdits.TryRead(text, prefixes);
        if (xml is null) return null;
        var source = SourceText.From(text);
        foreach (var attribute in xml.Root.DescendantsAndSelf().Attributes())
        {
            if (attribute.IsNamespaceDeclaration || !xml.TryGetValueSpan(attribute, out var valueStart, out var valueEnd))
                continue;
            var (line, column) = WpfBindingMigrationEdits.Position(attribute);
            var nameStart = source.Lines[line - 1].Start + column - 1;
            if (start != (extension ? valueStart + 1 : nameStart)) continue;
            if (extension)
            {
                var prefix = qualified.Substring(0, separator);
                var ns = attribute.Parent!.GetNamespaceOfPrefix(prefix)?.NamespaceName;
                if (ns is null) prefixes.TryGetValue(prefix, out ns);
                if (ns != WpfXmlNamespaces.TypedXaml) return null;
            }
            else if (attribute.Name.NamespaceName != (attached ? string.Empty : WpfXmlNamespaces.TypedXaml) ||
                attribute.Parent!.Attribute(alias) is not null) return null;

            // Comparing both outputs catches real properties, custom markup extensions,
            // foreign namespaces and ignored markup that would leave the spelling intact.
            // Preserve the replaced token's width during comparison so later bindings on
            // the same line keep identical authored source coordinates in trace metadata.
            var compiler = new WpfNativeBindingCompiler(false, properties, extensions);
            var before = compiler.PrepareForEditor(input, compilation, options, dictionary, token);
            if (!before.Success) return null;
            var padded = qualified.Length > alias.Length
                ? alias + new string(' ', qualified.Length - alias.Length)
                : alias;
            var edited = text.Remove(start, qualified.Length).Insert(start, padded);
            var after = compiler.PrepareForEditor(input with { Text = edited }, compilation, options, dictionary, token);
            // Rewritten attributes can leave different amounts of padding in start tags.
            if (!after.Success || before.GeneratedSource != after.GeneratedSource ||
                before.BindingCount != after.BindingCount ||
                before.PreparedXaml != after.PreparedXaml &&
                (WpfBindingMigrationEdits.TryRead(before.PreparedXaml) is not { } left ||
                    WpfBindingMigrationEdits.TryRead(after.PreparedXaml) is not { } right ||
                    !XNode.DeepEquals(left.Root, right.Root))) return null;
            return new WpfBindingMigrationQuickFix(TextSpan.FromBounds(nameStart, valueEnd + 1),
                ImmutableArray.Create(new WpfBindingMigrationEdit(start, qualified, alias)), text)
                { CompactSpelling = alias };
        }
        return null;

        static bool NamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';
    }
}
