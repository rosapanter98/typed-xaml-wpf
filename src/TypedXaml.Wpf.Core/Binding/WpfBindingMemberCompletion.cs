using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Typed members or element names valid at the editor caret in a Native view.</summary>
public sealed record WpfBindingMemberCompletion(TextSpan Span, ImmutableArray<string> Members)
{
    // Only the identifier changes while the user filters a list. Keep a single result per
    // live compilation, excluding the probe word but including its position and all other text.
    // Import edits and replacement spans always belong to the current snapshot.
    private sealed record Probe(XamlFileInput Input, int Start, GeneratorOptions Options, bool Dictionary,
        bool ImplicitProperties, bool AttributeName, bool ImplicitExtensions, bool SupportsGrid35, bool SupportsEditor36,
        bool SupportsGrid37, bool SupportsEditor37, bool SupportsGrid38, bool SupportsEditor38, bool SupportsGrid39,
        bool SupportsEditor39, bool SupportsEditor310, bool SupportsEditor311, WpfBindingMigrationEdit? Import);
    private sealed record Candidates(Probe Probe, string Prefix, ImmutableArray<string> Members);
    private static readonly ConditionalWeakTable<Compilation, StrongBox<Candidates?>> LastProbe = new();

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
        bool implicitExtensions) =>
        Find(input, compilation, options, namespaceOnly, caret, cancellationToken, implicitProperties, attributeName,
            implicitExtensions, supportsGrid35: true);

    // The VSIX can serve older packages. Include the project capability in each cached probe.
    internal static WpfBindingMemberCompletion? Find(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, int caret, CancellationToken cancellationToken, bool implicitProperties, bool attributeName,
        bool implicitExtensions, bool supportsGrid35, bool supportsEditor36 = true,
        bool supportsGrid37 = true, bool supportsEditor37 = true, bool supportsGrid38 = true, bool supportsEditor38 = true,
        bool supportsGrid39 = true, bool supportsEditor39 = true, bool supportsEditor310 = true, bool supportsEditor311 = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compilation.Language != LanguageNames.CSharp || caret < 0 || caret > input.Text.Length ||
            input.SourceItemGroup is not ("Page" or "ApplicationDefinition"))
            return null;

        if (attributeName && supportsEditor36 && WpfTypedXamlSyntaxCompletion.TryComplete(input, compilation, options, namespaceOnly,
                caret, cancellationToken, supportsEditor38, supportsGrid39, supportsEditor39, supportsEditor310, supportsEditor311) is { } syntaxCompletion)
            return syntaxCompletion;

        var start = caret;
        var end = caret;
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(input.Text[start - 1])) start--;
        if (start > 0 && input.Text[start - 1] == '@') start--;
        while (end < input.Text.Length && SyntaxFacts.IsIdentifierPartCharacter(input.Text[end])) end++;
        if (!attributeName && (supportsEditor36 || supportsEditor39))
            ExpandEncodedIdentifier(input.Text, ref start, ref end);
        var span = TextSpan.FromBounds(start, end);
        var prefix = input.Text.Substring(start, caret - start).TrimStart('@');
        if (prefix.IndexOf('&') >= 0) prefix = System.Net.WebUtility.HtmlDecode(prefix);
        // Resolve the receiver through the same Roslyn lookup as a typed binding, even when the
        // authored word is empty or already names a property. The editor buffer is never modified.
        var import = attributeName ? null : WpfBindingMigrationService.FindNamespaceImport(input, compilation, span,
            options, supportsEditor36, supportsEditor37, supportsEditor39, supportsEditor310, supportsEditor311);
        var key = new Probe(input with { Text = input.Text.Remove(start, span.Length) }, start, options,
            namespaceOnly, implicitProperties, attributeName, implicitExtensions, supportsGrid35, supportsEditor36,
            supportsGrid37, supportsEditor37, supportsGrid38, supportsEditor38, supportsGrid39, supportsEditor39,
            supportsEditor310, supportsEditor311, import?.Edits[0]);
        var slot = LastProbe.GetOrCreateValue(compilation);
        var candidates = Volatile.Read(ref slot.Value);
        if (candidates?.Probe != key || !prefix.StartsWith(candidates.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var marker = "__TypedXamlCompletion_" + Guid.NewGuid().ToString("N");
            var probe = attributeName ? CompleteAttribute(input.Text, span.End, marker) : marker;
            var text = key.Input.Text.Insert(start, probe);
            if (!attributeName) text = CloseIncompleteCall(text, start, marker, implicitExtensions);
            if (import is not null)
            {
                var importStart = import.Edits[0].Start;
                if (importStart > start) importStart += text.Length - input.Text.Length;
                text = text.Insert(importStart, import.Edits[0].NewText);
            }
            // Native parsing owns prefix resolution (including project prefixes), typed scopes
            // and quoted expressions. Only a supported typed operand can consume the probe.
            var members = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
            var query = new WpfNativePathQuery
            {
                ProbeMember = marker, Prefix = prefix, Members = members, SupportsGrid35 = supportsGrid35,
                SupportsEditor36 = supportsEditor36,
                SupportsGrid37 = supportsGrid35 && supportsGrid37,
                SupportsGrid38 = supportsGrid38,
                SupportsGrid39 = supportsGrid38 && supportsGrid39,
                SupportsEditor39 = supportsEditor39,
                SupportsEditor310 = supportsEditor310,
                SupportsEditor311 = supportsEditor311,
                SupportsEditor38 = supportsEditor38,
                SupportsEditor37 = supportsEditor36 && supportsEditor37
            };
            WpfNativeBindingCompiler.CollectPathMembers(input with { Text = text }, compilation, options, namespaceOnly,
                query, cancellationToken, implicitProperties, implicitExtensions);
            cancellationToken.ThrowIfCancellationRequested();
            candidates = new Candidates(key, prefix, members.ToImmutableArray());
            Volatile.Write(ref slot.Value, candidates);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var matches = prefix.Length == candidates.Prefix.Length ? candidates.Members : candidates.Members
            .Where(name => name.TrimStart('@').StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToImmutableArray();
        return matches.IsEmpty ? null : new WpfBindingMemberCompletion(span, matches) { Import = import };
    }

    // VS replaces the authored spelling of a localization key or handler method.
    // Include numeric character references, leaving surrounding quotes intact.
    private static void ExpandEncodedIdentifier(string text, ref int start, ref int end)
    {
        if ((start == 0 || text[start - 1] != ';') && (end == text.Length || text[end] != '&'))
            return;
        var open = start - 1;
        while (open >= 0 && text[open] is not ('{' or '}' or '<' or '>')) open--;
        if (open < 0 || text[open] != '{') return;
        var next = open + 1;
        while (next < start && !char.IsWhiteSpace(text[next])) next++;
        var name = text.Substring(open + 1, next - open - 1);
        if (name is not ("Loc" or "Handler") && !name.EndsWith(":Loc", StringComparison.Ordinal) &&
            !name.EndsWith(":Handler", StringComparison.Ordinal)) return;

        while (start > 0 && text[start - 1] == ';')
        {
            var amp = text.LastIndexOf('&', start - 1, start - open);
            if (!IsIdentifierEntity(amp, start - 1)) break;
            start = amp;
            while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(text[start - 1])) start--;
        }
        while (end + 1 < text.Length && text[end] == '&' && text[end + 1] == '#')
        {
            var semi = end + 2;
            if (semi < text.Length && text[semi] == 'x') semi++;
            while (semi < text.Length && Uri.IsHexDigit(text[semi])) semi++;
            if (semi == text.Length || text[semi] != ';' || !IsIdentifierEntity(end, semi)) break;
            end = semi + 1;
            while (end < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[end])) end++;
        }

        bool IsIdentifierEntity(int amp, int semi)
        {
            if (amp < 0 || semi < amp + 3 || text[amp + 1] != '#' || text[amp + 2] == 'X') return false;
            var decoded = System.Net.WebUtility.HtmlDecode(text.Substring(amp, semi - amp + 1));
            return decoded.Length == 1 && SyntaxFacts.IsIdentifierPartCharacter(decoded[0]);
        }
    }

    // Complete the probe as a valid XML attribute without replacing the user's value.
    private static string CompleteAttribute(string source, int end, string marker)
    {
        while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        return end < source.Length && source[end] == '=' ? marker : marker + "=\"\"";
    }

    // In "Item is { Address.City: ... }" Roslyn parses the name as a constant
    // pattern until the colon is typed. Follow the same receiver in either form.
    internal static void CollectExpressionMembers(ExpressionSyntax syntax, BindingContext context)
    {
        var query = context.NativePathQuery!;
        var probe = syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .FirstOrDefault(node => node.Identifier.ValueText == query.ProbeMember);
        if (probe is null) return;
        var parts = new Stack<ExpressionSyntax>();
        if (probe.FirstAncestorOrSelf<SubpatternSyntax>() is { } member)
        {
            var path = member.ExpressionColon?.Expression ?? (member.Pattern as ConstantPatternSyntax)?.Expression;
            if (path is null || path.Span.End != probe.Span.End) return;
            parts.Push(path);
            foreach (var parent in member.Ancestors())
            {
                if (parent is RecursivePatternSyntax { Type: not null } || WpfExpressionPaths.GetUnsupportedRead(parent) is not null)
                    return;
                if (parent is SubpatternSyntax outer)
                {
                    if (outer.ExpressionColon is null) return;
                    parts.Push(outer.ExpressionColon.Expression);
                }
                if (parent is IsPatternExpressionSyntax test)
                {
                    parts.Push(test.Expression);
                    break;
                }
                if (parent is SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax selection })
                {
                    parts.Push(selection.GoverningExpression);
                    break;
                }
            }
            if (parts.Count < 2) return;
        }
        else
        {
            if (syntax.ContainsDiagnostics || probe.FirstAncestorOrSelf<PatternSyntax>() is not null ||
                probe.Parent is NameColonSyntax) return;
            ExpressionSyntax path = probe;
            while (path.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax or
                   ConditionalAccessExpressionSyntax or ParenthesizedExpressionSyntax)
                path = (ExpressionSyntax)path.Parent;
            if (path.Parent is InvocationExpressionSyntax or ElementAccessExpressionSyntax) return;
            parts.Push(path);
        }

        // Use the reactive expression rules for both patterns and value reads. A string,
        // for instance, has Length even though it isn't an INotifyPropertyChanged model.
        if (context.Compilation.SyntaxTrees.FirstOrDefault() is not { } tree) return;
        var model = context.Compilation.GetSemanticModel(tree);
        ITypeSymbol receiver = context.DataType!;
        var steps = new List<(string Name, bool Conditional)>();
        foreach (var part in parts)
        {
            if (steps.Count != 0)
                receiver = WpfExpressionPaths.UnwrapNullable(receiver);
            steps.Clear();
            if (!Append(part)) return;
            foreach (var (name, conditional) in steps)
            {
                if (conditional)
                {
                    if (receiver.IsValueType && receiver.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) return;
                    receiver = WpfExpressionPaths.UnwrapNullable(receiver);
                }
                var properties = model.LookupSymbols(0, receiver).OfType<IPropertySymbol>()
                    .Where(property => property.CanBeReferencedByName && WpfExpressionPaths.IsObservableProperty(property));
                if (name == query.ProbeMember)
                {
                    if (name != steps[steps.Count - 1].Name) return;
                    foreach (var property in properties.Where(p => p.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)))
                        query.Members!.Add(SyntaxFacts.GetKeywordKind(property.Name) == SyntaxKind.None ?
                            property.Name : "@" + property.Name);
                    return;
                }
                var candidates = properties.Where(property => property.Name == name).Take(2).ToArray();
                if (candidates.Length != 1) return;
                receiver = candidates[0].Type;
            }
        }

        // Follow syntax nodes instead of deleting '?' characters from arbitrary C#.
        // Only chains composed of property reads qualify. Calls and indexers stay out.
        bool Append(ExpressionSyntax node)
        {
            switch (node)
            {
                case IdentifierNameSyntax id:
                    steps.Add((id.Identifier.ValueText, false));
                    return true;
                case MemberBindingExpressionSyntax { Name: IdentifierNameSyntax bound }:
                    steps.Add((bound.Identifier.ValueText, true));
                    return true;
                case MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } access
                    when access.IsKind(SyntaxKind.SimpleMemberAccessExpression) && Append(access.Expression):
                    steps.Add((name.Identifier.ValueText, false));
                    return true;
                case ParenthesizedExpressionSyntax parens:
                    return Append(parens.Expression);
                case ConditionalAccessExpressionSyntax conditional:
                    return Append(conditional.Expression) && Append(conditional.WhenNotNull);
                default:
                    return false;
            }
        }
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
        var inline = when && owner.Parent?.Name.NamespaceName == WpfXmlNamespaces.Presentation;
        if (inline)
        {
            var host = owner.Parent!;
            target = TypeResolver.ResolveTypeSymbol(host.Name.NamespaceName, host.Name.LocalName,
                ImmutableArray<string>.Empty, context);
            if (target is null || !WpfNativeTemplateBindings.IsVisualElement(target, context)) return;
            if (Available("Condition")) members.Add("Condition");
            when = false;
        }
        else if (owner.Name == tx + "Set" && owner.Parent?.Name == tx + "When" &&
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
            if (inline && property.Name == "DataContext") continue;
            if (when && WpfNativeCompactStyles.IsCondition(target, property.Name, context) != needsCondition) continue;
            if (needsCondition || WpfNativeCompactStyles.CanSet(target, property.Name, context))
                members.Add(property.Name);
        }
    }

    internal static bool UsesFind(XElement owner) => owner.Name.LocalName == "DataGrid" &&
        string.Equals((owner.Attribute("SearchMode") ?? owner.Attribute(XName.Get("DataGrid.SearchMode", WpfXmlNamespaces.TypedXaml)))?.Value.Trim(),
            "Find", StringComparison.OrdinalIgnoreCase);

    internal static void CollectPagingProperties(XamlObjectNode node, BindingContext context, bool pagedRows)
    {
        if (context.NativePathQuery is not { SupportsEditor310: true, ProbeMember: { } marker, Members: { } members } query ||
            node.XmlNamespace != WpfXmlNamespaces.Presentation || node.XmlTypeName != "DataGrid") return;
        const string controls = WpfNativeImplicitProperties.ControlsNamespace;
        bool Has(string name) => node.PropertyAssignments.Any(a => a.XmlNamespace == controls && a.PropertyName == name);
        if (!pagedRows)
        {
            if (query.SupportsGrid39 && Has("GridPaste." + marker) && Has("GridPaste.Handler") &&
                !Has("GridPaste.FillDown") && !Has("Paging.Enabled") &&
                "FillDown".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                WpfTypedXamlSyntaxCompletion.SupportsFillDown(context.Compilation)) members.Add("FillDown");
            return;
        }
        if (node.PropertyAssignments.Any(a => a.XmlNamespace.Length == 0 && a.PropertyName == marker))
        {
            // The earlier shorthand pass only saw the spelling of ItemsSource.
            // Here we know whether the provider owns the query.
            members.ExceptWith(new[] { "Search", "SearchMembers", "SearchMode", "SortBy", "GroupBy", "Filter",
                "LiveSorting", "LiveGrouping", "LiveFiltering", "FilterHeaders", "FilterHeaderDelay", "DeferFilterRefresh" });
        }
        if (!Has("Paging." + marker) || Has("GridPaste.Handler") || Has("GridPaste.FillDown") || WpfNativePaging.IsDisabled(node)) return;
        foreach (var name in new[] { "Enabled", "Search", "Find" })
            if (!Has("Paging." + name) && name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                WpfTypedXamlSyntaxCompletion.SupportsPagingMember(context.Compilation, name)) members.Add(name);
    }

    internal static void CollectImplicitProperties(XAttribute attribute, BindingContext context)
    {
        if (attribute.Parent is not { } owner || context.NativePathQuery is not { Members: { } members } query) return;
        XNamespace tx = WpfXmlNamespaces.TypedXaml;
        // SelectedItems has two different owners and is only shorthand for a typed binding.
        // Keep native read-only members on other selectors and custom controls untouched.
        var control = owner.Name.LocalName;
        if (control is "ListBox" or "DataGrid" && context.Document.IsClassBacked &&
            "SelectedItems".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
            owner.Attribute("SelectedItems") is null && owner.Attribute(tx + (control + ".SelectedItems")) is null &&
            owner.Attribute("SelectionMode")?.Value.Trim() != "Single" &&
            !(control == "DataGrid" && owner.Attribute("SelectionUnit")?.Value.Trim() is "Cell" or "CellOrRowHeader") &&
            WpfNativeImplicitProperties.IsSelectionHost(control,
                TypeResolver.ResolveTypeSymbol(owner.Name.NamespaceName, control, ImmutableArray<string>.Empty, context), context))
            members.Add("SelectedItems");

        XNamespace ui = WpfNativeImplicitProperties.ControlsNamespace;
        if (owner.Name.NamespaceName == WpfXmlNamespaces.Presentation && owner.GetPrefixOfNamespace(ui) is { Length: > 0 })
            foreach (var optional in WpfImplicitPropertyAliases.OptionalNames)
                if (optional.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                    WpfImplicitPropertyAliases.OptionalControlProperty(optional, control) is { } attached &&
                    owner.Attribute(optional) is null && owner.Attribute(ui + attached) is null &&
                    WpfNativeImplicitProperties.SupportsOptionalMember(owner, optional, attached, context))
                    members.Add(optional);

        bool? typedSource = null;
        bool HasQueryOption(string key) => owner.Attribute(key) is not null || owner.Attribute(tx + ("Items." + key)) is not null;
        bool HasColumnOption(string key)
        {
            if (control != "DataGrid") return false;
            var container = owner.Elements().FirstOrDefault(e => e.Name.LocalName == "DataGrid.Columns" &&
                e.Name.Namespace == owner.Name.Namespace);
            foreach (var column in (container ?? owner).Elements())
            {
                if (column.Name != tx + "Column" &&
                    !(column.Name.LocalName == "Column" && column.Name.Namespace == owner.Name.Namespace))
                    continue;
                if (column.Attribute(key) is { } attr &&
                    (key is not ("Searchable" or "FilterHeader") || !bool.TryParse(attr.Value, out var enabled) || enabled))
                    return true;
            }
            return false;
        }
        bool HasHeaderFilters() => query.SupportsGrid38 &&
            (bool.TryParse((owner.Attribute("FilterHeaders") ?? owner.Attribute(tx + "DataGrid.FilterHeaders"))?.Value, out var enabled) &&
                enabled || HasColumnOption("FilterHeader"));
        bool HasColumnFilters() => HasColumnOption("Filter") || HasHeaderFilters() ||
            query.SupportsGrid39 && (HasColumnOption("FilterMin") || HasColumnOption("FilterMax"));
        bool SearchFilters() => HasQueryOption("Search") && !(query.SupportsGrid39 && UsesFind(owner));
        bool CanQuery(XAttribute? search = null)
        {
            if (!context.Document.IsClassBacked || owner.Attribute("ItemsSource") is not { } source) return false;
            var namespaces = context.XmlNamespaces;
            foreach (var declaration in owner.AncestorsAndSelf().Reverse().Attributes().Where(a => a.IsNamespaceDeclaration))
                namespaces = namespaces.SetItem(declaration.Name.Namespace == XNamespace.Xmlns ? declaration.Name.LocalName : "", declaration.Value);
            var scoped = context.WithXmlNamespaces(namespaces);
            return WpfCompiledBinding.IsDirectMarker(source.Value, scoped) &&
                (search is null || WpfCompiledBinding.IsDirectMarker(search.Value, scoped));
        }

        foreach (var name in WpfImplicitPropertyAliases.Names)
        {
            if (!name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) ||
                !WpfNativeImplicitProperties.AppliesTo(owner, name, context) ||
                owner.Attribute(name) is not null ||
                owner.Attribute(tx + WpfImplicitPropertyAliases.GetCanonicalName(name, control)!) is not null)
                continue;

            // Only the collection planner knows whether this grid generates a string filter.
            if (name == "FilterHeaderDelay")
            {
                if (query.SupportsGrid39) query.FilterHeaderDelayGrid = owner;
                continue;
            }

            static bool HasGridProperty(XElement? grid, string key) => grid?.Attribute(key) is not null ||
                grid?.Attribute(XName.Get("Grid." + key, WpfXmlNamespaces.TypedXaml)) is not null;
            bool HasGrid(string key) => HasGridProperty(owner, key);
            if (WpfImplicitPropertyAliases.IsGridPlacement(name))
            {
                var grid = owner.Parent?.Name.LocalName == "Grid.Children" ? owner.Parent.Parent : owner.Parent;
                if (HasGridProperty(grid, "AutoRows") || HasGridProperty(grid, "StackBelow") ||
                    HasGridProperty(grid, "MinColumnWidth")) continue;
            }
            bool RowsDeclared() => HasGrid("Rows") || owner.Attribute("RowDefinitions") is not null ||
                owner.Elements().Any(e => e.Name.LocalName == "Grid.RowDefinitions");
            bool ColumnsDeclared() => HasGrid("Columns") || owner.Attribute("ColumnDefinitions") is not null ||
                owner.Elements().Any(e => e.Name.LocalName == "Grid.ColumnDefinitions");
            var available = name switch
            {
                "Virtualize" => !WpfNativeMarkupRewriter.HasVirtualizationConflict(owner),
                "Spacing" when control == "Grid" => !HasGrid("RowSpacing") && !HasGrid("ColumnSpacing"),
                "Spacing" => owner.Attribute(tx + "Spacing") is null,
                "RowSpacing" or "ColumnSpacing" => !HasGrid("Spacing"),
                "AutoRows" => !RowsDeclared(),
                "StackBelow" => context.Document.IsClassBacked && !RowsDeclared() && !HasGrid("MinColumnWidth"),
                "MinColumnWidth" => context.Document.IsClassBacked && !RowsDeclared() && !ColumnsDeclared() && !HasGrid("StackBelow"),
                "Rows" => !RowsDeclared() && !HasGrid("AutoRows") && !HasGrid("StackBelow") && !HasGrid("MinColumnWidth"),
                "Columns" => !ColumnsDeclared() && !HasGrid("MinColumnWidth"),
                "LiveEditing" => context.Document.IsClassBacked && owner.Attribute(tx + "Scope.DefaultUpdateSourceTrigger") is null,
                "ShowShortcut" => context.Document.IsClassBacked && owner.Attribute("ToolTip") is null &&
                    owner.Attribute("ToolTipService.ToolTip") is null &&
                    !owner.Elements().Any(e => e.Name.LocalName.EndsWith(".ToolTip", StringComparison.Ordinal)),
                "ValidationSummary" => context.Document.IsClassBacked &&
                    !owner.Attributes().Any(a => WpfNativeMarkupRewriter.OwnsSummaryItems(a.Name.LocalName)) &&
                    !owner.Elements().Any(e => !e.Name.LocalName.Contains(".") ||
                        WpfNativeMarkupRewriter.OwnsSummaryItems(e.Name.LocalName)),
                "Row" or "Column" => owner.Attribute(tx + "Grid") is null && owner.Attribute(tx + "Grid.Cell") is null &&
                    owner.Attribute("Cell") is null && owner.Attribute("Grid." + name) is null,
                "Cell" => owner.Attribute(tx + "Grid") is null &&
                    owner.Attribute("Row") is null && owner.Attribute("Column") is null &&
                    owner.Attribute("Grid.Row") is null && owner.Attribute("Grid.Column") is null,
                "For" => context.Document.IsClassBacked && owner.Attribute("Target") is null &&
                    !owner.Ancestors().Any(node => node.Name.LocalName is "DataTemplate" or "ControlTemplate" or
                        "HierarchicalDataTemplate" or "ResourceDictionary" or "Style" || node.Name == tx + "Template" ||
                        node.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)),
                "LiveSorting" => (HasQueryOption("SortBy") || HasColumnOption("Sort")) && (typedSource ??= CanQuery()),
                "LiveGrouping" => HasQueryOption("GroupBy") && (typedSource ??= CanQuery()),
                "LiveFiltering" => (SearchFilters() || HasQueryOption("Filter") || HasColumnFilters()) &&
                    (typedSource ??= CanQuery()),
                "SearchMode" => query.SupportsGrid39 &&
                    (owner.Attribute("Search") ?? owner.Attribute(tx + "Items.Search")) is { } search && CanQuery(search),
                "FilterHeaders" => query.SupportsGrid38 && (typedSource ??= CanQuery()),
                "DeferFilterRefresh" => query.SupportsGrid38 &&
                    (SearchFilters() || HasColumnFilters()) && (typedSource ??= CanQuery()),
                "SortBy" => !HasColumnOption("Sort") && (typedSource ??= CanQuery()),
                "SearchMembers" => !HasColumnOption("Searchable") && (typedSource ??= CanQuery()),
                "Search" or "GroupBy" or "Filter" =>
                    typedSource ??= CanQuery(),
                "Phase" => context.Document.IsClassBacked && owner.Attribute("Source") is { } source &&
                    WpfNativeMarkupRewriter.TryImagePhasePath(source.Value, context, out _),
                "Loading" => context.Document.IsClassBacked,
                "LoadingText" => context.Document.IsClassBacked &&
                    (owner.Attribute("Loading") is not null || owner.Attribute(tx + "Items.Loading") is not null),
                "DetailOf" => context.Document.IsClassBacked && owner.Attribute("Content") is null &&
                    owner.Attribute("ContentTemplate") is null && owner.Attribute("ContentTemplateSelector") is null &&
                    !owner.Ancestors().Any(e => e.Name.LocalName is "DataTemplate" or "ControlTemplate" or "Style" or "ResourceDictionary"),
                "EmptyText" when control == "ContentControl" => context.Document.IsClassBacked &&
                    (owner.Attribute("DetailOf") is not null || owner.Attribute(tx + "ContentControl.DetailOf") is not null),
                "EmptyText" => context.Document.IsClassBacked && owner.Attribute(tx + "Items.EmptyTemplate") is null,
                "InheritDataContext" => owner.Attribute("DataContext") is null &&
                    !owner.Elements().Any(child => child.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal)),
                "ShowValidation" when control == "DataGrid" => context.Document.IsClassBacked,
                "Label" or "Required" or "ShowValidation" => owner.Parent is not null && context.Document.IsClassBacked &&
                    owner.Attribute(XName.Get("Key", WpfXmlNamespaces.Xaml)) is null,
                "FocusFirstError" or "LabelPosition" or "Shortcut" or "ShowBusy" or "Placeholder" or "SelectAllOnFocus" or "Submit" or "ClearButton" or "AutoToolTip" or
                    "Searchable" or "Selectable" or "RememberPlacement" or "RememberLayout" or "CoalesceWheel" or
                    "AutoScroll" or "ScrollToSelection" or "DoubleClick" or "RowDoubleClick" => context.Document.IsClassBacked,
                _ => true
            };
            if (available) members.Add(name);
        }
    }

    // List Members also runs immediately after '(', ',' or '{tx:Loc ' before the user has
    // finished the expression. Complete delimiters only in the probe copy.
    private static string CloseIncompleteCall(string source, int start, string marker, bool implicitExtensions)
    {
        var end = start + marker.Length;
        while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        if (end == source.Length || source[end] is not ('}' or '"' or '\'' or '&')) return source;
        var open = source.LastIndexOf('{', Math.Max(0, start - 1));
        if (open < 0 || open >= start) return source;
        var head = source.Substring(open + 1, start - open - 1);
        // A preceding, closed {Handler ...} belongs to a different attribute.
        // Appending its brace to a later DisplayMemberPath corrupts the probe.
        if (head.IndexOf('}') >= 0) return source;
        var space = head.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0) return source;
        var name = head.Substring(0, space);
        // Also probe an unfinished #Name.Path when the editor has only paired the XML quotes.
        if (source[end] is '"' or '\'' && IsOuterAttributeQuote(source, open, source[end]) &&
            (name.EndsWith(":Bind", StringComparison.Ordinal) || implicitExtensions && name == "Bind") &&
            head.IndexOf('#') >= 0 && WpfCompiledBinding.HasElementShorthand("{" + head + marker + "}"))
            return source.Insert(end, "}");
        var isCall = name.EndsWith(":Call", StringComparison.Ordinal) || (implicitExtensions && name == "Call");
        var isLoc = name.EndsWith(":Loc", StringComparison.Ordinal) || (implicitExtensions && name == "Loc");
        var isHandler = name.EndsWith(":Handler", StringComparison.Ordinal) || (implicitExtensions && name == "Handler");
        if (!isCall && !isLoc && !isHandler) return source;
        var suffix = "";
        if (isCall)
        {
            var expression = head.Substring(space) + marker;
            if (SyntaxFactory.ParseExpression(expression) is InvocationExpressionSyntax { ArgumentList.CloseParenToken.IsMissing: true })
                suffix = ")";
        }
        else if (System.Net.WebUtility.HtmlDecode(head).TrimEnd() is { Length: > 0 } before &&
                 before[before.Length - 1] is '\'' or '"')
        {
            // Decode only to recognize the argument's delimiter. Keep offsets in the
            // original XML and leave the outer attribute quote in place.
            var quote = before[before.Length - 1];
            if (source[end] == '&')
            {
                var semi = source.IndexOf(';', end);
                if (semi < 0 || System.Net.WebUtility.HtmlDecode(source.Substring(end, semi - end + 1)) != quote.ToString())
                    return source;
                end = semi + 1;
            }
            else if (source[end] == quote && !IsOuterAttributeQuote(source, open, quote))
                end++;
            else
                suffix = quote == '"' ? "&quot;" : "&apos;";
            while (end < source.Length && char.IsWhiteSpace(source[end])) end++;
        }
        if (end >= source.Length || source[end] is not ('}' or '"' or '\'')) return source;
        if (source[end] != '}') suffix += "}";
        return suffix.Length == 0 ? source : source.Insert(end, suffix);

        static bool IsOuterAttributeQuote(string text, int openIndex, char q)
        {
            var i = openIndex - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            return i >= 0 && text[i] == q;
        }
    }
}
