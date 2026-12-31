using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using XamlToCSharpGenerator.MiniLanguageParsing.Text;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Uses authored XML coordinates to plan token edits without reserializing a view.</summary>
internal sealed class WpfBindingMigrationEdits
{
    private static readonly XNamespace TypedXaml = WpfXmlNamespaces.TypedXaml;
    private static readonly XNamespace Compatibility = WpfXmlNamespaces.MarkupCompatibility;

    private readonly string source;
    private readonly List<int> lineStarts = new() { 0 };
    private readonly Dictionary<(int, int), XAttribute> attributes;
    private readonly string freshTypedPrefix;
    private ImmutableHashSet<XElement>? nestedScopes;
    private Dictionary<(int, int), XElement>? bindingElements;

    internal WpfBindingMigrationEdits(string source, XElement root, IReadOnlyDictionary<string, string>? parserNamespaces = null)
    {
        this.source = source;
        Root = root;
        for (int offset = 0; offset < source.Length; offset++)
        {
            if (source[offset] == '\r' && offset + 1 < source.Length && source[offset + 1] == '\n') offset++;
            if (source[offset] is '\r' or '\n') lineStarts.Add(offset + 1);
        }

        attributes = new Dictionary<(int, int), XAttribute>();
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute is not IXmlLineInfo info || !info.HasLineInfo()) continue;
            var pos = (info.LineNumber, info.LinePosition);
            if (!attributes.ContainsKey(pos)) attributes.Add(pos, attribute);
        }
        var declaredPrefixes = root.DescendantsAndSelf().Attributes()
            .Where(attribute => attribute.IsNamespaceDeclaration)
            .Select(attribute => attribute.Name.LocalName)
            .ToImmutableHashSet(StringComparer.Ordinal);
        if (parserNamespaces is not null)
            declaredPrefixes = declaredPrefixes.Union(parserNamespaces.Where(entry => entry.Value != TypedXaml.NamespaceName)
                .Select(entry => entry.Key));
        freshTypedPrefix = FindAvailablePrefix("tx", declaredPrefixes);
    }

    internal XElement Root { get; }

    internal readonly record struct EditPlan(TextSpan AttributeSpan, ImmutableArray<WpfBindingMigrationEdit> Edits,
        bool UsesVisible = false);

    internal static WpfBindingMigrationEdits? TryRead(string source, IReadOnlyDictionary<string, string>? parserNamespaces = null)
    {
        try
        {
            XmlParserContext? context = null;
            if (parserNamespaces is not null)
            {
                var names = new NameTable();
                var namespaces = new XmlNamespaceManager(names);
                foreach (var entry in parserNamespaces)
                    if (entry.Key is not ("xml" or "xmlns"))
                        namespaces.AddNamespace(entry.Key, entry.Value);
                context = new XmlParserContext(names, namespaces, null, XmlSpace.None);
            }
            using var input = new StringReader(source);
            using var xml = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            }, context);
            var document = XDocument.Load(xml, LoadOptions.SetLineInfo);
            return document.Root is { } root ? new WpfBindingMigrationEdits(source, root, parserNamespaces) : null;
        }
        catch (XmlException)
        {
            // The compiler can parse a document using supplied namespace declarations.
            // Edit plans only use namespaces which actually have an authored scope.
            return null;
        }
    }

    internal static WpfBindingMigrationQuickFix? TypedImport(string source, TextSpan selection,
        IReadOnlyDictionary<string, string> prefixes, bool supportsEditor36, bool supportsEditor37 = true,
        bool supportsEditor39 = true, bool supportsEditor310 = true, bool supportsEditor311 = true)
    {
        if (prefixes.ContainsKey("tx") || source.IndexOf("tx:", StringComparison.Ordinal) < 0)
            return null;

        // Supply tx only to the speculative parser. A declaration on the selected
        // element or any ancestor always wins, including a foreign namespace.
        var trial = prefixes.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        trial.Add("tx", TypedXaml.NamespaceName);
        if (TryRead(source, trial) is not { } xml) return null;
        foreach (var entry in xml.attributes)
        {
            var (line, column) = entry.Key;
            var start = xml.lineStarts[line - 1] + column - 1;
            var attribute = entry.Value;
            if (start > selection.Start || !xml.TryGetValueSpan(attribute, out _, out var end) ||
                selection.End > end || attribute.Parent?.GetNamespaceOfPrefix("tx") is not null)
                continue;
            if (!supportsEditor310 && IsGenericControlAttribute(attribute)) return null;
            var value = attribute.Value.TrimStart();
            var typedName = attribute.Name.Namespace == TypedXaml &&
                string.CompareOrdinal(source, start, "tx:", 0, 3) == 0;
            if (typedName)
            {
                if (!supportsEditor36 && attribute.Name.LocalName is "ThemeGroup" or "LocSource") return null;
                if (!supportsEditor311 && attribute.Name.LocalName == "Scope.DataType" && value.TrimEnd() == "Auto") return null;
            }
            else
            {
                if (!value.StartsWith("{tx:", StringComparison.Ordinal)) return null;
                var kind = value.Substring(4).Split(' ', '\t', '\r', '\n', '}', ',')[0];
                if (!supportsEditor311 && kind == "Bind" && WpfCompiledBinding.HasElementShorthand(value)) return null;
                if (kind is not ("Bind" or "Expression" or "Format" or "Not" or "Visible" or "Call" or "Resource" or
                    "Error" or "Async" or "TemplateBind" or "Control") && !(kind == "Loc" && supportsEditor36) &&
                    !(kind == "Handler" && supportsEditor39 && attribute.Name.Namespace == XNamespace.None &&
                        attribute.Parent?.Name.NamespaceName == WpfNativeImplicitProperties.ControlsNamespace &&
                        (attribute.Parent.Name.LocalName == "Form" && attribute.Name.LocalName is "Validator" or "SaveHandler" ||
                         supportsEditor311 && attribute.Parent.Name.LocalName is "AutoCompleteBox" or "MultiSelectComboBox" &&
                         attribute.Name.LocalName == "SuggestAsync")))
                    return null;
                if (kind == "Loc" && !supportsEditor37 && value.IndexOf(',') >= 0)
                {
                    // Splitting the entire extension would hide the separators inside its braces.
                    var trimmed = value.TrimEnd();
                    var arguments = trimmed.EndsWith("}", StringComparison.Ordinal)
                        ? trimmed.Substring("{tx:Loc".Length, trimmed.Length - "{tx:Loc".Length - 1)
                        : trimmed.Substring("{tx:Loc".Length);
                    if (MarkupExtensionTextParser.SplitTopLevelSegments(arguments, ',', trimTokens: true).Length > 1)
                        return null;
                }
            }
            var insertion = xml.NameEnd(xml.Root);
            if (insertion < 0) return null;
            return new WpfBindingMigrationQuickFix(TextSpan.FromBounds(start, end + 1),
                ImmutableArray.Create(new WpfBindingMigrationEdit(insertion, "", DeclareNamespace("tx", TypedXaml))), source)
                { ImportsTypedNamespace = true };
        }
        return null;
    }

    internal EditPlan? Plan(int line, int column, string propertyName, string originalValue, string path, string? mode,
        string? updateSourceTrigger, XAttribute? designDataContext, string? designTypeToken, bool implicitExtension,
        bool visible, MarkupExtensionArgument? option)
    {
        if (!attributes.TryGetValue((line, column), out var attribute) || attribute.Name != propertyName ||
            !string.Equals(attribute.Value, originalValue, StringComparison.Ordinal) ||
            !TryGetValueSpan(attribute, out var valueStart, out var valueEnd) ||
            attribute.Parent is not { } target ||
            target.AncestorsAndSelf().Any(element => element.Name.Namespace == Compatibility) ||
            // Native nested collections intentionally follow the actual row via RelativeSource Self.
            propertyName == "ItemsSource" && target.Ancestors().Any(element =>
                element.Name.LocalName is "DataTemplate" or "HierarchicalDataTemplate")) return null;

        var bindingPrefix = FindPrefix(target, TypedXaml, "tx");
        var edits = ImmutableArray.CreateBuilder<WpfBindingMigrationEdit>(3);
        if (!AddDeclarations(edits, target, !implicitExtension && bindingPrefix is null, designDataContext, designTypeToken))
            return null;

        if (mode is null && Root.Attribute(WpfNativeTypeScopeEnricher.DefaultBindModeAttribute) is not null)
            mode = "Default";
        if (mode != "OneWay" && updateSourceTrigger is null && HasTypedUpdateDefault(target))
            updateSourceTrigger = "Default";
        var prefix = implicitExtension ? "" : (bindingPrefix ?? freshTypedPrefix) + ":";
        var modeOption = mode is null || visible ? "" : ", Mode=" + mode;
        var triggerOption = updateSourceTrigger is null ? "" : ", UpdateSourceTrigger=" + updateSourceTrigger;
        var displayOption = "";
        if (!visible && option is { Name: { } name, RawValue: { } token })
        {
            if (ReadAuthoredOption(originalValue, name, token, valueStart, valueEnd) is not { } authored) return null;
            displayOption = ", " + name + "=" + authored;
        }
        edits.Add(new WpfBindingMigrationEdit(valueStart, source.Substring(valueStart, valueEnd - valueStart),
            "{" + prefix + (visible ? "Visible " : "Bind ") + path + modeOption + triggerOption + displayOption + "}"));
        var attributeStart = lineStarts[line - 1] + column - 1;
        return new EditPlan(TextSpan.FromBounds(attributeStart, valueEnd + 1), edits.ToImmutable(), visible);
    }

    // Copy the authored token, including XML entities, quotes and the WPF {} escape.
    private string? ReadAuthoredOption(string value, string name, string token, int start, int end)
    {
        if (!TryReadBindingHead(value, out var arguments, out var offset, ordinaryBinding: true)) return null;
        foreach (var part in MarkupExtensionTextParser.SplitTopLevelSegments(arguments, ',', trimTokens: true))
        {
            if (XamlMarkupArgumentSemantics.TryParseNamedArgument(part.Text, out var key, out var raw) !=
                    XamlMarkupNamedArgumentParseStatus.Parsed || key != name || raw != token) continue;
            var decoded = new TextSpan(offset + part.Start + part.Length - token.Length, token.Length);
            return TryMapXmlValueSpan(start, end, value, decoded, out var original)
                ? source.Substring(original.Start, original.Length) : null;
        }
        return null;
    }

    // Ordinary TextBox bindings keep WPF's default even inside a live-editing scope.
    // The nearest Grid can also turn off a page-wide default.
    private bool HasTypedUpdateDefault(XElement target)
    {
        foreach (var owner in target.AncestorsAndSelf())
        {
            var editing = owner.Attribute(TypedXaml + "Grid.LiveEditing") ??
                (owner == Root ? owner.Attribute(TypedXaml + "Scope.LiveEditing") : null) ??
                (owner.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
                    owner.Name.LocalName is "Window" or "UserControl" or "Grid" ? owner.Attribute("LiveEditing") : null);
            if (editing is not null && bool.TryParse(editing.Value, out var enabled)) return enabled;
        }
        return Root.Attribute(WpfNativeTypeScopeEnricher.DefaultUpdateSourceTriggerAttribute) is not null;
    }

    internal bool AddRootScope(ImmutableArray<WpfBindingMigrationEdit>.Builder edits, XAttribute design, string type) =>
        design.Parent == Root && AddDeclarations(edits, Root, false, design, type);

    private bool AddDeclarations(ImmutableArray<WpfBindingMigrationEdit>.Builder edits, XElement target,
        bool needsNamespace, XAttribute? designDataContext, string? designTypeToken)
    {
        WpfBindingMigrationEdit? scopeEdit = null;
        if (designDataContext is not null)
        {
            if (designTypeToken is null || designDataContext.Parent is not { } owner ||
                !target.AncestorsAndSelf().Contains(owner) || HasTypeScope(owner) ||
                target.AncestorsAndSelf().TakeWhile(element => element != owner).Any(HasTypeScope) ||
                !TryGetValueSpan(designDataContext, out _, out var designValueEnd)) return false;
            var typeSeparator = designTypeToken.IndexOf(':');
            if (typeSeparator >= 0 && (typeSeparator == 0 ||
                owner.GetNamespaceOfPrefix(designTypeToken.Substring(0, typeSeparator)) is null)) return false;

            // All bindings in a design scope must propose the same declaration.
            var scopePrefix = FindPrefix(owner, TypedXaml, "tx");
            needsNamespace |= scopePrefix is null;
            scopeEdit = new WpfBindingMigrationEdit(designValueEnd + 1, "",
                " " + (scopePrefix ?? freshTypedPrefix) + ":Scope.DataType=\"" + SecurityElement.Escape(designTypeToken) + "\"");
        }
        if (needsNamespace)
        {
            var rootNameEnd = NameEnd(Root);
            if (rootNameEnd < 0) return false;
            edits.Add(new WpfBindingMigrationEdit(rootNameEnd, "", DeclareNamespace(freshTypedPrefix, TypedXaml)));
        }
        if (scopeEdit is not null) edits.Add(scopeEdit);
        return true;
    }

    // InheritDataContext binds PlacementTarget.DataContext. An explicitly redirected
    // menu can therefore see a different model from the element that owns it.
    internal bool UsesOwnerPlacementTarget(XamlPropertyAssignment inheritance)
    {
        if (!attributes.TryGetValue((inheritance.Line, inheritance.Column), out var attribute) ||
            attribute.Parent is not { } menu || menu.Parent is not { } property ||
            !property.Name.LocalName.EndsWith(".ContextMenu", StringComparison.Ordinal) ||
            property.Parent is not { } owner) return false;
        return !Redirects(menu, isMenu: true) && !Redirects(owner, isMenu: false);

        static bool Redirects(XElement element, bool isMenu)
        {
            bool Matches(string member) => member == "ContextMenuService.PlacementTarget" ||
                isMenu && member is "PlacementTarget" or "ContextMenu.PlacementTarget";

            bool SetterMayRedirect(XElement setter)
            {
                if (setter.Name.LocalName != "Setter") return false;
                var propertyElement = setter.Elements().FirstOrDefault(item => item.Name.LocalName == "Setter.Property");
                var member = (setter.Attribute("Property")?.Value ?? propertyElement?.Value)?.Trim();
                // An object or markup extension can resolve to any dependency property.
                if (propertyElement?.HasElements == true || member is null or "" || member[0] == '{') return true;
                return Matches(member.Substring(member.IndexOf(':') + 1));
            }

            return element.Attributes().Any(item => Matches(item.Name.LocalName)) ||
                element.Elements().Any(child => Matches(child.Name.LocalName) ||
                    child.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal) &&
                    child.Descendants().Any(SetterMayRedirect));
        }
    }

    private XElement? BindingOwner(int line, int column)
    {
        if (attributes.TryGetValue((line, column), out var attribute)) return attribute.Parent;
        // Object bindings can report a Binding.Path property element or the Binding itself.
        bindingElements ??= Root.Descendants().Where(element => element.Name.LocalName is "Binding" or "Binding.Path")
            .ToDictionary(element => Position(element));
        return bindingElements.TryGetValue((line, column), out var target) ? target : null;
    }

    // Coordinates locate the authored member, but are deliberately absent from CI identities.
    internal string? TargetIdentity(int line, int column, string? member)
    {
        if (BindingOwner(line, column) is not { } target) return null;
        var owner = target;
        if (member is null)
        {
            if (owner.Name.LocalName == "Binding.Path") owner = owner.Parent ?? owner;
            // A child of a binding collection still targets the outer property.
            owner = owner.Parent ?? owner;
            while (owner.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
                owner.Name.LocalName is "PriorityBinding" or "MultiBinding" or "PriorityBinding.Bindings" or "MultiBinding.Bindings" &&
                owner.Parent is { } parent)
                owner = parent;
            member = owner.Name.LocalName;
        }
        // Prefix aliases are interchangeable, same-named controls in different namespaces are not.
        if (owner.Name.NamespaceName != WpfXmlNamespaces.Presentation && owner.Name.Namespace != XNamespace.None)
            member = "{" + owner.Name.NamespaceName + "}" + member;
        var names = target.AncestorsAndSelf().Reverse()
            .Select(element => element.Attribute(XName.Get("Name", WpfXmlNamespaces.Xaml)) ?? element.Attribute("Name"))
            .Where(name => name is not null).Select(name => name!.Value);
        return string.Join("/", names.Append(member));
    }

    // The user confirms the view's model only. A nested contract remains independent
    // even when it names the same CLR type as the view.
    internal bool InRootScope(int line, int column)
    {
        if (BindingOwner(line, column) is not { } target) return false;
        // Index once so sibling bindings don't each scan every child for a DataContext property element.
        nestedScopes ??= Root.Descendants().Where(element =>
            HasTypeScope(element) || element.Name.LocalName is "DataTemplate" or "HierarchicalDataTemplate" or
                "ControlTemplate" or "Style" or "ResourceDictionary" ||
            element.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal) ||
            element.Attributes().Any(item => item.Name.LocalName == "DataContext" ||
                item.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal)) ||
            element.Elements().Any(child => child.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal)))
            .ToImmutableHashSet();
        return !target.AncestorsAndSelf().Any(nestedScopes.Contains);
    }

    private static bool IsColumnPath(XAttribute attribute) =>
        attribute.Name == "Bind" && attribute.Parent?.Name.LocalName == "Column";

    internal bool IsGenericControlAttribute(TextSpan selection) => attributes.Values.Any(attribute =>
        NameStart(attribute) <= selection.Start && TryGetValueSpan(attribute, out _, out var end) &&
        selection.End <= end + 1 && IsGenericControlAttribute(attribute));

    private static bool IsGenericControlAttribute(XAttribute attribute) =>
        attribute.Parent?.AncestorsAndSelf().Any(element => element.Attribute(TypedXaml + "TypeArguments") is not null) == true;

    internal bool HasSelectedBind(TextSpan selection, bool ordinaryBinding = false, bool implicitExtensions = false)
    {
        foreach (var entry in attributes)
        {
            var (line, column) = entry.Key;
            var attributeStart = lineStarts[line - 1] + column - 1;
            var attribute = entry.Value;
            if (attributeStart > selection.Start) continue;
            var columnPath = !ordinaryBinding && IsColumnPath(attribute);
            if ((!columnPath && attribute.Value.IndexOf(ordinaryBinding ? "Binding" : implicitExtensions ? "Bind" : ":Bind", StringComparison.Ordinal) < 0) ||
                !TryGetValueSpan(attribute, out _, out var valueEnd))
                continue;

            var span = TextSpan.FromBounds(attributeStart, valueEnd + 1);
            if ((selection.IsEmpty ? span.Contains(selection.Start) : span.Contains(selection)) &&
                (columnPath || TryReadBindingHead(attribute.Value, out _, out _, ordinaryBinding)))
                return true;
        }

        return false;
    }

    internal bool HasSelectedLoc(TextSpan selection, bool implicitExtensions = false)
    {
        foreach (var entry in attributes)
        {
            var (line, column) = entry.Key;
            var attributeStart = lineStarts[line - 1] + column - 1;
            var attribute = entry.Value;
            if (attributeStart > selection.Start) continue;
            if (attribute.Value.IndexOf(implicitExtensions ? "Loc" : ":Loc", StringComparison.Ordinal) < 0 ||
                !TryGetValueSpan(attribute, out _, out var valueEnd))
                continue;

            var span = TextSpan.FromBounds(attributeStart, valueEnd + 1);
            if (!(selection.IsEmpty ? span.Contains(selection.Start) : span.Contains(selection)))
                continue;
            if (MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(attribute.Value, out var inner) &&
                XamlMarkupArgumentSemantics.TryParseHead(inner, out var head, out _) &&
                (head.EndsWith(":Loc", StringComparison.Ordinal) || (implicitExtensions && head == "Loc")))
                return true;
        }
        return false;
    }

    internal EditPlan? PlanLocalizationKey(int line, int column, string originalValue, string rawToken,
        string oldKey, string newKey)
    {
        if (!attributes.TryGetValue((line, column), out var attribute) ||
            !string.Equals(attribute.Value, originalValue, StringComparison.Ordinal) ||
            !TryGetValueSpan(attribute, out var valueStart, out var valueEnd) ||
            attribute.Parent is not { } target ||
            target.AncestorsAndSelf().Any(element => element.Name.Namespace == Compatibility))
            return null;

        var assignment = new XamlPropertyAssignment(attribute.Name.LocalName, attribute.Name.NamespaceName,
            originalValue, true, line, column);
        if (FindSingleMarkupArgumentSpan(assignment, rawToken, trimKey: true) is not { } keySpan)
            return null;
        if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
            return null;

        var attributeSpan = TextSpan.FromBounds(lineStarts[line - 1] + column - 1, valueEnd + 1);
        var replacement = new WpfBindingMigrationEdit(keySpan.Start,
            source.Substring(keySpan.Start, keySpan.Length), newKey);
        return new EditPlan(attributeSpan, ImmutableArray.Create(replacement));
    }

    internal TextSpan? FindPathMemberSpan(int line, int column, string originalValue, int segmentIndex, string member)
        => TryGetVerifiedPathMember(line, column, originalValue, segmentIndex, member, out var span, out _, out _) ? span : null;

    internal TextSpan? FindSingleMarkupArgumentSpan(XamlPropertyAssignment assignment, string token, bool trimKey = false)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var attribute) ||
            !string.Equals(attribute.Value, assignment.Value, StringComparison.Ordinal) ||
            !TryGetValueSpan(attribute, out var valueStart, out var valueEnd)) return null;

        // Loc's literal key precedes any positional format arguments. Never
        // match a later property with the same spelling as the resource key.
        var value = assignment.Value.TrimEnd();
        if (!value.EndsWith("}", StringComparison.Ordinal)) return null;
        var comma = trimKey ? value.IndexOf(',') : -1;
        var beforeClose = value.Substring(0, comma >= 0 ? comma : value.Length - 1).TrimEnd();
        if (!beforeClose.EndsWith(token, StringComparison.Ordinal)) return null;
        var quoteWidth = XamlQuotedValueSemantics.IsWrapped(token) ? 1 : 0;
        var start = beforeClose.Length - token.Length + quoteWidth;
        var end = beforeClose.Length - quoteWidth;
        // Loc and Handler trim after removing the quotes. Keep any padding in the
        // source when applying a correction, including encoded XML whitespace.
        if (trimKey)
        {
            while (start < end && char.IsWhiteSpace(value[start])) start++;
            while (end > start && char.IsWhiteSpace(value[end - 1])) end--;
        }
        var argument = TextSpan.FromBounds(start, end);
        return TryMapXmlValueSpan(valueStart, valueEnd, assignment.Value, argument, out var span) ? span : null;
    }

    internal TextSpan? FindAttributeValueSpan(XamlPropertyAssignment assignment, TextSpan decodedSpan)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var attribute) ||
            !string.Equals(attribute.Value, assignment.Value, StringComparison.Ordinal) ||
            !TryGetValueSpan(attribute, out var start, out var end)) return null;
        return TryMapXmlValueSpan(start, end, assignment.Value, decodedSpan, out var span) ? span : null;
    }

    internal TextSpan? FindOrdinaryPathMemberSpan(int line, int column, string originalValue, int segmentIndex, string member)
        => TryGetVerifiedPathMember(line, column, originalValue, segmentIndex, member, out var span, out _, out _,
            ordinaryBinding: true) ? span : null;

    internal EditPlan? PlanTypo(int line, int column, string originalValue, int segmentIndex, string oldMember,
        string newMember, bool ordinaryBinding = false)
    {
        if (!TryGetVerifiedPathMember(line, column, originalValue, segmentIndex, oldMember,
                out var authoredMember, out var attributeSpan, out var oldToken, ordinaryBinding) ||
            ordinaryBinding && oldToken.Text != oldMember)
            return null;

        // Only a typed binding uses C# escaping in its authored path.
        var newTokenText = !ordinaryBinding && oldToken.Text.StartsWith("@", StringComparison.Ordinal) &&
            !newMember.StartsWith("@", StringComparison.Ordinal) ? "@" + newMember : newMember;
        var tokenText = ordinaryBinding ? "@" + newTokenText : newTokenText;
        var newToken = SyntaxFactory.ParseToken(tokenText);
        if (!newToken.IsKind(SyntaxKind.IdentifierToken) || newToken.ContainsDiagnostics ||
            newToken.Text != tokenText || newToken.ValueText == oldMember)
            return null;

        var replacement = new WpfBindingMigrationEdit(authoredMember.Start,
            source.Substring(authoredMember.Start, authoredMember.Length), newTokenText);
        return new EditPlan(attributeSpan, ImmutableArray.Create(replacement));
    }

    internal bool TryGetVerifiedPathMember(int line, int column, string originalValue, int segmentIndex, string member,
        out TextSpan authoredMember, out TextSpan attributeSpan, out SyntaxToken token, bool ordinaryBinding = false,
        bool allowAsync = false)
    {
        authoredMember = default;
        attributeSpan = default;
        token = default;
        if (!attributes.TryGetValue((line, column), out var attribute) || !string.Equals(attribute.Value, originalValue, StringComparison.Ordinal) ||
            !TryGetValueSpan(attribute, out var valueStart, out var valueEnd) || attribute.Parent is not { } target ||
            target.AncestorsAndSelf().Any(element => element.Name.Namespace == Compatibility) ||
            !TryGetPathMember(originalValue, segmentIndex, ordinaryBinding,
                ordinaryBinding ? attribute.Name == "Path" : IsColumnPath(attribute), allowAsync, out var valueMember) ||
            !TryMapXmlValueSpan(valueStart, valueEnd, originalValue, valueMember, out authoredMember))
            return false;

        token = SyntaxFactory.ParseToken(originalValue.Substring(valueMember.Start, valueMember.Length));
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ContainsDiagnostics ||
            token.Text.Length != valueMember.Length || token.ValueText != member)
            return false;

        attributeSpan = TextSpan.FromBounds(lineStarts[line - 1] + column - 1, valueEnd + 1);
        return true;
    }

    internal TextSpan? FindElementNameSpan(XamlPropertyAssignment assignment, string name) =>
        ElementNameToken(assignment.Value, name) is { } token ? FindAttributeValueSpan(assignment, token) : null;

    internal static TextSpan? ElementNameToken(string value, string name) =>
        TryGetPathMember(value, 0, false, false, false, out var token, elementName: true) &&
        value.Substring(token.Start, token.Length) == "#" + name ? token : null;

    private static bool TryGetPathMember(string decodedValue, int segmentIndex, bool ordinaryBinding, bool pathAttribute,
        bool allowAsync, out TextSpan member, bool elementName = false)
    {
        member = default;
        if (segmentIndex < 0) return false;
        if (!TryReadBindingHead(decodedValue, out var arguments, out var argumentsStart, ordinaryBinding, allowAsync))
            return pathAttribute && TryGetSegmentSpan(decodedValue, 0, segmentIndex, out member);

        var foundPath = false;
        foreach (var argument in MarkupExtensionTextParser.SplitTopLevelSegments(arguments, ',', trimTokens: true, removeEmpty: true))
        {
            var status = XamlMarkupArgumentSemantics.TryParseNamedArgument(argument.Text, out var key, out var path);
            if (status is not (XamlMarkupNamedArgumentParseStatus.None or XamlMarkupNamedArgumentParseStatus.Parsed))
                return false;
            if (status == XamlMarkupNamedArgumentParseStatus.Parsed && !key.Equals("Path", StringComparison.OrdinalIgnoreCase))
                continue;
            if (foundPath || ordinaryBinding && status == XamlMarkupNamedArgumentParseStatus.Parsed && key != "Path")
                return false;

            foundPath = true;
            if (status == XamlMarkupNamedArgumentParseStatus.None)
                path = argument.Text;
            var pathStart = argumentsStart + argument.Start + argument.Length - path.Length;
            if (XamlQuotedValueSemantics.IsWrapped(path))
            {
                path = path.Substring(1, path.Length - 2);
                pathStart++;
            }

            // The compiler counts property segments from the named source, excluding the #Name token.
            if (!ordinaryBinding && !elementName && path.TrimStart().StartsWith("#", StringComparison.Ordinal)) segmentIndex++;
            if (!TryGetSegmentSpan(path, pathStart, segmentIndex, out member)) return false;
        }

        return foundPath;
    }

    private static bool TryGetSegmentSpan(string path, int pathStart, int segmentIndex, out TextSpan member)
    {
        member = default;
        var segments = MarkupExtensionTextParser.SplitTopLevelSegments(path, '.', trimTokens: true);
        if (segmentIndex >= segments.Length || segments[segmentIndex].Length == 0) return false;
        var segment = segments[segmentIndex];
        member = new TextSpan(pathStart + segment.Start, segment.Length);
        return true;
    }

    private static bool TryReadBindingHead(string decodedValue, out string arguments, out int argumentsStart,
        bool ordinaryBinding = false, bool allowAsync = false)
    {
        arguments = string.Empty;
        argumentsStart = 0;
        if (!MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(decodedValue, out var inner) ||
            !XamlMarkupArgumentSemantics.TryParseHead(inner, out var name, out arguments))
            return false;
        if (ordinaryBinding)
        {
            // The caller has resolved this as a WPF Binding or the typed Self shorthand.
            var local = name.Substring(name.LastIndexOf(':') + 1);
            if (local is not ("Binding" or "BindingExtension") && !name.EndsWith(":Self", StringComparison.Ordinal)) return false;
        }
        // Span lookup uses the original spelling after the compiler has classified the binding.
        else if (name != "Bind" && !name.EndsWith(":Bind", StringComparison.Ordinal) &&
                 !(allowAsync && (name == "Async" || name.EndsWith(":Async", StringComparison.Ordinal)))) return false;

        var innerStart = decodedValue.IndexOf(inner, decodedValue.IndexOf('{') + 1, StringComparison.Ordinal);
        if (innerStart < 0) return false;
        argumentsStart = innerStart + inner.Length - arguments.Length;
        return true;
    }

    private bool TryMapXmlValueSpan(int valueStart, int valueEnd, string decodedValue, TextSpan decodedMember, out TextSpan authoredMember)
    {
        authoredMember = default;
        var raw = valueStart;
        var decoded = 0;
        var memberStart = -1;
        var memberEnd = -1;
        while (true)
        {
            if (decoded == decodedMember.Start) memberStart = raw;
            if (decoded == decodedMember.End) memberEnd = raw;
            if (raw == valueEnd || decoded == decodedValue.Length) break;

            var character = source[raw++];
            if (character == '&')
            {
                // The matching XAttribute already proved this entity's value. Only its
                // UTF-16 width matters here, because the surrounding bytes are kept.
                var entityEnd = source.IndexOf(';', raw, valueEnd - raw);
                if (entityEnd < 0) return false;
                raw = entityEnd + 1;
                decoded += char.IsSurrogatePair(decodedValue, decoded) ? 2 : 1;
                continue;
            }

            if (character is '\r' or '\n' or '\t')
            {
                if (character == '\r' && raw < valueEnd && source[raw] == '\n') raw++;
                character = ' ';
            }
            if (decodedValue[decoded++] != character) return false;
        }

        if (raw != valueEnd || decoded != decodedValue.Length || memberStart < 0 || memberEnd <= memberStart)
            return false;
        authoredMember = TextSpan.FromBounds(memberStart, memberEnd);
        return true;
    }

    private static bool HasTypeScope(XElement element) => element.Attributes().Any(attribute =>
        WpfNativeTypeScopeEnricher.IsDataType(attribute.Name) ||
        (attribute.Name.LocalName == "DataType" &&
            attribute.Name.NamespaceName is WpfXmlNamespaces.Xaml or "http://schemas.microsoft.com/winfx/2009/xaml"));

    private static string? FindPrefix(XElement element, XNamespace xmlNamespace, string preferred)
    {
        if (element.GetNamespaceOfPrefix(preferred) == xmlNamespace) return preferred;
        return element.AncestorsAndSelf().Attributes().Where(attribute =>
                attribute.Name.Namespace == XNamespace.Xmlns && attribute.Value == xmlNamespace.NamespaceName)
            .Select(attribute => attribute.Name.LocalName)
            .FirstOrDefault(prefix => element.GetNamespaceOfPrefix(prefix) == xmlNamespace);
    }

    private static string FindAvailablePrefix(string preferred, ImmutableHashSet<string> declaredPrefixes)
    {
        var prefix = preferred;
        for (int suffix = 1; declaredPrefixes.Contains(prefix); suffix++)
            prefix = preferred + suffix.ToString(CultureInfo.InvariantCulture);
        return prefix;
    }

    private static string DeclareNamespace(string prefix, XNamespace xmlNamespace)
        => " xmlns:" + prefix + "=\"" + xmlNamespace.NamespaceName + "\"";

    internal bool TryGetValueSpan(XAttribute attribute, out int start, out int end)
        => TryGetValueSpan(source, NameStart(attribute), out start, out end);

    internal TextSpan? FindAttributeValueSpan(int line, int column) =>
        attributes.TryGetValue((line, column), out var attribute) && TryGetValueSpan(attribute, out var start, out var end)
            ? TextSpan.FromBounds(start, end) : null;

    internal void RecordGenericType(int line, int column, INamedTypeSymbol control,
        ImmutableArray<WpfGenericTypeReference>.Builder references)
    {
        if (!attributes.TryGetValue((line, column), out var attribute) || attribute.Name.LocalName != "TypeArguments" ||
            !WpfXmlNamespaces.IsTypedXaml(attribute.Name.NamespaceName) ||
            !TryGetValueSpan(attribute, out var start, out var end)) return;
        var directive = TextSpan.FromBounds(NameStart(attribute), NameEnd(attribute));
        var tokens = attribute.Value.Split(',');
        if (tokens.Length != control.TypeArguments.Length) return;
        var offset = 0;
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].Trim();
            var decoded = new TextSpan(offset + tokens[i].IndexOf(token, StringComparison.Ordinal), token.Length);
            if (TryMapXmlValueSpan(start, end, attribute.Value, decoded, out var span))
                references.Add(new WpfGenericTypeReference(directive, span, control, control.TypeArguments[i],
                    tokens.Length == 1 && token == "Auto"));
            offset += tokens[i].Length + 1;
        }
    }

    internal static bool TryGetValueSpan(string source, int nameStart, out int start, out int end)
    {
        start = end = 0;
        var cursor = NameEnd(source, nameStart);
        if (cursor < 0) return false;
        SkipSpaces(source, ref cursor);
        if (cursor >= source.Length || source[cursor++] != '=') return false;
        SkipSpaces(source, ref cursor);
        if (cursor >= source.Length || source[cursor] is not ('\'' or '"')) return false;
        start = cursor + 1;
        end = source.IndexOf(source[cursor], start);
        return end >= start;
    }

    private int NameEnd(XObject node) => NameEnd(source, NameStart(node));

    internal int NameStart(XObject node)
    {
        var (line, column) = Position(node);
        if (line <= 0 || line > lineStarts.Count || column <= 0) return -1;
        return lineStarts[line - 1] + column - 1;
    }

    private static int NameEnd(string source, int start)
    {
        if (start < 0) return -1;
        var end = start;
        while (end < source.Length && source[end] is not (' ' or '\t' or '\r' or '\n' or '/' or '>' or '=')) end++;
        return end > start && end < source.Length ? end : -1;
    }

    private static void SkipSpaces(string source, ref int cursor)
    {
        while (cursor < source.Length && source[cursor] is ' ' or '\t' or '\r' or '\n') cursor++;
    }

    internal bool TryGetRootOpeningTagSpan(out TextSpan openingTagSpan) =>
        TryGetOpeningTagSpan(Root, out openingTagSpan);

    internal bool TryGetOpeningTagSpan(XElement element, out TextSpan openingTagSpan)
    {
        openingTagSpan = default;
        var nameStart = NameStart(element);
        if (nameStart <= 0 || source[nameStart - 1] != '<') return false;
        var openStart = nameStart - 1;
        var end = NameEnd(source, nameStart);
        if (end < 0) return false;
        if (element.LastAttribute is { } lastAttribute)
        {
            if (!TryGetValueSpan(lastAttribute, out _, out var lastEnd)) return false;
            end = lastEnd + 1;
        }
        var close = end;
        SkipSpaces(source, ref close);
        if (close + 1 < source.Length && source[close] == '/' && source[close + 1] == '>')
        {
            openingTagSpan = TextSpan.FromBounds(openStart, close + 2);
            return true;
        }
        if (close < source.Length && source[close] == '>')
        {
            openingTagSpan = TextSpan.FromBounds(openStart, close + 1);
            return true;
        }
        return false;
    }

    internal bool TryExtractElementRaw(int line, int column, out XElement element, out string rawXml, out string? leadingIndent)
    {
        element = null!;
        rawXml = string.Empty;
        leadingIndent = string.Empty;
        if (line <= 0 || line > lineStarts.Count || column <= 0) return false;
        var match = Root.Descendants().FirstOrDefault(candidate => Position(candidate) == (line, column));
        if (match is null) return false;
        var nameStart = NameStart(match);
        if (nameStart <= 0 || source[nameStart - 1] != '<') return false;
        var elemStart = nameStart - 1;
        if (!TryScanElementSpan(source, elemStart, out var elemEnd, out _)) return false;

        element = match;
        rawXml = source.Substring(elemStart, elemEnd - elemStart);
        var lineStart = lineStarts[line - 1];
        var prefix = source.Substring(lineStart, elemStart - lineStart);
        // Indentation inside a multiline attribute or a text node can be part of the
        // resource value. Keep those entries verbatim, including blank lines.
        leadingIndent = CanReindent(match) ? (IsAllWhitespace(prefix) ? prefix : string.Empty) : null;
        return true;
    }

    private static readonly XName XmlSpaceName = XNamespace.Xml + "space";

    private static bool PreservesSpace(XElement element) =>
        element.AncestorsAndSelf().Attributes(XmlSpaceName).FirstOrDefault()?.Value == "preserve";

    private bool CanReindent(XElement element)
    {
        if (PreservesSpace(element) || element.Descendants().Attributes(XmlSpaceName).Any(a => a.Value == "preserve") ||
            element.DescendantNodes().OfType<XText>().Any(t => t is XCData || !string.IsNullOrWhiteSpace(t.Value)))
            return false;
        foreach (var attribute in element.DescendantsAndSelf().Attributes())
        {
            if (!TryGetValueSpan(attribute, out var start, out var end) ||
                source.IndexOf('\n', start, end - start) >= 0 || source.IndexOf('\r', start, end - start) >= 0)
                return false;
        }
        return true;
    }

    internal bool IsResourceContextCompatible(WpfBindingMigrationEdits peerXml, XElement sourceElement,
        IReadOnlyDictionary<string, string>? globalPrefixes)
    {
        if (sourceElement.Attribute(XmlSpaceName) is null && PreservesSpace(sourceElement) != PreservesSpace(Root) ||
            Root.AncestorsAndSelf().Any(e => e.Name.Namespace == Compatibility) ||
            sourceElement.AncestorsAndSelf().Any(e => e.Name.Namespace == Compatibility))
            return false;

        bool DifferentDefault(XName name) =>
            peerXml.Root.Attribute(name)?.Value.Trim() != Root.Attribute(name)?.Value.Trim();
        if ((DifferentDefault(WpfNativeTypeScopeEnricher.DefaultBindModeAttribute) ||
             DifferentDefault(WpfNativeTypeScopeEnricher.DefaultUpdateSourceTriggerAttribute)) &&
            sourceElement.DescendantsAndSelf().Any(e => e.Name == TypedXaml + "Bind" ||
                e.Attributes().Any(a => IsColumnPath(a) || TryReadBindingHead(a.Value, out _, out _))))
            return false;

        // mc:Ignorable is inherited by URI. Declaring the same prefix does not
        // suffice if the target would treat a design attribute as a runtime one.
        IEnumerable<string> IgnoredNamespaces(IEnumerable<XElement> scope)
        {
            foreach (var declaration in scope.Attributes(Compatibility + "Ignorable"))
                foreach (var prefix in XamlWhitespaceTokenSemantics.SplitTokens(declaration.Value))
                    if (ResolvePrefixNamespace(declaration.Parent!, prefix, globalPrefixes) is { } uri)
                        yield return uri;
        }
        var changedNamespaces = new HashSet<string>(IgnoredNamespaces(sourceElement.Ancestors()), StringComparer.Ordinal);
        changedNamespaces.SymmetricExceptWith(IgnoredNamespaces(Root.AncestorsAndSelf()));

        var peerInheritedNamespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        if (globalPrefixes is not null)
        {
            foreach (var entry in globalPrefixes)
                if (entry.Key is not ("xml" or "xmlns"))
                    peerInheritedNamespaces[entry.Key] = entry.Value;
        }
        if (sourceElement.Parent is { } parent)
        {
            foreach (var ancestor in parent.AncestorsAndSelf().Reverse())
            {
                foreach (var attr in ancestor.Attributes())
                {
                    if (!attr.IsNamespaceDeclaration) continue;
                    var key = attr.Name.Namespace == XNamespace.None ? string.Empty : attr.Name.LocalName;
                    peerInheritedNamespaces[key] = attr.Value;
                }
            }
        }

        var incompatiblePeerPrefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in peerInheritedNamespaces)
        {
            if (pair.Key.Length == 0) continue;
            var targetUri = ResolvePrefixNamespace(Root, pair.Key, globalPrefixes);
            if (!string.Equals(targetUri, pair.Value, StringComparison.Ordinal))
                incompatiblePeerPrefixes.Add(pair.Key);
        }

        foreach (var element in sourceElement.DescendantsAndSelf())
        {
            if (changedNamespaces.Contains(element.Name.NamespaceName) ||
                !peerXml.TryGetNodePrefix(element, out var elementPrefix))
                return false;

            if (!IsDeclaredInSubtree(element, sourceElement, elementPrefix))
            {
                var targetUri = ResolvePrefixNamespace(Root, elementPrefix, globalPrefixes) ?? string.Empty;
                if (!string.Equals(targetUri, element.Name.NamespaceName, StringComparison.Ordinal))
                    return false;
            }

            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                if (changedNamespaces.Contains(attribute.Name.NamespaceName) ||
                    !peerXml.TryGetNodePrefix(attribute, out var attrPrefix))
                    return false;

                if (attrPrefix.Length > 0 && attrPrefix != "xml" &&
                    !IsDeclaredInSubtree(element, sourceElement, attrPrefix))
                {
                    var targetUri = ResolvePrefixNamespace(Root, attrPrefix, globalPrefixes);
                    if (!string.Equals(targetUri, attribute.Name.NamespaceName, StringComparison.Ordinal))
                        return false;
                }

                if (incompatiblePeerPrefixes.Count > 0 && attribute.Value.IndexOf(':') >= 0)
                {
                    foreach (var missingPrefix in incompatiblePeerPrefixes)
                    {
                        if (IsDeclaredInSubtree(element, sourceElement, missingPrefix))
                            continue;
                        if (ContainsQualifiedPrefixReference(attribute.Value, missingPrefix))
                            return false;
                    }
                }
            }

            if (incompatiblePeerPrefixes.Count > 0 &&
                (element.Name.LocalName.IndexOf('.') >= 0 || element.Name.NamespaceName == WpfXmlNamespaces.Xaml))
            {
                foreach (var textNode in element.Nodes().OfType<XText>())
                {
                    if (textNode.Value.IndexOf(':') < 0) continue;
                    foreach (var missingPrefix in incompatiblePeerPrefixes)
                    {
                        if (IsDeclaredInSubtree(element, sourceElement, missingPrefix))
                            continue;
                        if (ContainsQualifiedPrefixReference(textNode.Value, missingPrefix))
                            return false;
                    }
                }
            }
        }

        return true;
    }

    internal bool PlanInsertResourceEntry(string rawElement, string? sourceLeadingIndent,
        out TextSpan rootOpenSpan, out WpfBindingMigrationEdit edit)
    {
        edit = null!;
        if (!TryGetRootOpeningTagSpan(out rootOpenSpan) ||
            !TryScanElementSpan(source, rootOpenSpan.Start, out _, out var closeTagStart))
            return false;

        var targetNewLine = DetectNewLine(source);
        var (rootLine, _) = Position(Root);
        var rootLineStart = rootLine > 0 && rootLine <= lineStarts.Count ? lineStarts[rootLine - 1] : 0;
        var rootPrefix = source.Substring(rootLineStart, rootOpenSpan.Start - rootLineStart);
        var rootIndent = IsAllWhitespace(rootPrefix) ? rootPrefix : string.Empty;

        string? childIndent = null;
        foreach (var child in Root.Elements().Reverse())
        {
            var (childLine, _) = Position(child);
            var childNameStart = NameStart(child);
            if (childLine == rootLine || childLine <= 0 || childLine > lineStarts.Count ||
                childNameStart <= 0 || source[childNameStart - 1] != '<')
                continue;
            var childStart = childNameStart - 1;
            var childLineStart = lineStarts[childLine - 1];
            var candidate = source.Substring(childLineStart, childStart - childLineStart);
            if (IsAllWhitespace(candidate))
            {
                childIndent = candidate;
                break;
            }
        }
        childIndent ??= rootIndent + "    ";

        var formatted = sourceLeadingIndent is null ? rawElement :
            ReindentElement(rawElement, sourceLeadingIndent, childIndent, targetNewLine);
        if (closeTagStart < 0)
        {
            var rootNameStart = NameStart(Root);
            var rootNameEnd = NameEnd(source, rootNameStart);
            if (rootNameStart < 0 || rootNameEnd <= rootNameStart) return false;
            var rootTagName = source.Substring(rootNameStart, rootNameEnd - rootNameStart);
            var afterAttributes = rootNameEnd;
            if (Root.LastAttribute is { } lastAttr)
            {
                if (!TryGetValueSpan(lastAttr, out _, out var lastEnd)) return false;
                afterAttributes = lastEnd + 1;
            }
            var oldText = source.Substring(afterAttributes, rootOpenSpan.End - afterAttributes);
            var newText = ">" + targetNewLine + childIndent + formatted + targetNewLine + rootIndent + "</" + rootTagName + ">";
            edit = new WpfBindingMigrationEdit(afterAttributes, oldText, newText);
            return true;
        }

        var closeLineStart = closeTagStart;
        while (closeLineStart > 0 && source[closeLineStart - 1] is not ('\n' or '\r'))
            closeLineStart--;
        var beforeCloseOnLine = source.Substring(closeLineStart, closeTagStart - closeLineStart);
        if (closeLineStart > 0 && IsAllWhitespace(beforeCloseOnLine))
        {
            edit = new WpfBindingMigrationEdit(closeLineStart, string.Empty, childIndent + formatted + targetNewLine);
            return true;
        }

        edit = new WpfBindingMigrationEdit(closeTagStart, string.Empty,
            targetNewLine + childIndent + formatted + targetNewLine + rootIndent);
        return true;
    }

    internal static bool TryScanElementSpan(string text, int start, out int end, out int closeTagStart)
    {
        end = -1;
        closeTagStart = -1;
        if (start < 0 || start >= text.Length || text[start] != '<')
            return false;

        var depth = 0;
        var i = start;
        while (i < text.Length)
        {
            if (text[i] != '<')
            {
                i++;
                continue;
            }

            if (i + 3 < text.Length && text[i + 1] == '!' && text[i + 2] == '-' && text[i + 3] == '-')
            {
                var commentEnd = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (commentEnd < 0) return false;
                i = commentEnd + 3;
                continue;
            }

            if (i + 8 < text.Length && string.CompareOrdinal(text, i, "<![CDATA[", 0, 9) == 0)
            {
                var cdataEnd = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                if (cdataEnd < 0) return false;
                i = cdataEnd + 3;
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '?')
            {
                var piEnd = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                if (piEnd < 0) return false;
                i = piEnd + 2;
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '!')
                return false;

            if (i + 1 < text.Length && text[i + 1] == '/')
            {
                var tagStart = i;
                var gt = text.IndexOf('>', i + 2);
                if (gt < 0) return false;
                depth--;
                i = gt + 1;
                if (depth == 0)
                {
                    closeTagStart = tagStart;
                    end = i;
                    return true;
                }
                if (depth < 0) return false;
                continue;
            }

            var cursor = i + 1;
            var selfClosing = false;
            var foundClose = false;
            while (cursor < text.Length)
            {
                var ch = text[cursor];
                if (ch is '"' or '\'')
                {
                    var quoteEnd = text.IndexOf(ch, cursor + 1);
                    if (quoteEnd < 0) return false;
                    cursor = quoteEnd + 1;
                    continue;
                }
                if (ch == '>')
                {
                    selfClosing = cursor > i + 1 && text[cursor - 1] == '/';
                    cursor++;
                    foundClose = true;
                    break;
                }
                cursor++;
            }

            if (!foundClose) return false;
            if (selfClosing)
            {
                if (depth == 0)
                {
                    end = cursor;
                    return true;
                }
            }
            else
            {
                depth++;
            }
            i = cursor;
        }

        return false;
    }

    private bool TryGetNodePrefix(XObject node, out string prefix)
    {
        prefix = string.Empty;
        var start = NameStart(node);
        var end = NameEnd(source, start);
        if (start < 0 || end <= start) return false;
        var colon = source.IndexOf(':', start, end - start);
        if (colon > start)
            prefix = source.Substring(start, colon - start);
        return true;
    }

    private static bool IsDeclaredInSubtree(XElement current, XElement subtreeRoot, string prefix)
    {
        var attrName = prefix.Length == 0 ? XName.Get("xmlns") : XNamespace.Xmlns + prefix;
        for (XElement? node = current; node is not null; node = node.Parent)
        {
            if (node.Attribute(attrName) is not null)
                return true;
            if (ReferenceEquals(node, subtreeRoot))
                break;
        }
        return false;
    }

    private static string? ResolvePrefixNamespace(XElement root, string prefix,
        IReadOnlyDictionary<string, string>? globalPrefixes)
    {
        if (prefix.Length == 0)
        {
            if (root.Attribute(XName.Get("xmlns")) is { } explicitDefault)
                return explicitDefault.Value;
            return globalPrefixes is not null && globalPrefixes.TryGetValue(string.Empty, out var globalDefault)
                ? globalDefault
                : string.Empty;
        }

        if (root.GetNamespaceOfPrefix(prefix) is { } declared)
            return declared.NamespaceName;
        return globalPrefixes is not null && globalPrefixes.TryGetValue(prefix, out var globalUri)
            ? globalUri
            : null;
    }

    private static bool ContainsQualifiedPrefixReference(string text, string prefix)
    {
        var search = prefix + ":";
        var index = 0;
        while ((index = text.IndexOf(search, index, StringComparison.Ordinal)) >= 0)
        {
            var after = index + search.Length;
            var validBefore = index == 0 || !IsXmlNameChar(text[index - 1]);
            var validAfter = after < text.Length && (char.IsLetter(text[after]) || text[after] == '_');
            if (validBefore && validAfter)
                return true;
            index = after;
        }
        return false;
    }

    private static bool IsXmlNameChar(char ch) =>
        char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' or ':';

    private static string DetectNewLine(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
                return i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : "\r";
            if (text[i] == '\n')
                return "\n";
        }
        return "\r\n";
    }

    private static string ReindentElement(string rawElement, string sourceLeadingIndent,
        string targetChildIndent, string targetNewLine)
    {
        var lines = SplitLines(rawElement);
        if (lines.Count <= 1)
            return rawElement;

        var builder = new StringBuilder(rawElement.Length + lines.Count * targetChildIndent.Length);
        builder.Append(lines[0]);
        for (var i = 1; i < lines.Count; i++)
        {
            builder.Append(targetNewLine);
            var line = lines[i];
            if (IsAllWhitespace(line))
                continue;

            if (sourceLeadingIndent.Length > 0 && line.StartsWith(sourceLeadingIndent, StringComparison.Ordinal))
            {
                builder.Append(targetChildIndent);
                builder.Append(line, sourceLeadingIndent.Length, line.Length - sourceLeadingIndent.Length);
            }
            else
            {
                var strip = 0;
                while (strip < sourceLeadingIndent.Length && strip < line.Length &&
                       char.IsWhiteSpace(line[strip]))
                    strip++;
                builder.Append(targetChildIndent);
                builder.Append(line, strip, line.Length - strip);
            }
        }
        return builder.ToString();
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                lines.Add(text.Substring(start, i - start));
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                start = i + 1;
            }
            else if (text[i] == '\n')
            {
                lines.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        lines.Add(text.Substring(start));
        return lines;
    }

    private static bool IsAllWhitespace(string text)
    {
        for (var i = 0; i < text.Length; i++)
            if (!char.IsWhiteSpace(text[i])) return false;
        return true;
    }

    internal static (int Line, int Column) Position(XObject node)
    {
        var info = (IXmlLineInfo)node;
        return (info.LineNumber, info.LinePosition);
    }
}
