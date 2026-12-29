using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace TypedXaml.Wpf.Core.Framework;

/// <summary>Recognizes whether saved or unsaved XAML should participate in Native automatic selection.</summary>
internal sealed class WpfNativeXamlDiscovery
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string PresentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string BlendNamespace = "http://schemas.microsoft.com/expression/blend/2008";
    private const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private readonly Dictionary<string, string> globalPrefixes;
    private readonly bool hasGlobalTypedAlias;
    private readonly bool implicitProperties;
    private readonly bool implicitExtensions;
    private readonly bool compact;

    /// <summary>Uses the project-wide prefix aliases applied by Native page selection.</summary>
    internal WpfNativeXamlDiscovery(string? aliases, bool implicitProperties = false, bool implicitExtensions = false, bool compact = false)
    {
        this.implicitProperties = implicitProperties;
        this.implicitExtensions = implicitExtensions;
        this.compact = compact;
        globalPrefixes = WpfGlobalXmlnsPrefixes.Parse(aliases);
        if (compact && !globalPrefixes.ContainsKey("tx")) globalPrefixes.Add("tx", "urn:typed-xaml");
        hasGlobalTypedAlias = globalPrefixes.Values.Any(uri => IsTypedXamlSignalNamespace(uri) || IsDataTypeNamespace(uri));
    }

    /// <summary>Checks a complete editor snapshot without changing the project's saved page membership.</summary>
    internal bool IsAutomaticCandidate(string source, bool isApplication, out bool isResourceDictionary, out bool hasClass,
        string? path = null, Func<string, bool>? hasCompanion = null)
    {
        isResourceDictionary = false;
        hasClass = false;
        using var reader = new XmlTextReader(new StringReader(source))
            { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            reader.MoveToContent();
            var attributes = ReadAttributes(reader);
            isResourceDictionary = !isApplication && IsPresentationResourceDictionary(reader.Name, attributes);
            hasClass = attributes.Keys.Any(name => IsClassAttribute(name, attributes));
            var infer = !hasClass && !isApplication && CanInferClass(reader.Name, attributes);
            if (infer && path is not null && hasCompanion?.Invoke(path) == true) return true;
            return (hasClass || isResourceDictionary || infer) &&
                HasTypedXamlSignal(reader, allowCustomGridPlacement: !infer);
        }
        catch (XmlException)
        {
            // Without a readable root, leave ordinary XAML syntax diagnostics to its editor.
            return false;
        }
    }

    internal bool CanInferClass(string name, Dictionary<string, string> attributes)
    {
        if (!compact) return false;
        var colon = name.IndexOf(':');
        return name.Substring(colon + 1) is "Window" or "UserControl" or "Page" &&
            ResolveRootNamespace(colon < 0 ? "" : name.Substring(0, colon), attributes) == PresentationNamespace;
    }

    internal bool IsClassAttribute(string name, Dictionary<string, string> attributes)
    {
        var colon = name.IndexOf(':');
        return colon > 0 && name.Substring(colon + 1) == "Class" &&
            ResolveRootNamespace(name.Substring(0, colon), attributes) is
                XamlNamespace or "http://schemas.microsoft.com/winfx/2009/xaml";
    }

    internal bool IsPresentationResourceDictionary(string name, Dictionary<string, string> attributes)
    {
        var colon = name.IndexOf(':');
        var prefix = colon < 0 ? string.Empty : name.Substring(0, colon);
        return name.Substring(colon + 1) == "ResourceDictionary" &&
            ResolveRootNamespace(prefix, attributes) is
                PresentationNamespace or "clr-namespace:System.Windows;assembly=PresentationFramework";
    }

    private string? ResolveRootNamespace(string prefix, Dictionary<string, string> attributes)
    {
        if (attributes.TryGetValue(prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix, out var uri) ||
            globalPrefixes.TryGetValue(prefix, out uri))
            return uri;

        return prefix switch
        {
            "" => PresentationNamespace,
            "x" => XamlNamespace,
            _ => null
        };
    }

    private static bool IsTypedXamlSignalNamespace(string? uri) =>
        uri is "urn:typed-xaml" or "urn:wxsg" ||
        uri?.StartsWith("urn:typed-xaml?", StringComparison.Ordinal) == true ||
        uri?.StartsWith("urn:wxsg?", StringComparison.Ordinal) == true;

    private static bool IsDataTypeNamespace(string? uri) =>
        uri is XamlNamespace or "urn:typed-xaml:scope" or "urn:wxsg:scope";

    internal bool HasTypedXamlSignal(XmlReader reader, bool allowCustomGridPlacement = true)
    {
        var authoredNamespaces = new XmlNamespaceManager(reader.NameTable);
        authoredNamespaces.AddNamespace("x", XamlNamespace);
        authoredNamespaces.AddNamespace(string.Empty, PresentationNamespace);
        // Keep the existing selection rules independent from project-only aliases and
        // the conservative compatibility boundaries of the new project alias signals.
        var useProjectNamespaces = hasGlobalTypedAlias || (implicitProperties || implicitExtensions) && globalPrefixes.Count != 0;
        var namespaces = useProjectNamespaces ? new XmlNamespaceManager(reader.NameTable) : authoredNamespaces;
        if (useProjectNamespaces)
        {
            namespaces.AddNamespace("x", XamlNamespace);
            namespaces.AddNamespace(string.Empty, PresentationNamespace);
            foreach (var entry in globalPrefixes)
                if (entry.Key is not ("xml" or "xmlns"))
                    namespaces.AddNamespace(entry.Key, entry.Value);
        }
        try
        {
            var scopes = new Stack<(HashSet<string>? Ignored, bool GridChildren, bool Style)>();
            scopes.Push((null, false, false));
            var ignoredDepth = int.MaxValue;
            do
            {
                if (reader.NodeType == XmlNodeType.EndElement)
                {
                    authoredNamespaces.PopScope();
                    if (useProjectNamespaces) namespaces.PopScope();
                    scopes.Pop();
                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element) continue;
                authoredNamespaces.PushScope();
                if (useProjectNamespaces) namespaces.PushScope();

                var (ignored, gridChild, styleChild) = scopes.Peek();
                List<KeyValuePair<string, string>>? ignorableDeclarations = null;

                // Any alias for Typed XAML can select the file. Route retired
                // declarations to the compiler so it can report the upgrade error.
                while (reader.MoveToNextAttribute())
                {
                    var name = reader.Name;
                    if ((hasGlobalTypedAlias || implicitProperties || implicitExtensions) && name.EndsWith(":Ignorable", StringComparison.Ordinal))
                    {
                        ignorableDeclarations ??= new List<KeyValuePair<string, string>>();
                        ignorableDeclarations.Add(new KeyValuePair<string, string>(name.Substring(0, name.IndexOf(':')), reader.Value));
                    }
                    if (name != "xmlns" && !name.StartsWith("xmlns:", StringComparison.Ordinal)) continue;
                    var uri = reader.Value;
                    if (IsTypedXamlSignalNamespace(uri)) return true;
                    if (name is "xmlns:xml" or "xmlns:xmlns") continue;
                    var prefix = name == "xmlns" ? string.Empty : name.Substring("xmlns:".Length);
                    authoredNamespaces.AddNamespace(prefix, uri);
                    if (useProjectNamespaces) namespaces.AddNamespace(prefix, uri);
                }

                // Resolve mc:Ignorable tokens where the directive is declared, after
                // installing its local aliases. A descendant's alias cannot reinterpret them.
                if (ignorableDeclarations is not null)
                {
                    foreach (var declaration in ignorableDeclarations)
                    {
                        if (namespaces.LookupNamespace(declaration.Key) != CompatibilityNamespace) continue;
                        ignored = ignored is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(ignored, StringComparer.Ordinal);
                        foreach (var prefix in declaration.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                            if (namespaces.LookupNamespace(prefix) is { } uri && uri is not (PresentationNamespace or XamlNamespace))
                                ignored.Add(uri);
                    }
                }

                reader.MoveToElement();
                var elementColon = reader.Name.IndexOf(':');
                var elementPrefix = elementColon < 0 ? string.Empty : reader.Name.Substring(0, elementColon);
                var elementNamespace = namespaces.LookupNamespace(elementPrefix);
                if (reader.Depth <= ignoredDepth) ignoredDepth = int.MaxValue;
                if (ignoredDepth == int.MaxValue &&
                    (elementNamespace == BlendNamespace || elementNamespace is not null && ignored?.Contains(elementNamespace) == true))
                    ignoredDepth = reader.Depth;
                var canUseProjectAlias = hasGlobalTypedAlias && ignoredDepth == int.MaxValue;
                if (canUseProjectAlias && IsTypedXamlSignalNamespace(elementNamespace)) return true;

                // A compact class-backed view can omit either standard declaration even without bindings.
                if (compact && reader.Depth == 0 && elementNamespace == PresentationNamespace &&
                    ((elementPrefix.Length == 0 && reader.GetAttribute("xmlns") is null) ||
                     (reader.GetAttribute("x:Class") is not null && reader.GetAttribute("xmlns:x") is null) ||
                     (reader.Name.Substring(elementColon + 1) is "Window" or "Page" or "UserControl" &&
                      reader.GetAttribute("DataType") is not null))) return true;

                // An unqualified extension resolves in the default namespace, even on a prefixed control.
                var canUseImplicitExtension = implicitExtensions && ignoredDepth == int.MaxValue &&
                    namespaces.DefaultNamespace == PresentationNamespace;
                var canUseImplicit = implicitProperties && ignoredDepth == int.MaxValue;
                var control = canUseImplicit ? reader.Name.Substring(elementColon + 1) : null;
                if (elementNamespace != PresentationNamespace && elementNamespace != (control == "Window"
                        ? "clr-namespace:System.Windows;assembly=PresentationFramework"
                        : "clr-namespace:System.Windows.Controls;assembly=PresentationFramework"))
                    control = null;
                var style = elementNamespace == PresentationNamespace && control == "Style";
                if (elementNamespace == PresentationNamespace &&
                    (control is "Template" or "Column" || control == "When" && (styleChild || reader.GetAttribute("Condition") is not null))) return true;
                scopes.Push((ignored, control == "Grid" || gridChild && control == "Grid.Children", style));

                while (reader.MoveToNextAttribute())
                {
                    var name = reader.Name;
                    if (name == "xmlns" || name.StartsWith("xmlns:", StringComparison.Ordinal)) continue;
                    var colon = name.IndexOf(':');
                    // Discovery is lexical. Only the compiler can prove actual control and member identity.
                    if (style && colon < 0 && WpfImplicitPropertyAliases.IsStyleSetter(name)) return true;
                    if (canUseImplicit && colon < 0 && WpfImplicitPropertyAliases.OptionalControlProperty(name, control) is not null)
                        return true;
                    if (canUseImplicit && colon < 0 && WpfImplicitPropertyAliases.GetOwner(name, control) is { } owner &&
                        (WpfImplicitPropertyAliases.IsGridPlacement(name)
                            // A custom control can own a real Row or Column property in stock XAML.
                            ? gridChild && (control is not null || allowCustomGridPlacement)
                            : (owner != "Scope" || reader.Depth == 0) && WpfImplicitPropertyAliases.MatchesOwner(name, owner, control)))
                        return true;
                    var prefix = colon > 0 ? name.Substring(0, colon) : null;
                    var uri = prefix is null ? null : namespaces.LookupNamespace(prefix);
                    if (canUseProjectAlias && IsTypedXamlSignalNamespace(uri)) return true;
                    if (prefix is not null && name.Substring(colon + 1) == "DataType" &&
                        (IsDataTypeNamespace(authoredNamespaces.LookupNamespace(prefix)) || canUseProjectAlias && IsDataTypeNamespace(uri)))
                        return true;

                    // Foreign attribute content may be design-only or ignorable metadata.
                    var projectMarkupNamespaces = canUseProjectAlias && (colon < 0 || uri == PresentationNamespace) ? namespaces : null;
                    var allowBare = canUseImplicitExtension && uri is not (BlendNamespace or CompatibilityNamespace) &&
                        (uri is null || ignored?.Contains(uri) != true);
                    if (HasMarkupSignal(reader.Value, authoredNamespaces, projectMarkupNamespaces, allowBare)) return true;
                }

                reader.MoveToElement();
                if (reader.IsEmptyElement)
                {
                    authoredNamespaces.PopScope();
                    if (useProjectNamespaces) namespaces.PopScope();
                    scopes.Pop();
                }
            }
            while (reader.Read());
        }
        catch (XmlException)
        {
            // Unless a signal has already selected the file, leave parse diagnostics to WPF.
        }
        return false;
    }

    internal static bool IsImplicitExtensionName(string name) => name is "Bind" or "Call" or "Handler" or "Visible" or "Loc";

    // This is an automatic-selection signal. The compiler owns parsing and validation.
    private static bool HasMarkupSignal(string attribute, XmlNamespaceManager authoredNamespaces,
        XmlNamespaceManager? projectNamespaces, bool allowBare)
    {
        var hasTypeHint = attribute.IndexOf(":DataType", StringComparison.Ordinal) >= 0;
        if (projectNamespaces is null && !hasTypeHint && !allowBare) return false;
        var value = attribute.Trim();
        if (value.Length < 3 || value[0] != '{' || value[value.Length - 1] != '}') return false;

        var start = 1;
        while (start < value.Length && char.IsWhiteSpace(value[start])) start++;
        var end = start;
        while (end < value.Length && !char.IsWhiteSpace(value[end]) && value[end] is not (',' or '}')) end++;
        var head = value.Substring(start, end - start);
        if (allowBare && attribute[0] == '{' && IsImplicitExtensionName(head)) return true;
        var prefixEnd = head.IndexOf(':');
        var prefix = prefixEnd < 0 ? string.Empty : head.Substring(0, prefixEnd);
        var name = prefixEnd < 0 ? head : head.Substring(prefixEnd + 1);
        if (attribute[0] == '{' && prefixEnd > 0 && IsTypedXamlSignalNamespace(projectNamespaces?.LookupNamespace(prefix))) return true;
        if (!hasTypeHint || name is not ("Binding" or "BindingExtension") ||
            authoredNamespaces.LookupNamespace(prefix) != PresentationNamespace)
            return false;

        var argumentStart = end;
        var nesting = 0;
        var quote = '\0';
        for (var index = end; index < value.Length - 1; index++)
        {
            var current = value[index];
            if (current == '\\') { index++; continue; }
            if (quote != '\0')
            {
                if (current == quote) quote = '\0';
                continue;
            }
            if (current is '\'' or '"') quote = current;
            else if (current is '{' or '[' or '(') nesting++;
            else if (current is '}' or ']' or ')') nesting--;
            else if (nesting == 0 && current == ',') argumentStart = index + 1;
            else if (nesting == 0 && current == '=')
            {
                var option = value.Substring(argumentStart, index - argumentStart).Trim();
                var colon = option.IndexOf(':');
                if (colon > 0 && option.Substring(colon + 1) == "DataType" &&
                    authoredNamespaces.LookupNamespace(option.Substring(0, colon)) == XamlNamespace)
                    return true;
            }
        }
        return false;
    }

    internal static Dictionary<string, string> ReadAttributes(XmlReader reader)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.MoveToNextAttribute()) result[reader.Name] = reader.Value;
        reader.MoveToElement();
        return result;
    }
}
