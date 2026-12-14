using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Typed members or element names valid at the editor caret in a Native view.</summary>
public sealed record WpfBindingMemberCompletion(TextSpan Span, ImmutableArray<string> Members)
{
    /// <summary>A missing canonical prefix to declare only if the user accepts a matching member.</summary>
    public WpfBindingMigrationQuickFix? Import { get; private init; }

    /// <summary>Combines a member and its required namespace in one snapshot-checked undo operation.</summary>
    public WpfBindingMigrationQuickFix? WithImport(string member) =>
        Import is { } fix && Members.Contains(member)
            ? new WpfBindingMigrationQuickFix(fix.AttributeSpan,
                fix.Edits.Add(new WpfBindingMigrationEdit(Span.Start, fix.SourceSnapshot.Substring(Span.Start, Span.Length), member)),
                fix.SourceSnapshot) { ImportsTypedNamespace = true }
            : null;

    /// <summary>Resolves typed paths, calls, grid columns and label targets without executing application code.</summary>
    public static WpfBindingMemberCompletion? Find(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, int caret, CancellationToken cancellationToken) =>
        Find(input, compilation, options, namespaceOnly, caret, cancellationToken, implicitProperties: false, attributeName: false);

    /// <summary>Resolves opt-in control property names or typed operands in an editor snapshot.</summary>
    public static WpfBindingMemberCompletion? Find(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, int caret, CancellationToken cancellationToken, bool implicitProperties, bool attributeName) =>
        Find(input, compilation, options, namespaceOnly, caret, cancellationToken, implicitProperties, attributeName,
            implicitExtensions: false);

