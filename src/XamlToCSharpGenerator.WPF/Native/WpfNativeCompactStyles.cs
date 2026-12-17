using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

// Compact declarations are compile-time syntax. WPF owns the resulting
// dependency property triggers, value conversion and setter precedence.
internal sealed partial class WpfNativeCompactStyles
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Tx = WpfXmlNamespaces.TypedXaml;
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XName Style = Tx + "Style";
    private static readonly XName Template = Tx + "Template";
    private static readonly XName When = Tx + "When";
    private static readonly XName Set = Tx + "Set";

    private readonly List<XElement> declarations = new();
    private Dictionary<(int, int), XElement>? setterDeclarations;
    private readonly ImmutableHashSet<string> ignored;

    internal bool ImplicitProperties { get; }

    internal WpfNativeCompactStyles(XElement root, ImmutableHashSet<string> ignored, bool implicitProperties,
        CancellationToken cancellationToken)
    {
        this.ignored = ignored;
        ImplicitProperties = implicitProperties;
        foreach (var element in root.DescendantsAndSelf())
        {
            // Ancestors come first. Normalize only direct shorthand children of a
            // recognized owner, keeping the original XML objects and line information.
            if (implicitProperties && element.Name.Namespace == Wpf &&
                IsImplicitDeclaration(element) && !element.AncestorsAndSelf().Any(Ignored))
                element.Name = Tx + element.Name.LocalName;
            if (element.Name.Namespace != Tx ||
                element.Name != Style && element.Name != Template && element.Name != When && element.Name != Set) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (element.AncestorsAndSelf().Any(Ignored)) continue;
            declarations.Add(element);
            if (element.Name == When && element.Parent is { } parent && parent.Name != Style && parent.Name != Template)
                inlineOwners[WpfBindingMigrationEdits.Position(parent)] = parent;
        }
    }

    private static bool IsImplicitDeclaration(XElement element) => element.Name.LocalName switch
    {
        "Style" => Properties(element).Any(a => WpfImplicitPropertyAliases.IsStyleSetter(a.Name.LocalName)) ||
            element.Elements().Any(child => child.Name == When || child.Name == Wpf + "When"),
        "Template" => true,
        "When" => element.Parent?.Name == Style || element.Parent?.Name == Template ||
            element.Attribute("Condition") is not null || element.Parent?.Name.Namespace == Wpf && !element.Parent.Name.LocalName.Contains("."),
        "Set" => element.Parent?.Name == When && element.Parent.Parent?.Name == Template,
        _ => false
    };

    private bool Ignored(XElement element) => element.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
        ignored.Contains(element.Name.NamespaceName);

    internal bool HasDeclarations => declarations.Count != 0;

    internal bool HasDeclarationAt(int line) =>
        declarations.Any(element => ((IXmlLineInfo)element).LineNumber == line);

    // Also used for design-time declarations and unprepared merged dictionaries.
    internal static XamlObjectNode NormalizeOwner(XamlObjectNode node, bool implicitProperties) =>
        (node.XmlNamespace == WpfXmlNamespaces.TypedXaml && node.XmlTypeName is "Style" or "Template") ||
        (implicitProperties && node.XmlNamespace == WpfXmlNamespaces.Presentation && node.XmlTypeName == "Template")
            ? node with
            {
                XmlNamespace = WpfXmlNamespaces.Presentation,
                XmlTypeName = node.XmlTypeName == "Style" ? "Style" : "ControlTemplate"
            }
            : node;

    internal static INamedTypeSymbol? ResolveTarget(XElement owner, BindingContext context)
    {
        if (owner.Attribute("TargetType") is not { } target) return null;
        var namespaces = context.XmlNamespaces;
        foreach (var declaration in owner.AncestorsAndSelf().Reverse().Attributes().Where(a => a.IsNamespaceDeclaration))
            namespaces = namespaces.SetItem(declaration.Name.Namespace == XNamespace.None ? "" : declaration.Name.LocalName,
                declaration.Value);
        return WpfNativeMarkupRewriter.ResolveTypeValue(target.Value, context.WithXmlNamespaces(namespaces));
    }

    // A nested template, style or resource starts a different name scope.
    internal static IEnumerable<XAttribute> TemplateNames(XElement template)
    {
        foreach (var child in template.Elements())
        {
            if (child.Name.Namespace == Tx || child.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
                child.Name.LocalName.EndsWith(".Resources", System.StringComparison.Ordinal) ||
                child.Name == Wpf + "Template" ||
                child.Name.LocalName is "Style" or "ResourceDictionary" or "DataTemplate" or "ControlTemplate" or
                    "HierarchicalDataTemplate" or "ItemsPanelTemplate") continue;
            if ((child.Attribute(Xaml + "Name") ?? child.Attribute("Name")) is { } name)
                yield return name;
            foreach (var descendant in TemplateNames(child)) yield return descendant;
        }
    }

    internal static IEnumerable<(string Name, INamedTypeSymbol Type)> NamedTargets(XElement template, BindingContext context)
    {
        foreach (var name in TemplateNames(template))
        {
            var child = name.Parent!;
            if (TypeResolver.ResolveTypeSymbol(child.Name.NamespaceName, child.Name.LocalName,
                    ImmutableArray<string>.Empty, context) is { } type &&
                WpfNativeTemplateBindings.IsVisualElement(type, context))
                yield return (name.Value, type);
        }
    }

    // Typed resources are checked before the compact declarations become WPF Setters.
    internal INamedTypeSymbol? SetterReceiver(XamlObjectNode node, XamlPropertyAssignment assignment, BindingContext context)
    {
        if (!HasDeclarations || assignment.XmlNamespace.Length != 0 ||
            node.XmlTypeName is not ("Style" or "When" or "Set")) return null;
        if (setterDeclarations is null)
        {
            setterDeclarations = new();
            foreach (var declaration in declarations)
                if (declaration.Name != Template)
                    setterDeclarations[WpfBindingMigrationEdits.Position(declaration)] = declaration;
        }
        if (!setterDeclarations.TryGetValue((node.Line, node.Column), out var element)) return null;
        if (element.Name == Style && assignment.PropertyName is "BasedOn" or "TargetType") return null;
        if (element.Name == Set)
        {
            if (element.Parent?.Parent is not { } template || template.Name != Template) return null;
            var name = (string?)element.Attribute("TargetName");
            return NamedTargets(template, context).FirstOrDefault(pair => pair.Name == name).Type;
        }
        var owner = element.Name == When ? element.Parent : element;
        return owner is null ? null : inlineTargets.TryGetValue(owner, out var inline) ? inline : ResolveTarget(owner, context);
    }

    internal static bool IsCondition(INamedTypeSymbol type, string name, BindingContext context) =>
        TypeMemberFinder.FindProperty(type, name)?.Type.SpecialType == SpecialType.System_Boolean &&
        WpfNativeStyleScope.FindDependencyProperty(type, name, context) is not null;

    internal static bool CanSet(INamedTypeSymbol type, string name, BindingContext context) =>
        name is not ("Name" or "Style") &&
        TypeMemberFinder.FindProperty(type, name)?.SetMethod?.DeclaredAccessibility == Accessibility.Public &&
        WpfNativeStyleScope.FindDependencyProperty(type, name, context) is not null;

    internal void Apply(BindingContext context)
    {
        // Check placement before replacing any parent or moving a child.
        foreach (var element in declarations)
        {
            if (element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
                Report(element, "Use attributes or child elements instead of text in tx:" + element.Name.LocalName + ".", context);
            if (element.Name == When || element.Name == Set)
                foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != XNamespace.None))
                    Report(attribute, "Use unqualified property names in tx:" + element.Name.LocalName + ".", context);
            if (element.Name == When && element.Parent?.Name != Style && element.Parent?.Name != Template &&
                (element.Parent is null || !inlineTargets.ContainsKey(element.Parent)))
                Report(element, "tx:When must be directly inside a visual element, tx:Style or tx:Template.", context);
            if (element.Name == Set && (element.Parent?.Name != When || element.Parent.Parent?.Name != Template))
                Report(element, "tx:Set requires a tx:When inside tx:Template.", context);
        }
        foreach (var entry in inlineTargets) ExpandInline(entry.Key, entry.Value, context);
        foreach (var element in declarations.Where(e => e.Name == Style || e.Name == Template))
            Expand(element, context);
    }

    private void Expand(XElement owner, BindingContext context)
    {
        var template = owner.Name == Template;
        var target = ResolveTarget(owner, context);
        if (target is null)
        {
            Report(owner.Attribute("TargetType") ?? (XObject)owner,
                "tx:" + owner.Name.LocalName + " requires a resolvable TargetType.", context);
            return;
        }
        var triggers = new XElement(Wpf + (template ? "ControlTemplate.Triggers" : "Style.Triggers"));
        var children = owner.Elements().Where(child => child.Name != When && !Ignored(child)).ToArray();
        if (template && children.Length != 1)
            Report(owner, "tx:Template requires one visual root and optional tx:When children.", context);
        if (!template)
            foreach (var child in children)
                if (child.Name != Wpf + "Setter")
                    Report(child, "tx:Style accepts WPF Setter and tx:When children.", context);

        var setters = new List<XElement>();
        foreach (var attribute in Properties(owner).ToArray())
        {
            if (attribute.Name == "TargetType" || !template && attribute.Name == "BasedOn") continue;
            if (template)
                Report(attribute, "Use tx:When to set template properties.", context);
            else AddSetter(setters, target, attribute, null, context);
            attribute.Remove();
        }
        if (setters.Count != 0) owner.AddFirst(setters);
        ILookup<string, INamedTypeSymbol>? names = null;
        foreach (var when in owner.Elements(When).ToArray())
        {
            var attributes = Properties(when).ToArray();
            // XAML formatters may reorder attributes. Never infer the condition from position.
            var conditions = attributes.Where(a => IsCondition(target, a.Name.LocalName, context)).ToArray();
            if (conditions.Length != 1)
            {
                Report(conditions.Skip(1).FirstOrDefault() ?? attributes.FirstOrDefault() ?? (XObject)when,
                    "tx:When requires exactly one Boolean dependency property on " + target.Name + " as the condition.", context);
                continue;
            }
            var condition = conditions[0];
            if (!bool.TryParse(condition.Value, out _))
                Report(condition, "Use True or False for the tx:When condition.", context);
            var values = new List<XElement>();
            foreach (var attribute in attributes.Where(a => a != condition)) AddSetter(values, target, attribute, null, context);
            foreach (var set in when.Elements())
            {
                if (set.Name != Set || !template || set.HasElements)
                {
                    Report(set, "Only tx:Set inside a template condition can target a named element.", context);
                    continue;
                }
                names ??= NamedTargets(owner, context).ToLookup(entry => entry.Name, entry => entry.Type);
                var name = set.Attribute("TargetName");
                var matches = name is null ? null : names[name.Value].ToArray();
                if (matches is not { Length: 1 })
                {
                    Report(name ?? (XObject)set, "tx:Set requires one matching TargetName in this template.", context);
                    continue;
                }
                var properties = Properties(set).Where(a => a != name).ToArray();
                if (properties.Length == 0) Report(set, "tx:Set requires at least one setter.", context);
                foreach (var property in properties) AddSetter(values, matches[0], property, name, context);
            }
            if (values.Count == 0 && !when.HasElements)
                Report(when, "tx:When requires at least one setter after the condition.", context);
            foreach (var attribute in attributes) attribute.Remove();
            when.Name = Wpf + "Trigger";
            when.Add(new XAttribute("Property", condition.Name.LocalName), Value(condition));
            when.ReplaceNodes(values);
            when.Remove();
            triggers.Add(when);
        }
        owner.Name = Wpf + (template ? "ControlTemplate" : "Style");
        if (triggers.HasElements) owner.Add(triggers);
    }

    private static IEnumerable<XAttribute> Properties(XElement element) =>
        element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None);

    private static void AddSetter(List<XElement> setters, INamedTypeSymbol receiver, XAttribute attribute,
        XAttribute? name, BindingContext context)
    {
        if (!CanSet(receiver, attribute.Name.LocalName, context))
        {
            Report(attribute, "Cannot set '" + attribute.Name.LocalName + "' on " + receiver.Name +
                ". Use a writable dependency property.", context);
            return;
        }
        var setter = new XElement(Wpf + "Setter", new XAttribute("Property", attribute.Name.LocalName), Value(attribute));
        NativeXamlSourceMap.CopyOrigin(attribute, setter);
        if (name is not null)
        {
            setter.Add(new XAttribute(name));
            foreach (var declaration in name.Parent!.Attributes().Where(a => a.IsNamespaceDeclaration))
                setter.Add(new XAttribute(declaration));
        }
        setters.Add(setter);
    }

    private static XAttribute Value(XAttribute attribute)
    {
        var value = new XAttribute("Value", attribute.Value);
        NativeXamlSourceMap.CopyOrigin(attribute, value);
        return value;
    }

    private static void Report(XObject source, string message, BindingContext context)
    {
        var info = (IXmlLineInfo)source;
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message, context.Document.FilePath,
            info.LineNumber, info.LinePosition, true));
    }
}
