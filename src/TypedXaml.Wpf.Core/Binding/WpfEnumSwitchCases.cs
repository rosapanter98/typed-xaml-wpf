using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Coverage is by enum constant. The action inserts one branch for each missing value.</summary>
internal sealed record WpfEnumSwitchCases(string Identity, bool OverridesDefault)
{
    internal string Preview(WpfBindingMigrationQuickFix fix) =>
        (OverridesDefault ? "These values will show an empty Border instead of the Default branch."
            : "Replace each empty Border with the content for that value.") +
        Environment.NewLine + Environment.NewLine + fix.Edits.Single().NewText.Trim();

    internal sealed class Coverage
    {
        private readonly IFieldSymbol[] members;
        private readonly Dictionary<string, object> values = new(StringComparer.Ordinal);
        private readonly Dictionary<object, string> seen = new();

        private Coverage(INamedTypeSymbol type)
        {
            members = type.GetMembers().OfType<IFieldSymbol>().Where(field => field.ConstantValue is not null).ToArray();
            foreach (var member in members) values[member.Name] = member.ConstantValue!;
        }

        internal static Coverage? Create(INamedTypeSymbol type) =>
            type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute") ? null : new(type);

        internal string? Include(string name)
        {
            if (!values.TryGetValue(name, out var value)) return null;
            if (seen.TryGetValue(value, out var alias)) return alias;
            seen.Add(value, name);
            return null;
        }

        internal bool Covers(string name) => values.TryGetValue(name, out var value) && seen.ContainsKey(value);

        internal ImmutableArray<IFieldSymbol> Missing()
        {
            // Retain the first spelling of each missing value without narrowing UInt64.
            var covered = new HashSet<object>(seen.Keys);
            return members.Where(field => covered.Add(field.ConstantValue!)).ToImmutableArray();
        }
    }

    internal static WpfBindingMigrationQuickFix? Find(XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, bool implicitProperties, bool implicitExtensions, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var text = input.Text;
        if (input.SourceItemGroup != "Page" || selection.Start >= text.Length ||
            text.IndexOf("Exhaustive", StringComparison.Ordinal) < 0) return null;
        var start = text.LastIndexOf('<', selection.Start);
        if (start < 0) return null;
        var end = start + 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('>' or '/')) end++;
        var name = text.Substring(start + 1, end - start - 1);
        if (name != "Switch" && !name.EndsWith(":Switch", StringComparison.Ordinal)) return null;
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(text, prefixes) is not { } xml ||
            xml.Root.Descendants(XName.Get("Switch", WpfXmlNamespaces.TypedXaml))
                .FirstOrDefault(e => xml.NameStart(e) == start + 1) is not { } element ||
            !bool.TryParse(element.Attribute("Exhaustive")?.Value, out var check) || !check ||
            element.Attribute("Value") is not { } selector ||
            !xml.TryGetOpeningTagSpan(element, out var header) || selection.Start >= header.End ||
            !header.Contains(selection)) return null;

        WpfBindingMigrationQuickFix? fix = null;
        var query = new WpfNativePathQuery
        {
            RecordMissingCases = (line, column, type, missing) =>
            {
                if (WpfBindingMigrationEdits.Position(selector) != (line, column)) return;
                var change = Insert(text, xml, element, name, header, missing);
                if (change is null) return;
                var identity = type.ContainingAssembly.Identity.Name + "|" +
                    type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "|" + type.EnumUnderlyingType + "|" +
                    string.Join("|", type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue)
                        .Select(f => $"{f.Name}={f.ConstantValue}"));
                fix = new WpfBindingMigrationQuickFix(header, ImmutableArray.Create(change), text)
                {
                    EnumCases = new WpfEnumSwitchCases(identity, element.Element(element.Name.Namespace + "Default") is not null)
                };
            }
        };
        WpfNativeBindingCompiler.CollectPathMembers(input, compilation, options, false, query, token,
            implicitProperties, implicitExtensions);
        if (fix is null || !fix.TryApply(text, out var updated)) return null;
        var compiler = new WpfNativeBindingCompiler(false, implicitProperties, implicitExtensions);
        return compiler.PrepareForEditor(input with { Text = updated }, compilation, options, false, token).Success ? fix : null;
    }

    // Use the opening tag's actual alias. GetPrefixOfNamespace may pick a different
    // one when two prefixes map to the same URI. Never serialize the existing tree.
    private static WpfBindingMigrationEdit? Insert(string text, WpfBindingMigrationEdits xml, XElement element,
        string name, TextSpan header, ImmutableArray<IFieldSymbol> missing)
    {
        var tag = name.Substring(0, name.Length - "Switch".Length) + "Case";
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var visual = element.GetDefaultNamespace() == wpf ? "<Border />" :
            element.GetPrefixOfNamespace(wpf) is { Length: > 0 } prefix ? $"<{prefix}:Border />" :
            $"<Border xmlns=\"{wpf}\" />";

        // Insert before the whitespace and comments that lead into the fallback.
        var previous = element.Elements().TakeWhile(e => e.Name.LocalName == "Case").LastOrDefault();
        var start = header.End;
        if (previous is not null &&
            !WpfBindingMigrationEdits.TryScanElementSpan(text, xml.NameStart(previous) - 1, out start, out _)) return null;
        var source = SourceText.From(text);
        var line = source.Lines.GetLineFromPosition(header.Start);
        var first = element.Elements().FirstOrDefault();
        var child = first is null ? line : source.Lines.GetLineFromPosition(xml.NameStart(first));
        var newline = line.EndIncludingLineBreak == line.End ? "\n" :
            text.Substring(line.End, line.EndIncludingLineBreak - line.End);
        var indent = LeadingSpace(line);
        var childIndent = child.LineNumber == line.LineNumber ? indent + (indent.Contains('\t') ? "\t" : "    ") : LeadingSpace(child);
        var multiline = child.LineNumber != line.LineNumber || first is null;
        var separator = multiline ? newline + childIndent : "";
        var insert = string.Concat(missing.Select(field =>
            $"{separator}<{tag} {new XAttribute("Is", field.Name)}>{visual}</{tag}>"));
        if (!element.IsEmpty) return new WpfBindingMigrationEdit(start, "", insert);
        start -= 2; // Replace the self-closing delimiter only.
        if (start > 0 && text[start - 1] == ' ') start--;
        return new WpfBindingMigrationEdit(start, text.Substring(start, header.End - start),
            ">" + insert + newline + indent + $"</{name}>");

        string LeadingSpace(TextLine owner)
        {
            var cursor = owner.Start;
            while (cursor < owner.End && text[cursor] is ' ' or '\t') cursor++;
            return text.Substring(owner.Start, cursor - owner.Start);
        }
    }
}
