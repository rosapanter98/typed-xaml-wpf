using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

// WPF cannot use the current assembly's URI mappings for these local static
// owners during markup compilation. Materialize only their CLR QName; native
// StaticExtension still owns member lookup and evaluation.
internal sealed class WpfNativeStaticOwnerRewriter
{
    private readonly XElement root;
    private readonly HashSet<string> usedPrefixes;
    private readonly Dictionary<string, string> clrPrefixes = new(StringComparer.Ordinal);
    private readonly MarkupExpressionParser parser = new();

    internal WpfNativeStaticOwnerRewriter(XElement root, IEnumerable<string> globalPrefixes)
    {
        this.root = root;
        usedPrefixes = new HashSet<string>(globalPrefixes, StringComparer.Ordinal);
        foreach (var declaration in root.DescendantsAndSelf().Attributes()
                     .Where(attribute => attribute.IsNamespaceDeclaration))
            usedPrefixes.Add(declaration.Name.LocalName);
    }

    internal string Rewrite(string value, BindingContext context, int line, int column)
    {
        if (!parser.TryParseMarkupExtension(value, out var markup)) return value;
        var replacements = new Dictionary<int, string>();
        foreach (var argument in markup.Arguments)
        {
            // Raw quotes keep literal text opaque, including text which resembles
            // another markup extension. The shared parser owns nested envelopes.
            var raw = argument.RawValue ?? argument.Value;
            var nested = Rewrite(raw, context, line, column);
            if (nested != raw) replacements.Add(argument.Position, nested);
        }

        if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Static &&
            TryGetMemberArgument(markup, out var member))
        {
            var token = XamlQuotedValueSemantics.TrimAndUnquote(member.Value);
            if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, '.', out var ownerToken, out _) &&
                NeedsClrAlias(ownerToken, context) &&
                WpfStaticMemberBinder.TryResolveReference(markup, context, line, column, out var owner, out _) &&
                owner.ContainingType is null && owner.Arity == 0 &&
                SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, context.Compilation.Assembly))
            {
                var raw = member.RawValue ?? member.Value;
                var start = XamlQuotedValueSemantics.IsWrapped(raw) ? 1 : 0;
                if (raw.Substring(start).StartsWith(ownerToken + ".", StringComparison.Ordinal))
                    replacements[member.Position] = raw.Substring(0, start) + Qualify(owner) +
                        raw.Substring(start + ownerToken.Length);
            }
        }

        return MarkupExtensionResolver.RewriteMarkupArguments(value, markup, replacements);
    }

    private static bool TryGetMemberArgument(MarkupExtensionInfo markup, out MarkupExtensionArgument member)
    {
        member = default;
        var found = false;
        foreach (var argument in markup.Arguments)
        {
            if (argument.IsNamed && argument.Name == "MemberType") return false;
            if (argument.IsNamed && argument.Name != "Member") continue;
            if (found) return false;
            member = argument;
            found = true;
        }
        return found;
    }

    private static bool NeedsClrAlias(string ownerToken, BindingContext context)
    {
        var prefix = string.Empty;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(ownerToken, ':', out var explicitPrefix, out _))
            prefix = explicitPrefix;
        return context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace) &&
            !XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out _, out _);
    }

    private string Qualify(INamedTypeSymbol owner)
    {
        var parts = new Stack<string>();
        for (var current = owner.ContainingNamespace; !current.IsGlobalNamespace; current = current.ContainingNamespace)
            parts.Push(current.Name);
        var clrNamespace = string.Join(".", parts);
        if (!clrPrefixes.TryGetValue(clrNamespace, out var prefix))
        {
            prefix = "__wxsgStatic";
            for (var suffix = 1; usedPrefixes.Contains(prefix); suffix++) prefix = "__wxsgStatic" + suffix;
            usedPrefixes.Add(prefix);
            clrPrefixes.Add(clrNamespace, prefix);
            root.SetAttributeValue(XNamespace.Xmlns + prefix, "clr-namespace:" + clrNamespace);
        }
        return prefix + ":" + owner.Name;
    }
}