    /// <summary>Resolves member suggestions with the project's independent markup extension setting.</summary>
    public static WpfBindingMemberCompletion? Find(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, int caret, CancellationToken cancellationToken, bool implicitProperties, bool attributeName,
        bool implicitExtensions)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compilation.Language != LanguageNames.CSharp || caret < 0 || caret > input.Text.Length ||
            input.SourceItemGroup is not ("Page" or "ApplicationDefinition"))
            return null;

        var start = caret;
        var end = caret;
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(input.Text[start - 1])) start--;
        if (start > 0 && input.Text[start - 1] == '@') start--;
        while (end < input.Text.Length && SyntaxFacts.IsIdentifierPartCharacter(input.Text[end])) end++;
        var span = TextSpan.FromBounds(start, end);
        var prefix = input.Text.Substring(start, caret - start).TrimStart('@');
        // Resolve the receiver through the same Roslyn lookup as a typed binding, even when the
        // authored word is empty or already names a property. The editor buffer is never modified.
        var marker = "__TypedXamlCompletion_" + Guid.NewGuid().ToString("N");
        var import = attributeName ? null : WpfBindingMigrationService.FindNamespaceImport(input, compilation, span, options);
        var probe = attributeName ? CompleteAttribute(input.Text, span.End, marker) : CloseIncompleteCall(input.Text, span, marker, implicitExtensions);
        var text = input.Text.Remove(start, span.Length).Insert(start, probe);
        if (import is not null)
            text = text.Insert(import.Edits[0].Start, import.Edits[0].NewText);
        // Native parsing owns prefix resolution (including project prefixes), typed scopes
        // and quoted expressions. Only a supported typed operand can consume the probe.
        var members = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var query = new WpfNativePathQuery { ProbeMember = marker, Prefix = prefix, Members = members };
        WpfNativeBindingCompiler.CollectPathMembers(input with { Text = text }, compilation, options, namespaceOnly,
            query, cancellationToken, implicitProperties, implicitExtensions);
        return members.Count == 0 ? null : new WpfBindingMemberCompletion(span, members.ToImmutableArray()) { Import = import };
    }

    // Complete the probe as a valid XML attribute without replacing the user's value.
    private static string CompleteAttribute(string source, int end, string marker)
    {
        while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        return end < source.Length && source[end] == '=' ? marker : marker + "=\"\"";
    }

    internal static void CollectStyleProperties(XElement root, BindingContext context)
    {
        if (context.NativePathQuery is not { Members: { } members, ProbeMember: { } marker } query) return;
        XNamespace tx = WpfXmlNamespaces.TypedXaml;
        var probe = root.DescendantsAndSelf().Where(e => e.Name.Namespace == tx)
            .SelectMany(e => e.Attributes()).FirstOrDefault(a => a.Name == marker ||
                a.Name == "TargetName" && a.Value == marker);
        if (probe?.Parent is not { } owner) return;

        bool Available(string name) => name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
            owner.Attribute(name) is null;

        INamedTypeSymbol? target;
        var when = owner.Name == tx + "When";
        if (owner.Name == tx + "Set" && owner.Parent?.Name == tx + "When" &&
            owner.Parent.Parent is { } template && template.Name == tx + "Template")
        {
            var targets = WpfNativeCompactStyles.NamedTargets(template, context)
                .GroupBy(item => item.Name).Where(group => group.Count() == 1).Select(group => group.First());
            if (probe.Name == "TargetName")
            {
                foreach (var item in targets)
                    if (item.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)) members.Add(item.Name);
                return;
            }
            if (Available("TargetName")) members.Add("TargetName");
            var name = owner.Attribute("TargetName")?.Value;
            if (name is null) return;
            target = targets.FirstOrDefault(item => item.Name == name).Type;
        }
        else
        {
            if (probe.Name != marker) return;
            var container = when ? owner.Parent : owner;
            if (container is null || container.Name != tx + "Style" && container.Name != tx + "Template") return;
            if (container == owner)
            {
                if (Available("TargetType")) members.Add("TargetType");
                if (owner.Name == tx + "Template") return;
                if (Available("BasedOn")) members.Add("BasedOn");
            }
            target = WpfNativeCompactStyles.ResolveTarget(container, context);
        }
        if (target is null) return;
        var needsCondition = when && !owner.Attributes().Any(a => !a.IsNamespaceDeclaration &&
            a.Name.Namespace == XNamespace.None && WpfNativeCompactStyles.IsCondition(target, a.Name.LocalName, context));
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(target))
        foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
        {
            if (property.IsStatic || !property.CanBeReferencedByName ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public || !Available(property.Name)) continue;
            if (when && WpfNativeCompactStyles.IsCondition(target, property.Name, context) != needsCondition) continue;
            if (needsCondition || WpfNativeCompactStyles.CanSet(target, property.Name, context))
                members.Add(property.Name);
        }
    }

    internal static void CollectImplicitProperties(XAttribute attribute, BindingContext context)
    {
        if (attribute.Parent is not { } owner || context.NativePathQuery is not { Members: { } members } query) return;
        XNamespace tx = WpfXmlNamespaces.TypedXaml;
        foreach (var name in WpfImplicitPropertyAliases.Names)
        {
            if (!name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) ||
                !WpfNativeImplicitProperties.AppliesTo(owner, name, context) ||
                owner.Attribute(name) is not null ||
                owner.Attribute(tx + WpfImplicitPropertyAliases.GetCanonicalName(name)!) is not null)
                continue;

            var available = name switch
            {
                "Spacing" => owner.Attribute(tx + "Spacing") is null,
                "Cell" => owner.Attribute(tx + "Grid") is null &&
                    owner.Attribute("Grid.Row") is null && owner.Attribute("Grid.Column") is null,
                "For" => context.Document.IsClassBacked && owner.Attribute("Target") is null &&
                    !owner.Ancestors().Any(node => node.Name.LocalName is "DataTemplate" or "ControlTemplate" or
                        "HierarchicalDataTemplate" or "ResourceDictionary" or "Style" || node.Name == tx + "Template" ||
                        node.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)),
                "Placeholder" or "SelectAllOnFocus" or "Submit" or "ClearButton" or "AutoToolTip" or
                    "Searchable" or "Selectable" or "RememberPlacement" or
                    "AutoScroll" or "ScrollToSelection" or "DoubleClick" or "RowDoubleClick" => context.Document.IsClassBacked,
                _ => true
            };
            if (available) members.Add(name);
        }
    }

    // List Members also runs immediately after '(' or ',' before the user has
    // finished the expression. Complete delimiters only in the probe copy.
    private static string CloseIncompleteCall(string source, TextSpan span, string marker, bool implicitExtensions)
    {
        var end = span.End;
        while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        if (end == source.Length || source[end] is not ('}' or '"' or '\'')) return marker;
        var open = source.LastIndexOf('{', Math.Max(0, span.Start - 1));
        if (open < 0 || open >= span.Start) return marker;
        var head = source.Substring(open + 1, span.Start - open - 1);
        var space = head.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0) return marker;
        var name = head.Substring(0, space);
        if (!name.EndsWith(":Call", StringComparison.Ordinal) && !(implicitExtensions && name == "Call")) return marker;
        var expression = head.Substring(space) + marker;
        if (SyntaxFactory.ParseExpression(expression) is InvocationExpressionSyntax { ArgumentList.CloseParenToken.IsMissing: true })
            marker += ")";
        return source[end] == '}' ? marker : marker + "}";
    }
}
