using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Context-aware completions and Quick Info for Typed XAML 3.6 elements and directives.</summary>
internal static class WpfTypedXamlSyntaxCompletion
{
    private sealed class OpenElement
    {
        internal OpenElement(string? prefix, string localName, string? xmlNamespace,
            IReadOnlyDictionary<string, string> namespaces)
        {
            Prefix = prefix;
            LocalName = localName;
            XmlNamespace = xmlNamespace;
            Namespaces = namespaces;
        }

        internal string? Prefix { get; }
        internal string LocalName { get; }
        internal string? XmlNamespace { get; }
        internal IReadOnlyDictionary<string, string> Namespaces { get; }
        private HashSet<string>? typedChildren;
        internal bool IsTyped => XmlNamespace is not null && WpfXmlNamespaces.IsTypedXaml(XmlNamespace);
        internal bool IsWpf => XmlNamespace == WpfXmlNamespaces.Presentation;
        internal bool HasUniqueBranches =>
            IsTyped && LocalName is "Match" or "Switch" or "Match.Cases" or "If" or "For" or "Await" ||
            IsWpf && LocalName == "ContentControl";
        internal bool AfterDefault { get; private set; }
        internal bool BeforeCase { get; private set; }
        internal bool HasChild(string name) => typedChildren?.Contains(name) == true;

        internal void RecordChild(string name, bool preceding)
        {
            if (!HasUniqueBranches) return;
            (typedChildren ??= new(StringComparer.Ordinal)).Add(name);
            AfterDefault |= preceding && name == "Default";
            BeforeCase |= !preceding && name == "Case";
        }
    }

    private sealed class TagInfo
    {
        internal bool IsClosing { get; set; }
        internal int NameStart { get; set; }
        internal int NameEnd { get; set; }
        internal string? Prefix { get; set; }
        internal string LocalName { get; set; } = string.Empty;
        internal Dictionary<string, string> Namespaces { get; } = new(StringComparer.Ordinal);
        internal List<(string? Prefix, string LocalName, int NameStart, int NameEnd, string? Value)> Attributes { get; } = new();
    }

    internal static WpfBindingMemberCompletion? TryComplete(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        bool namespaceOnly,
        int caret,
        CancellationToken cancellationToken,
        bool supportsEditor38 = true,
        bool supportsGrid39 = true,
        bool supportsEditor39 = true,
        bool supportsEditor310 = true,
        bool supportsEditor311 = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = input.Text;
        if (!MayBeSyntaxCompletion(text, caret)) return null;

        var globalPrefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        var (stack, currentTag) = ScanToOffset(text, caret, globalPrefixes, inclusiveEnd: true, cancellationToken);
        if (currentTag is null || currentTag.IsClosing) return null;

        var namespaces = MergeNamespaces(globalPrefixes, stack, currentTag.Namespaces);
        bool IsTypedPrefix(string? prefix) =>
            !string.IsNullOrEmpty(prefix) &&
            namespaces.TryGetValue(prefix!, out var ns) &&
            WpfXmlNamespaces.IsTypedXaml(ns);

        // Case 1: Element tag name completion: <tx:| or <tx:Ma|
        if (caret >= currentTag.NameStart && caret <= currentTag.NameEnd)
        {
            var colon = text.IndexOf(':', currentTag.NameStart, currentTag.NameEnd - currentTag.NameStart);
            if (colon <= currentTag.NameStart || caret <= colon || currentTag.LocalName.Contains(":")) return null;
            var xmlPrefix = text.Substring(currentTag.NameStart, colon - currentTag.NameStart);
            var localStart = colon + 1;
            var localEnd = currentTag.NameEnd;
            var filter = text.Substring(localStart, caret - localStart);
            var parent = stack.Count > 0 ? stack[stack.Count - 1] : null;
            if (!IsTypedPrefix(xmlPrefix))
            {
                if (!supportsEditor39 || parent is not { IsWpf: true } ||
                    !parent.LocalName.EndsWith(".Command", StringComparison.Ordinal) ||
                    !"GuardedCommand".StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
                    !HasGuardedCommand(xmlPrefix, namespaces, compilation)) return null;
                var owner = parent.LocalName.Substring(0, parent.LocalName.Length - ".Command".Length);
                return WpfKnownTypeResolver.TryResolveControl("System.Windows.Controls", owner, compilation, out var control) &&
                    control is not null && TypeMemberFinder.FindProperty(control, "Command") is { SetMethod.DeclaredAccessibility: Accessibility.Public } command &&
                    SymbolEqualityComparer.Default.Equals(command.Type, compilation.GetTypeByMetadataName("System.Windows.Input.ICommand"))
                    ? new WpfBindingMemberCompletion(TextSpan.FromBounds(localStart, localEnd), ImmutableArray.Create("GuardedCommand"))
                    : null;
            }
            var candidates = GetElementCandidates(parent, stack.Count >= 2 ? stack[stack.Count - 2] : null, namespaceOnly, supportsEditor311);
            var matches = candidates
                .Where(name => name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToImmutableArray();
            return matches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localStart, localEnd), matches);
        }

        // Case 2 & 3: Attribute name completion inside the start tag (outside attribute quotes).
        if (!TryGetAttributeTokenAtCaret(text, currentTag, caret, out var attrPrefix, out var localAttrStart, out var localAttrEnd))
            return null;

        var attrFilter = text.Substring(localAttrStart, caret - localAttrStart);
        // GridPaste is an optional Controls attachment. Leave other WPF members to the XAML editor.
        const string paste = "GridPaste.";
        if (supportsGrid39 && attrPrefix is not null && attrFilter.StartsWith(paste, StringComparison.Ordinal) &&
            "GridPaste.FillDown".StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase))
        {
            bool Controls(string? prefix) => prefix is not null && namespaces.TryGetValue(prefix, out var ns) &&
                ns == WpfNativeImplicitProperties.ControlsNamespace;
            if (!Controls(attrPrefix) || currentTag.LocalName != "DataGrid" ||
                !namespaces.TryGetValue(currentTag.Prefix ?? "", out var host) || host != WpfXmlNamespaces.Presentation ||
                supportsEditor310 && currentTag.Attributes.Any(a => a.LocalName == "ItemsSource" ||
                    a.LocalName == "Paging.Enabled" && Controls(a.Prefix)) ||
                !currentTag.Attributes.Any(a => a.LocalName == "GridPaste.Handler" && Controls(a.Prefix)) ||
                currentTag.Attributes.Any(a => a.LocalName == "GridPaste.FillDown" && Controls(a.Prefix) &&
                    (caret < a.NameStart || caret > a.NameEnd)) || !SupportsFillDown(compilation)) return null;
            return new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart + paste.Length, localAttrEnd),
                ImmutableArray.Create("FillDown"));
        }
        var existingAttrs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attr in currentTag.Attributes)
        {
            if (attr.NameStart <= caret && caret <= attr.NameEnd) continue;
            // A project may use a different alias for Typed XAML and bind "tx" to another URI.
            if (attrPrefix is null ? attr.Prefix is null : IsTypedPrefix(attr.Prefix))
                existingAttrs.Add(attr.LocalName);
        }

        // Case 2: Prefixed directives on a root or a generic child control.
        if (attrPrefix is not null)
        {
            if (!IsTypedPrefix(attrPrefix)) return null;
            if (stack.Count != 0)
            {
                const string directive = "TypeArguments";
                return supportsEditor310 && !namespaceOnly && !existingAttrs.Contains(directive) &&
                    directive.StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase) &&
                    namespaces.TryGetValue(currentTag.Prefix ?? "", out var controlNamespace) &&
                    controlNamespace != WpfXmlNamespaces.Presentation &&
                    WpfGenericTypeCompletion.HasGenericControl(controlNamespace, currentTag.LocalName, compilation)
                    ? new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart, localAttrEnd), ImmutableArray.Create(directive))
                    : null;
            }
            var rootAttrs = new List<string>();
            if (!existingAttrs.Contains("LocSource"))
                rootAttrs.Add("LocSource");
            if (IsResourceDictionary(currentTag, namespaces) && !existingAttrs.Contains("ThemeGroup"))
                rootAttrs.Add("ThemeGroup");

            var rootMatches = rootAttrs
                .Where(name => name.StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToImmutableArray();
            return rootMatches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart, localAttrEnd), rootMatches);
        }

        // Case 3: Unprefixed attributes on Typed XAML control-flow elements (tx:Match, tx:When in tx:Match, tx:Case, tx:Default, tx:Switch).
        if (!IsTypedPrefix(currentTag.Prefix) || stack.Count == 0) return null;
        var parentElement = stack[stack.Count - 1];
        IEnumerable<string>? elementAttrs = currentTag.LocalName switch
        {
            "Switch" when !namespaceOnly && supportsEditor38 => new[] { "Value", "Exhaustive" },
            "Match" or "Switch" when !namespaceOnly => new[] { "Value" },
            "When" when !namespaceOnly && parentElement is { IsTyped: true, LocalName: "Match" } => new[] { "Type" },
            "Case" when !namespaceOnly && parentElement is { IsTyped: true, LocalName: "Switch" } => new[] { "Is" },
            "Case" when parentElement is { IsTyped: true, LocalName: "Match.Cases" } => new[] { "When", "Template" },
            "Default" when parentElement is { IsTyped: true, LocalName: "Match.Cases" } => new[] { "Template" },
            _ => null
        };
        if (elementAttrs is null) return null;

        var attrMatches = elementAttrs
            .Where(name => !existingAttrs.Contains(name) && name.StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToImmutableArray();
        return attrMatches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart, localAttrEnd), attrMatches);
    }

    private static bool HasGuardedCommand(string? prefix, IReadOnlyDictionary<string, string> namespaces, Compilation compilation) =>
        prefix is not null && namespaces.TryGetValue(prefix, out var ns) && ns == WpfNativeImplicitProperties.ControlsNamespace &&
        compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.GuardedCommand")?.ContainingAssembly.Name == "TypedXaml.Wpf.Controls";

    // The project may have upgraded the compiler before the Controls package.
    internal static bool SupportsPagingMember(Compilation compilation, string name)
    {
        if (name is not ("Enabled" or "Search" or "Find") ||
            compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.Paging") is not
                { ContainingAssembly.Name: "TypedXaml.Wpf.Controls", DeclaredAccessibility: Accessibility.Public, IsStatic: true } paging ||
            compilation.GetTypeByMetadataName("System.Windows.Controls.DataGrid") is not
                { ContainingAssembly.Name: "PresentationFramework" } grid ||
            compilation.GetTypeByMetadataName("System.Windows.DependencyProperty") is not { } property)
            return false;
        var value = name == "Enabled" ? SpecialType.System_Boolean : SpecialType.System_String;
        bool Accessor(IMethodSymbol method, int parameters) =>
            method is { IsStatic: true, DeclaredAccessibility: Accessibility.Public, Arity: 0 } &&
            method.Parameters.Length == parameters && method.Parameters.All(p => p.RefKind == RefKind.None) &&
            SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, grid);
        return paging.GetMembers(name + "Property").OfType<IFieldSymbol>().Any(field =>
                field is { IsStatic: true, IsReadOnly: true, DeclaredAccessibility: Accessibility.Public } &&
                SymbolEqualityComparer.Default.Equals(field.Type, property)) &&
            paging.GetMembers("Set" + name).OfType<IMethodSymbol>().Any(setter =>
                Accessor(setter, 2) && setter.ReturnsVoid && setter.Parameters[1].Type.SpecialType == value) &&
            paging.GetMembers("Get" + name).OfType<IMethodSymbol>().Any(getter =>
                Accessor(getter, 1) && getter.ReturnType.SpecialType == value);
    }

    internal static bool SupportsFillDown(Compilation compilation) =>
        compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.GridPaste") is
            { ContainingAssembly.Name: "TypedXaml.Wpf.Controls" } paste &&
        paste.GetMembers("SetFillDown").OfType<IMethodSymbol>().Any(method =>
            method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Parameters.Length == 2 &&
            method.Parameters[1].Type.SpecialType == SpecialType.System_Boolean &&
            SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type,
                compilation.GetTypeByMetadataName("System.Windows.Controls.DataGrid")));

    // Avoid walking the entire XAML buffer for ordinary property-name completion.
    internal static bool MayBeSyntaxCompletion(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length) return false;
        var start = caret;
        while (start > 0 && IsXmlNameChar(text[start - 1])) start--;
        if (text.IndexOf(':', start, caret - start) >= 0) return true;
        if (start == 0 || !char.IsWhiteSpace(text[start - 1])) return false;
        var lt = text.LastIndexOf('<', start - 1);
        if (lt < 0) return false;
        var end = lt + 1;
        while (end < start && IsXmlNameChar(text[end])) end++;
        var colon = text.IndexOf(':', lt + 1, end - lt - 1);
        return colon > lt + 1 && text.Substring(colon + 1, end - colon - 1) is
            "Match" or "Switch" or "When" or "Case" or "Default";
    }

    internal static (TextSpan Span, string Content)? TryHover(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        int position,
        CancellationToken cancellationToken,
        bool supportsEditor38 = true,
        bool supportsEditor39 = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = input.Text;
        if (position < 0 || position >= text.Length || !IsXmlNameChar(text[position])) return null;
        var tagStart = text.LastIndexOf('<', position) + 1;
        if (tagStart == 0 || !MayBeSyntaxHover(text.Substring(tagStart, Math.Min(text.Length - tagStart,
                position - tagStart + 128)), position - tagStart))
            return null;

        var globalPrefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        var (stack, currentTag) = ScanToOffset(text, position, globalPrefixes, inclusiveEnd: false, cancellationToken);
        if (currentTag is null) return null;

        var namespaces = MergeNamespaces(globalPrefixes, stack, currentTag.Namespaces);
        bool IsTypedPrefix(string? prefix) =>
            !string.IsNullOrEmpty(prefix) &&
            namespaces.TryGetValue(prefix!, out var ns) &&
            WpfXmlNamespaces.IsTypedXaml(ns);

        var parent = stack.Count > 0 ? stack[stack.Count - 1] : null;
        if (currentTag.IsClosing && parent is not null &&
            string.Equals(parent.LocalName, currentTag.LocalName, StringComparison.Ordinal) &&
            string.Equals(parent.Prefix, currentTag.Prefix, StringComparison.Ordinal))
        {
            parent = stack.Count >= 2 ? stack[stack.Count - 2] : null;
        }

        if (supportsEditor39 && currentTag.LocalName == "GuardedCommand" &&
            position >= currentTag.NameStart && position < currentTag.NameEnd &&
            HasGuardedCommand(currentTag.Prefix, namespaces, compilation))
            return (TextSpan.FromBounds(currentTag.NameStart, currentTag.NameEnd),
                currentTag.Prefix + ":GuardedCommand" + Environment.NewLine + DescribeMember("GuardedCommand"));

        // Hovering element tag name: <tx:Match>, <tx:Case>, <tx:Default>, <tx:When> (inside tx:Match), <tx:Match.Cases>
        if (position >= currentTag.NameStart && position < currentTag.NameEnd && IsTypedPrefix(currentTag.Prefix))
        {
            var span = TextSpan.FromBounds(currentTag.NameStart, currentTag.NameEnd);
            var description = DescribeElement(currentTag.LocalName, parent);
            if (description is not null)
                return (span, "tx:" + currentTag.LocalName + Environment.NewLine + description);
            return null;
        }

        if (currentTag.IsClosing) return null;

        // Hovering an attribute name on the tag.
        foreach (var attr in currentTag.Attributes)
        {
            if (position < attr.NameStart || position >= attr.NameEnd) continue;
            var span = TextSpan.FromBounds(attr.NameStart, attr.NameEnd);

            // Root directives: tx:ThemeGroup, tx:LocSource
            if (IsTypedPrefix(attr.Prefix) && stack.Count == 0)
            {
                if (attr.LocalName == "ThemeGroup" && IsResourceDictionary(currentTag, namespaces))
                {
                    var groupName = attr.Value?.Trim();
                    var detail = "tx:ThemeGroup" + Environment.NewLine +
                        "Groups peer ResourceDictionaries for compile-time theme parity checking (TX0242) across resource keys and value types.";
                    if (!string.IsNullOrEmpty(groupName))
                        detail += Environment.NewLine + $"Theme group: {groupName}.";
                    return (span, detail);
                }
                if (attr.LocalName == "LocSource")
                {
                    var detail = "tx:LocSource" + Environment.NewLine +
                        "Declares the static resource class for compile-time {tx:Loc} / {Loc} localization (TX0243).";
                    if (TryDescribeLocSource(input, compilation, options, out var resolvedSummary))
                        detail += Environment.NewLine + resolvedSummary;
                    return (span, detail);
                }
            }

            // Unprefixed attributes on Typed XAML 3.6 elements.
            if (attr.Prefix is null && IsTypedPrefix(currentTag.Prefix))
            {
                var content = (currentTag.LocalName, attr.LocalName) switch
                {
                    ("Match", "Value") => "tx:Match.Value" + Environment.NewLine +
                        "Typed binding whose runtime value type is matched against tx:When branches.",
                    ("Switch", "Value") => "tx:Switch.Value" + Environment.NewLine +
                        "Typed binding whose value is compared with each tx:Case Is attribute.",
                    ("Switch", "Exhaustive") when supportsEditor38 => "tx:Switch.Exhaustive" + Environment.NewLine +
                        "Set True to warn about missing named enum values, even with a Default branch (TX0245).",
                    ("When", "Type") when parent is { IsTyped: true, LocalName: "Match" } => "tx:When.Type" + Environment.NewLine +
                        "CLR type to match against tx:Match Value. Narrows DataContext inside this branch.",
                    ("Case", "Is") when parent is { IsTyped: true, LocalName: "Switch" } => "tx:Case.Is" + Environment.NewLine +
                        "Literal or enum member value matched against tx:Switch Value.",
                    ("Case", "When") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Case.When" + Environment.NewLine +
                        "Boolean expression evaluated to decide whether this tx:Case branch is active.",
                    ("Case", "Template") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Case.Template" + Environment.NewLine +
                        "DataTemplate resource applied when this tx:Case branch matches.",
                    ("Default", "Template") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Default.Template" + Environment.NewLine +
                        "Fallback DataTemplate resource applied when no tx:Case branch matches.",
                    _ => null
                };
                if (content is not null)
                    return (span, content);
            }
            return null;
        }

        return null;
    }

    /// <summary>Fast syntactic check for Quick Info to avoid semantic work on ordinary WPF tags.</summary>
    internal static bool MayBeSyntaxHover(string tagText, int relativePosition)
    {
        if (relativePosition < 0 || relativePosition >= tagText.Length || !IsXmlNameChar(tagText[relativePosition])) return false;
        var start = relativePosition;
        var end = relativePosition + 1;
        while (start > 0 && IsXmlNameChar(tagText[start - 1])) start--;
        while (end < tagText.Length && IsXmlNameChar(tagText[end])) end++;
        if (end <= start) return false;

        var token = tagText.Substring(start, end - start);
        var colon = token.IndexOf(':');
        var local = colon < 0 ? token : token.Substring(colon + 1);

        // Element name right after '<' or '</'
        if (start == 0 || (start == 1 && tagText[0] == '/'))
            return colon > 0 && local is "Match" or "Match.Cases" or "Switch" or "When" or "Case" or "Default" or "GuardedCommand";

        // Attribute name followed by '='
        if (!char.IsWhiteSpace(tagText[start - 1])) return false;
        var eq = end;
        while (eq < tagText.Length && char.IsWhiteSpace(tagText[eq])) eq++;
        if (eq >= tagText.Length || tagText[eq] != '=') return false;

        if (colon > 0)
            return local is "ThemeGroup" or "LocSource" or "TypeArguments";

        // Unprefixed attribute on a prefixed control-flow tag
        var tagEnd = 0;
        while (tagEnd < tagText.Length && IsXmlNameChar(tagText[tagEnd])) tagEnd++;
        var tagColon = tagText.IndexOf(':', 0, tagEnd);
        if (tagColon <= 0) return false;
        var tagLocal = tagText.Substring(tagColon + 1, tagEnd - tagColon - 1);
        return (tagLocal, local) is ("Match" or "Switch", "Value") or ("Switch", "Exhaustive") or ("When", "Type") or
            ("Case", "Is" or "When" or "Template") or ("Default", "Template");
    }

    internal static string? DescribeMember(string name) => name switch
    {
        "Paging.Enabled" => "Route sorting, search and find through the PagedRows provider. Keep the grid read-only and virtualized.",
        "Paging.Search" => "Change the provider query and reload matching rows. Requires Paging.Enabled.",
        "Paging.Find" => "Reveal a provider match without changing the current query or selection. Requires Paging.Enabled.",
        "FillDown" => "Enable Ctrl+D with GridPaste.Handler. Select a rectangle of at least two rows to fill the rows below with the top row's typed values in one operation.",
        "GuardedCommand" => "Ask Form.TryLeaveAsync before running Command. Bind Form by ElementName and set ConfirmDiscard on the form to prompt for unsaved changes. Command receives the original CommandParameter.",
        "Match" => "Dispatches on the runtime type of Value across tx:When branches and an optional tx:Default fallback.",
        "Match.Cases" => "Selects a ContentTemplate on a ContentControl using predicate tx:Case branches and an optional tx:Default fallback.",
        "When" => "Branch matching a runtime type inside tx:Match (or a trigger state inside tx:Style / tx:Template).",
        "Case" => "Branch matching a value inside tx:Switch (Is) or a predicate inside tx:Match.Cases (When / Template).",
        "Default" => "Fallback branch rendered when no tx:When or tx:Case branch matches.",
        "ThemeGroup" => "Groups peer ResourceDictionaries for compile-time theme parity checking (TX0242).",
        "LocSource" => "Declares the static resource class for compile-time {tx:Loc} / {Loc} localization (TX0243).",
        "TypeArguments" => "Close a generic control with a type such as local:Supplier. Auto infers one type from a typed ItemsSource or Options binding.",
        "Switch" => "Dispatches on a typed enum or literal Value across tx:Case branches and an optional tx:Default fallback.",
        "Exhaustive" => "Warn about missing named enum values in this tx:Switch (TX0245).",
        "Value" => "Typed binding evaluated by this control-flow element.",
        "Type" => "CLR type matched by this tx:When branch; narrows DataContext inside the branch.",
        "Is" => "Literal or enum member value matched by this tx:Case branch.",
        _ => null
    };

    private static string? DescribeElement(string localName, OpenElement? parent) => localName switch
    {
        "Match" => "Dispatches on the runtime type of Value across tx:When Type=\"...\" branches and an optional tx:Default fallback, narrowing DataContext inside each branch.",
        "Switch" => DescribeMember("Switch"),
        "Match.Cases" when parent is { IsWpf: true, LocalName: "ContentControl" } => DescribeMember("Match.Cases"),
        "When" when parent is { IsTyped: true, LocalName: "Match" } =>
            "Type-match branch inside tx:Match. Renders its child when Value matches Type, narrowing DataContext to that type.",
        "Case" when parent is { IsTyped: true, LocalName: "Switch" } =>
            "Value branch inside tx:Switch. Renders its child when Value equals Is.",
        "Case" when parent is { IsTyped: true, LocalName: "Match.Cases" } =>
            "Predicate branch inside tx:Match.Cases. Applies Template when the Boolean When expression is true.",
        "Default" when parent is { IsTyped: true, LocalName: "Match" } =>
            "Fallback branch inside tx:Match rendered when no tx:When branch matches the runtime type.",
        "Default" when parent is { IsTyped: true, LocalName: "Switch" } =>
            "Fallback branch inside tx:Switch rendered when no tx:Case branch matches Value.",
        "Default" when parent is { IsTyped: true, LocalName: "Match.Cases" } =>
            "Fallback branch inside tx:Match.Cases used when no tx:Case predicate matches.",
        _ => null
    };

    private static bool IsResourceDictionary(TagInfo tag, IReadOnlyDictionary<string, string> namespaces) =>
        tag.LocalName == "ResourceDictionary" && namespaces.TryGetValue(tag.Prefix ?? "", out var ns) &&
        ns == WpfXmlNamespaces.Presentation;

    private static IEnumerable<string> GetElementCandidates(OpenElement? parent, OpenElement? grandParent, bool namespaceOnly, bool supportsEditor311)
    {
        if (parent is null) return Array.Empty<string>();
        if (parent.IsTyped)
        {
            switch (parent.LocalName)
            {
                case "Match" when !namespaceOnly:
                    return parent.HasChild("Default")
                        ? new[] { "When" }
                        : new[] { "When", "Default" };
                case "Match.Cases" when grandParent is not { IsWpf: true, LocalName: "ContentControl" } ||
                    parent.AfterDefault:
                    return Array.Empty<string>();
                case "Match.Cases" when parent.BeforeCase:
                    return new[] { "Case" };
                case "Match.Cases":
                case "Switch" when !namespaceOnly:
                    return parent.HasChild("Default")
                        ? new[] { "Case" }
                        : new[] { "Case", "Default" };
                case "If" when !namespaceOnly:
                    return parent.HasChild("Else")
                        ? new[] { "Await", "For", "If", "Match", "Switch" }
                        : new[] { "Await", "Else", "For", "If", "Match", "Switch" };
                case "For" when !namespaceOnly:
                    return parent.HasChild("Empty")
                        ? new[] { "Await", "For", "If", "Match", "Switch" }
                        : new[] { "Await", "Empty", "For", "If", "Match", "Switch" };
                case "Await" when !namespaceOnly:
                    return new[] { "Canceled", "Error", "Loaded", "Loading" }
                        .Where(name => (name != "Canceled" || supportsEditor311) && !parent.HasChild(name));
                case "Style":
                    return new[] { "When" };
                case "Template":
                    return namespaceOnly ? new[] { "When" } : new[] { "Await", "For", "If", "Match", "Switch", "When" };
                case "When" when grandParent is { IsTyped: true, LocalName: "Template" }:
                    return new[] { "Set" };
                case "Set":
                case "When" when grandParent is { IsTyped: true, LocalName: "Style" }:
                case "Case" or "Default" when grandParent is { IsTyped: true, LocalName: "Match.Cases" }:
                    return Array.Empty<string>();
            }
        }

        if (parent is { IsWpf: true, LocalName: "ResourceDictionary" } ||
            parent.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
            return new[] { "Style", "Template" };

        if (parent is { IsWpf: true, LocalName: "DataGrid" or "DataGrid.Columns" })
            return new[] { "Column" };

        if (parent is { IsWpf: true, LocalName: "ContentControl" })
        {
            if (parent.HasChild("Match.Cases")) return Array.Empty<string>();
            return namespaceOnly ? new[] { "Match.Cases" } : new[] { "Await", "For", "If", "Match", "Match.Cases", "Switch" };
        }

        return namespaceOnly ? Array.Empty<string>() : new[] { "Await", "For", "If", "Match", "Switch" };
    }

    private static bool TryDescribeLocSource(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        out string summary)
    {
        summary = string.Empty;
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, settings.GlobalXmlnsPrefixes) is not { } xml)
            return false;
        var parsed = profile.CreateNativeParser(compilation, options, settings).Parse(input);
        if (parsed.Document is not { IsValid: true } document) return false;
        var context = new BindingContext(document, compilation,
            XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode,
            options.CSharpExpressionsEnabled, options.ImplicitCSharpExpressionsEnabled)
            .WithXmlNamespaces(document.RootObject.XmlNamespaces);
        if (WpfNativeLocalization.TryResolveSourceType(xml.Root, context) is not { } sourceType)
            return false;

        var keyCount = WpfNativeLocalization.EnumeratePublicStaticStringProperties(sourceType, compilation).Count();
        summary = $"Resolved source: {sourceType.ToDisplayString()} ({keyCount} {(keyCount == 1 ? "key" : "keys")}).";
        return true;
    }

    private static bool TryGetAttributeTokenAtCaret(
        string text,
        TagInfo tag,
        int caret,
        out string? prefix,
        out int localStart,
        out int localEnd)
    {
        prefix = null;
        localStart = caret;
        localEnd = caret;
        if (caret <= tag.NameEnd) return false;

        // Ensure caret is not inside a quoted attribute value.
        var quote = '\0';
        for (var i = tag.NameEnd; i < caret; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
        }
        if (quote != '\0') return false;

        var start = caret;
        var end = caret;
        while (start > tag.NameEnd && IsXmlNameChar(text[start - 1])) start--;
        while (end < text.Length && IsXmlNameChar(text[end])) end++;
        if (start == tag.NameEnd || !char.IsWhiteSpace(text[start - 1])) return false;
        var previous = start - 1;
        while (previous > tag.NameEnd && char.IsWhiteSpace(text[previous])) previous--;
        if (text[previous] == '=') return false;

        var colon = text.IndexOf(':', start, end - start);
        if (colon >= 0)
        {
            if (colon == start || caret <= colon || text.IndexOf(':', colon + 1, end - colon - 1) >= 0) return false;
            prefix = text.Substring(start, colon - start);
            localStart = colon + 1;
            localEnd = end;
            return true;
        }

        localStart = start;
        localEnd = end;
        return true;
    }

    private static (List<OpenElement> Stack, TagInfo? CurrentTag) ScanToOffset(
        string text,
        int targetOffset,
        IReadOnlyDictionary<string, string> globalPrefixes,
        bool inclusiveEnd,
        CancellationToken cancellationToken)
    {
        var stack = new List<OpenElement>();
        TagInfo? selectedTag = null;
        List<OpenElement>? ancestors = null;
        var i = 0;
        var len = text.Length;
        var activeStart = targetOffset > 0 ? text.LastIndexOf('<', targetOffset - 1) : 0;
        while (i < len)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lt = text.IndexOf('<', i);
            if (lt < 0 || selectedTag is null && lt > targetOffset)
                break;

            if (TrySkipMarkupTrivia(text, lt, out var afterTrivia))
            {
                i = afterTrivia;
                if (selectedTag is null && targetOffset < i) break;
                continue;
            }

            var tag = ParseTag(text, lt, lt == activeStart, out var tagEnd, out var selfClosing);
            if (tag is null)
            {
                i = lt + 1;
                continue;
            }

            // If targetOffset falls inside this tag (before its '>' or before the next '<' for an incomplete tag)
            var endedAtNextTag = tagEnd < len && text[tagEnd] == '<';
            if (selectedTag is null && (targetOffset < tagEnd || targetOffset == tagEnd && (!endedAtNextTag || inclusiveEnd)))
            {
                if (!inclusiveEnd || tag.IsClosing || targetOffset > tag.NameEnd ||
                    stack.Count == 0 || !stack[stack.Count - 1].HasUniqueBranches)
                    return (stack, tag);
                // The cursor may precede an existing singleton branch. Keep the active
                // scope and read to the parent's closing tag to see later siblings too.
                selectedTag = tag;
                ancestors = new List<OpenElement>(stack);
                if (endedAtNextTag || !selfClosing && !HasClosingTagBeforeParentClose(text, tagEnd + 1, tag, stack, cancellationToken))
                    selfClosing = true;
            }

            if (tag.IsClosing)
            {
                for (var idx = stack.Count - 1; idx >= 0; idx--)
                {
                    if (string.Equals(stack[idx].LocalName, tag.LocalName, StringComparison.Ordinal) &&
                        string.Equals(stack[idx].Prefix, tag.Prefix, StringComparison.Ordinal))
                    {
                        stack.RemoveRange(idx, stack.Count - idx);
                        break;
                    }
                }
                if (ancestors is not null && stack.Count < ancestors.Count) break;
            }
            else
            {
                var merged = MergeNamespaces(globalPrefixes, stack, tag.Namespaces);
                merged.TryGetValue(tag.Prefix ?? string.Empty, out var ns);

                if (stack.Count > 0 && tag != selectedTag && WpfXmlNamespaces.IsTypedXaml(ns))
                    stack[stack.Count - 1].RecordChild(tag.LocalName, preceding: selectedTag is null);

                if (!selfClosing)
                    stack.Add(new OpenElement(tag.Prefix, tag.LocalName, ns, merged));
            }

            i = tagEnd < len && text[tagEnd] == '>' ? tagEnd + 1 : Math.Max(lt + 1, tagEnd);
        }

        return (ancestors ?? stack, selectedTag);
    }

    private static bool TrySkipMarkupTrivia(string text, int lt, out int nextOffset)
    {
        var len = text.Length;
        if (lt + 3 < len && text[lt + 1] == '!' && text[lt + 2] == '-' && text[lt + 3] == '-')
        {
            var closeComment = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
            nextOffset = closeComment < 0 ? len : closeComment + 3;
            return true;
        }

        if (lt + 1 < len && text[lt + 1] == '?')
        {
            var closePi = text.IndexOf("?>", lt + 2, StringComparison.Ordinal);
            nextOffset = closePi < 0 ? len : closePi + 2;
            return true;
        }

        if (lt + 8 < len && string.CompareOrdinal(text, lt, "<![CDATA[", 0, 9) == 0)
        {
            var closeCdata = text.IndexOf("]]>", lt + 9, StringComparison.Ordinal);
            nextOffset = closeCdata < 0 ? len : closeCdata + 3;
            return true;
        }

        nextOffset = lt;
        return false;
    }

    private static bool HasClosingTagBeforeParentClose(
        string text,
        int startOffset,
        TagInfo selectedTag,
        List<OpenElement> ancestors,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(selectedTag.LocalName))
            return false;

        var parentIndex = ancestors.Count - 1;
        var selectedIndex = ancestors.Count;
        var parent = ancestors[parentIndex];
        var sameAsParent =
            string.Equals(selectedTag.LocalName, parent.LocalName, StringComparison.Ordinal) &&
            string.Equals(selectedTag.Prefix, parent.Prefix, StringComparison.Ordinal);
        var open = new List<(string? Prefix, string LocalName)>(ancestors.Count + 1);
        for (var idx = 0; idx < ancestors.Count; idx++)
            open.Add((ancestors[idx].Prefix, ancestors[idx].LocalName));
        open.Add((selectedTag.Prefix, selectedTag.LocalName));

        var selectedClosed = false;
        var i = startOffset;
        var len = text.Length;
        while (i < len)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lt = text.IndexOf('<', i);
            if (lt < 0) break;

            if (TrySkipMarkupTrivia(text, lt, out var afterTrivia))
            {
                i = afterTrivia;
                continue;
            }

            var tag = ParseTag(text, lt, active: false, out var tagEnd, out var selfClosing);
            if (tag is null)
            {
                i = lt + 1;
                continue;
            }

            var endedAtNextTag = tagEnd < len && text[tagEnd] == '<';
            if (tag.IsClosing)
            {
                for (var idx = open.Count - 1; idx >= 0; idx--)
                {
                    if (string.Equals(open[idx].LocalName, tag.LocalName, StringComparison.Ordinal) &&
                        string.Equals(open[idx].Prefix, tag.Prefix, StringComparison.Ordinal))
                    {
                        open.RemoveRange(idx, open.Count - idx);
                        if (!sameAsParent)
                        {
                            if (idx == selectedIndex) return true;
                            if (idx <= parentIndex) return false;
                        }
                        else if (idx == selectedIndex)
                        {
                            selectedClosed = true;
                        }
                        else if (idx == parentIndex)
                        {
                            return selectedClosed;
                        }
                        else if (idx < parentIndex)
                        {
                            return false;
                        }
                        break;
                    }
                }
            }
            else if (!selfClosing && !endedAtNextTag && !string.IsNullOrEmpty(tag.LocalName))
            {
                open.Add((tag.Prefix, tag.LocalName));
            }

            i = tagEnd < len && text[tagEnd] == '>' ? tagEnd + 1 : Math.Max(lt + 1, tagEnd);
        }

        return false;
    }

    private static TagInfo? ParseTag(string text, int lt, bool active, out int endOffset, out bool selfClosing)
    {
        endOffset = lt;
        selfClosing = false;
        var len = text.Length;
        var cursor = lt + 1;
        if (cursor >= len) return null;

        var isClosing = false;
        if (text[cursor] == '/')
        {
            isClosing = true;
            cursor++;
        }
        if (cursor >= len || !IsXmlNameStartChar(text[cursor]))
            return null;

        var nameStart = cursor;
        while (cursor < len && IsXmlNameChar(text[cursor])) cursor++;
        var nameEnd = cursor;

        var fullName = text.Substring(nameStart, nameEnd - nameStart);
        var colon = fullName.IndexOf(':');
        var tag = new TagInfo
        {
            IsClosing = isClosing,
            NameStart = nameStart,
            NameEnd = nameEnd,
            Prefix = colon > 0 ? fullName.Substring(0, colon) : null,
            LocalName = colon >= 0 ? fullName.Substring(colon + 1) : fullName
        };

        while (cursor < len)
        {
            while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= len)
            {
                endOffset = cursor;
                return tag;
            }
            if (text[cursor] == '>')
            {
                endOffset = cursor;
                return tag;
            }
            if (text[cursor] == '/' && cursor + 1 < len && text[cursor + 1] == '>')
            {
                selfClosing = true;
                endOffset = cursor + 1;
                return tag;
            }
            if (text[cursor] == '<')
            {
                // Unclosed tag stopped at the start of the next element.
                endOffset = cursor;
                return tag;
            }

            if (isClosing || !IsXmlNameStartChar(text[cursor]))
            {
                cursor++;
                continue;
            }

            var attrNameStart = cursor;
            while (cursor < len && IsXmlNameChar(text[cursor])) cursor++;
            var attrNameEnd = cursor;
            // Other tags only contribute namespace declarations.
            var keep = active || attrNameEnd - attrNameStart >= 5 &&
                string.CompareOrdinal(text, attrNameStart, "xmlns", 0, 5) == 0;
            var attrFullName = keep ? text.Substring(attrNameStart, attrNameEnd - attrNameStart) : "";
            var attrColon = attrFullName.IndexOf(':');
            var attrPrefix = attrColon > 0 ? attrFullName.Substring(0, attrColon) : null;
            var attrLocal = attrColon >= 0 ? attrFullName.Substring(attrColon + 1) : attrFullName;

            var afterName = cursor;
            while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
            string? attrValue = null;
            if (cursor < len && text[cursor] == '=')
            {
                cursor++;
                while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
                if (cursor < len && text[cursor] is '"' or '\'')
                {
                    var quote = text[cursor++];
                    var valStart = cursor;
                    // A raw '<' is invalid in an XML attribute. Recover at the next tag
                    // if the user has left a quote open earlier in the buffer.
                    while (cursor < len && text[cursor] != quote && text[cursor] != '<') cursor++;
                    if (keep && (attrPrefix == "xmlns" || attrLocal is "xmlns" or "ThemeGroup"))
                    {
                        // Compare decoded namespace URIs and display the actual theme name.
                        // All offsets remain in the original editor buffer.
                        attrValue = System.Net.WebUtility.HtmlDecode(text.Substring(valStart, cursor - valStart));
                    }
                    if (cursor < len && text[cursor] == quote) cursor++;
                }
            }
            else
            {
                cursor = afterName;
            }

            if (attrPrefix is null && attrLocal == "xmlns" && attrValue is not null)
                tag.Namespaces[string.Empty] = attrValue;
            else if (attrPrefix == "xmlns" && attrValue is not null)
                tag.Namespaces[attrLocal] = attrValue;
            else if (active)
                tag.Attributes.Add((attrPrefix, attrLocal, attrNameStart, attrNameEnd, attrValue));
        }

        endOffset = len;
        return tag;
    }

    private static IReadOnlyDictionary<string, string> MergeNamespaces(
        IReadOnlyDictionary<string, string> globalPrefixes,
        List<OpenElement> stack,
        Dictionary<string, string> currentTagNamespaces)
    {
        // Most elements merely inherit the parent's prefix map. Reuse it until
        // a declaration shadows a prefix, then discard that scope on the close tag.
        var inherited = stack.Count == 0 ? globalPrefixes : stack[stack.Count - 1].Namespaces;
        if (currentTagNamespaces.Count == 0) return inherited;
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in inherited)
            merged[entry.Key] = entry.Value;
        foreach (var entry in currentTagNamespaces)
            merged[entry.Key] = entry.Value;
        return merged;
    }

    private static bool IsXmlNameStartChar(char ch) => char.IsLetter(ch) || ch == '_';
    private static bool IsXmlNameChar(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or ':' or '.' or '-';
}
