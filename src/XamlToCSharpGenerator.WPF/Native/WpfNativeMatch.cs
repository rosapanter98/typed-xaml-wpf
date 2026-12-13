using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Compiles conditional templates on an owned stock ContentControl.</summary>
internal sealed class WpfNativeMatch
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Typed = WpfXmlNamespaces.TypedXaml;
    private static readonly XName CasesName = Typed + "Match.Cases";
    private static readonly XName CaseName = Typed + "Case";
    private static readonly XName DefaultName = Typed + "Default";
    private static readonly MarkupExpressionParser Parser = new();
    private readonly Dictionary<(int Line, int Column), XElement> declarations = new();
    private readonly Dictionary<(int Line, int Column), Match> matches = new();
    private readonly HashSet<(int Line, int Column)> templateResources = new();
    private readonly List<(XObject Source, string Message)> errors = new();

    internal WpfNativeMatch(XElement root, ImmutableHashSet<string> ignoredNamespaces, CancellationToken cancellationToken)
    {
        foreach (var collection in root.DescendantsAndSelf(CasesName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!collection.AncestorsAndSelf().Any(element =>
                    element.Name.NamespaceName == WpfXmlNamespaces.BlendDesign || ignoredNamespaces.Contains(element.Name.NamespaceName)))
                declarations.Add(Position(collection), collection);
        }
    }

    internal static bool IsBranchObject(XamlObjectNode node) =>
        node.XmlNamespace == WpfXmlNamespaces.TypedXaml && node.XmlTypeName is "Case" or "Default";

    internal XamlDocumentModel Normalize(XamlDocumentModel document, CancellationToken cancellationToken)
    {
        if (declarations.Count == 0) return document;
        var root = NormalizeNode(document.RootObject);
        foreach (var element in declarations.Values)
            errors.Add((element, "Use tx:Match.Cases directly on a stock WPF ContentControl."));
        return document with { RootObject = root };

        XamlObjectNode NormalizeNode(XamlObjectNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rewritten = node with
            {
                ConstructorArguments = node.ConstructorArguments.Select(NormalizeNode).ToImmutableArray(),
                ChildObjects = node.ChildObjects.Select(NormalizeNode).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Select(property => property with
                {
                    ObjectValues = property.ObjectValues.Select(NormalizeNode).ToImmutableArray()
                }).ToImmutableArray()
            };
            var related = rewritten.PropertyElements.Where(property =>
                declarations.ContainsKey((property.Line, property.Column))).ToArray();
            if (related.Length == 0) return rewritten;

            var first = related[0];
            var collection = declarations[(first.Line, first.Column)];
            foreach (var property in related)
                declarations.Remove((property.Line, property.Column));
            if (related.Length != 1)
            {
                errors.Add((collection, "Specify tx:Match.Cases only once on a ContentControl."));
                return rewritten;
            }
            if (!TryNormalizeMatch(rewritten, first, collection, document.XmlNamespaces, out var style))
                return rewritten;
            return rewritten with
            {
                PropertyElements = rewritten.PropertyElements.Select(property => ReferenceEquals(property, first)
                    ? property with
                    {
                        PropertyName = "ContentControl.Style",
                        XmlNamespace = WpfXmlNamespaces.Presentation,
                        ObjectValues = ImmutableArray.Create(style!)
                    }
                    : property).ToImmutableArray()
            };
        }
    }

    internal void ReportDeclarations(BindingContext context)
    {
        foreach (var (source, message) in errors)
            Report(context, source, message);
    }

    internal bool RequiresNonNullResource(XamlPropertyAssignment assignment) =>
        templateResources.Contains((assignment.Line, assignment.Column));

    internal bool Bind(XamlObjectNode node, BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        if (!matches.TryGetValue((node.Line, node.Column), out var match)) return true;
        if (context.DataType is null)
        {
            Report(context, match.Collection, "tx:Match requires a resolvable DataContext type on the host or its surrounding scope.");
            return true;
        }

        var conditionContext = context.WithCompiledBindings().WithoutElementNames();
        var evaluated = true;
        foreach (var branch in match.Cases)
        {
            var when = branch.When!;
            var (line, column) = Position(when);
            var assignment = new XamlPropertyAssignment("When", "", when.Value, false, line, column);
            try
            {
                if (WpfExpressionBinding.TryBindDeclarativeTrigger(assignment, conditionContext, branch.Code!, out var expression))
                    bindings.Add(new ResolvedPropertyAssignment(
                        PropertyName: "Binding", ValueExpression: expression, ClrPropertyOwnerTypeName: "global::System.Windows.DataTrigger",
                        ClrPropertyTypeName: "global::System.Windows.Data.BindingBase", Line: line, Column: column,
                        ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF",
                            PropertyOwnerTypeName: "global::System.Windows.DataTrigger", PropertyFieldName: null)));
                else
                    WpfExpressionBinding.Report(context, line, column, "A tx:Case requires a Boolean When expression.");
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                evaluated = false;
            }
        }
        return evaluated;
    }

    internal void Apply()
    {
        foreach (var match in matches.Values)
        {
            var collection = match.Collection;
            var host = collection.Parent!;
            host.SetAttributeValue("Content", "{" + Qualify(host, "Binding") + "}");
            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", Qualify(host, "ContentControl")));
            style.Add(match.Default is { } fallback
                ? TemplateSetter(fallback, preserveBranchNamespaces: true)
                : new XElement(Wpf + "Setter", new XAttribute("Property", "ContentTemplate"),
                    new XElement(Wpf + "Setter.Value", new XElement(Wpf + "DataTemplate", new XElement(Wpf + "Grid")))));
            var triggers = new XElement(Wpf + "Style.Triggers");
            // Later WPF triggers have higher priority for the same property.
            foreach (var branch in match.Cases.Reverse())
            {
                var trigger = branch.Element;
                var when = branch.When!;
                var binding = new XAttribute("Binding", when.Value);
                NativeXamlSourceMap.CopyOrigin(when, binding);
                when.Remove();
                var setter = TemplateSetter(branch, preserveBranchNamespaces: false);
                trigger.Remove();
                trigger.Name = Wpf + "DataTrigger";
                trigger.Add(binding, new XAttribute("Value", "True"), setter);
                triggers.Add(trigger);
            }
            style.Add(triggers);
            collection.Name = Wpf + "ContentControl.Style";
            collection.ReplaceNodes(style);
        }

        static string Qualify(XElement host, string name) =>
            host.GetDefaultNamespace() == Wpf || host.GetPrefixOfNamespace(Wpf) is not { Length: > 0 } prefix
                ? name : prefix + ":" + name;
    }

    private bool TryNormalizeMatch(XamlObjectNode host, XamlPropertyElement property, XElement collection,
        ImmutableDictionary<string, string> documentNamespaces, out XamlObjectNode? style)
    {
        style = null;
        var element = collection.Parent;
        if (host.XmlNamespace != WpfXmlNamespaces.Presentation || host.XmlTypeName != "ContentControl" ||
            element is null || element.Name != Wpf + "ContentControl" || Position(element) != (host.Line, host.Column) ||
            host.Condition is not null || host.FactoryMethod is not null || !host.ConstructorArguments.IsDefaultOrEmpty)
            return Fail(collection, "Use tx:Match.Cases directly on a stock WPF ContentControl.");
        if (property.Condition is not null || collection.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration) ||
            HasText(collection))
            return Fail(collection, "tx:Match.Cases accepts direct tx:Case children and one optional tx:Default.");
        if (element.Attributes().Any(attribute => IsOwnedProperty(attribute.Name) ||
                WpfNativeDeferredLoad.IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName)) ||
            element.Elements().Any(child => child != collection && child.Name.NamespaceName != WpfXmlNamespaces.BlendDesign &&
                (IsOwnedProperty(child.Name) || !child.Name.LocalName.Contains("."))) ||
            !host.ChildObjects.IsDefaultOrEmpty || HasText(element))
            return Fail(collection, "tx:Match owns the host's Style, Template, and Content settings. Remove authored content or tx:ContentControl.Load on the same host.");

        var branches = ImmutableArray.CreateBuilder<Branch>();
        var triggers = ImmutableArray.CreateBuilder<XamlObjectNode>();
        Branch? fallback = null;
        XamlObjectNode? fallbackSetter = null;
        var physicalBranches = collection.Elements().ToDictionary(Position);
        if (physicalBranches.Count != property.ObjectValues.Length)
            return Fail(collection, "tx:Match.Cases accepts direct tx:Case children and one optional tx:Default.");

        foreach (var model in property.ObjectValues)
        {
            if (!physicalBranches.TryGetValue((model.Line, model.Column), out var original) ||
                original.Name != CaseName && original.Name != DefaultName)
                return Fail(collection, "tx:Match.Cases accepts direct tx:Case children and one optional tx:Default.");
            if (fallback is not null)
                return Fail(original, "A single optional tx:Default must be the last branch in tx:Match.Cases.");
            if (!TryReadBranch(original, model, documentNamespaces, out var branch, out var setter))
                return false;
            if (branch!.When is null)
            {
                fallback = branch;
                fallbackSetter = setter;
            }
            else
            {
                branches.Add(branch);
                triggers.Add(StockNode("DataTrigger", model.XmlNamespaces, children: ImmutableArray.Create(setter!),
                    line: model.Line, column: model.Column));
            }
        }
        if (branches.Count == 0)
            return Fail(collection, "tx:Match.Cases requires at least one tx:Case.");

        var namespaces = host.XmlNamespaces ?? documentNamespaces;
        var typeName = namespaces.TryGetValue("", out var defaultNamespace) && defaultNamespace == WpfXmlNamespaces.Presentation
            ? "ContentControl"
            : namespaces.Where(item => item.Value == WpfXmlNamespaces.Presentation).Select(item => item.Key)
                .OrderBy(prefix => prefix, StringComparer.Ordinal).FirstOrDefault() is { Length: > 0 } prefix
                ? prefix + ":ContentControl" : "ContentControl";
        style = StockNode("Style", namespaces,
            attributes: ImmutableArray.Create(new XamlPropertyAssignment("TargetType", "", typeName, false, 0, 0)),
            children: fallbackSetter is null ? ImmutableArray<XamlObjectNode>.Empty : ImmutableArray.Create(fallbackSetter),
            properties: ImmutableArray.Create(StockProperty("Style.Triggers", triggers.ToImmutable().Reverse().ToImmutableArray(), namespaces)));
        var cases = branches.ToImmutable();
        matches.Add((host.Line, host.Column), new Match(collection, cases, fallback));
        foreach (var branch in cases)
            if (branch.Resource is { } resource) templateResources.Add(Position(resource));
        if (fallback?.Resource is { } defaultResource) templateResources.Add(Position(defaultResource));
        return true;
    }

    private bool TryReadBranch(XElement original, XamlObjectNode model, ImmutableDictionary<string, string> documentNamespaces,
        out Branch? result, out XamlObjectNode? setter)
    {
        result = null;
        setter = null;
        var isCase = original.Name == CaseName;
        var when = original.Attribute("When");
        var resource = original.Attribute("Template");
        if (isCase != (when is not null) ||
            original.Attributes().Any(attribute => attribute != when && attribute != resource && !attribute.IsNamespaceDeclaration) ||
            HasText(original) || model.Condition is not null || !model.PropertyElements.IsDefaultOrEmpty ||
            !model.ConstructorArguments.IsDefaultOrEmpty)
            return Fail(original, "A tx:Case requires When; each tx:Case or tx:Default requires one template.");
        string? code = null;
        if (when is not null && !TryReadCode(when.Value, out code))
            return Fail(when, "tx:Case When requires a C# condition or the {= ...} shorthand.");

        var namespaces = model.XmlNamespaces ?? documentNamespaces;
        var attributes = ImmutableArray.CreateBuilder<XamlPropertyAssignment>();
        attributes.Add(new XamlPropertyAssignment("Property", "", "ContentTemplate", false, 0, 0));
        var properties = ImmutableArray<XamlPropertyElement>.Empty;
        XElement? template = null;
        if (resource is not null && !original.HasElements && IsTypedResource(resource.Value, namespaces))
        {
            var (line, column) = Position(resource);
            attributes.Add(new XamlPropertyAssignment("Value", "", resource.Value, false, line, column));
        }
        else if (resource is null && model.ChildObjects.Length == 1 && original.Elements().Count() == 1 &&
            original.Elements().First() is { } inline && inline.Name == Wpf + "DataTemplate" &&
            model.ChildObjects[0] is { XmlNamespace: WpfXmlNamespaces.Presentation, XmlTypeName: "DataTemplate" } templateModel)
        {
            template = inline;
            properties = ImmutableArray.Create(StockProperty("Setter.Value", ImmutableArray.Create(templateModel), namespaces));
        }
        else
            return Fail(resource ?? (XObject)original, "A Match template must be one inline WPF DataTemplate or Template=\"{tx:Resource Key}\".");

        setter = StockNode("Setter", namespaces, attributes.ToImmutable(), properties: properties);
        result = new Branch(original, when, code, resource, template);
        return true;
    }

    private bool Fail(XObject source, string message)
    {
        errors.Add((source, message));
        return false;
    }

    private static XElement TemplateSetter(Branch branch, bool preserveBranchNamespaces)
    {
        var setter = new XElement(Wpf + "Setter", new XAttribute("Property", "ContentTemplate"));
        if (preserveBranchNamespaces)
            setter.Add(branch.Element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration)
                .Select(attribute => new XAttribute(attribute)));
        if (branch.Resource is { } resource)
        {
            var value = new XAttribute("Value", resource.Value);
            NativeXamlSourceMap.CopyOrigin(resource, value);
            resource.Remove();
            setter.Add(value);
        }
        else
        {
            var template = branch.Template!;
            template.Remove();
            setter.Add(new XElement(Wpf + "Setter.Value", template));
        }
        return setter;
    }

    private static XamlObjectNode StockNode(string name, ImmutableDictionary<string, string>? namespaces,
        ImmutableArray<XamlPropertyAssignment> attributes = default, ImmutableArray<XamlObjectNode> children = default,
        ImmutableArray<XamlPropertyElement> properties = default, int line = 0, int column = 0) =>
        new(WpfXmlNamespaces.Presentation, name, Key: null, Name: null, FieldModifier: null, DataType: null,
            CompileBindings: null, FactoryMethod: null, TypeArguments: ImmutableArray<string>.Empty, ArrayItemType: null,
            ConstructorArguments: ImmutableArray<XamlObjectNode>.Empty, TextContent: null,
            PropertyAssignments: attributes.IsDefault ? ImmutableArray<XamlPropertyAssignment>.Empty : attributes,
            ChildObjects: children.IsDefault ? ImmutableArray<XamlObjectNode>.Empty : children,
            PropertyElements: properties.IsDefault ? ImmutableArray<XamlPropertyElement>.Empty : properties,
            Line: line, Column: column) { XmlNamespaces = namespaces };

    private static XamlPropertyElement StockProperty(string name, ImmutableArray<XamlObjectNode> children,
        ImmutableDictionary<string, string>? namespaces) =>
        new(name, WpfXmlNamespaces.Presentation, children, Line: 0, Column: 0) { XmlNamespaces = namespaces };

    private static bool IsTypedResource(string value, ImmutableDictionary<string, string> namespaces) =>
        Parser.TryParseMarkupExtension(value.Trim(), out var markup) &&
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var name) &&
        name == "Resource" && namespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    private static bool IsOwnedProperty(XName name)
    {
        if (name.Namespace != XNamespace.None && name.Namespace != Wpf &&
            !(XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(name.NamespaceName, out var clrNamespace, out var assembly) &&
              clrNamespace is "System.Windows" or "System.Windows.Controls" &&
              (assembly is null || assembly is "PresentationFramework" or "PresentationCore"))) return false;
        var member = XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name.LocalName, out _, out var selected)
            ? selected : name.LocalName;
        return member is "Style" or "Template" or "Content" or "ContentTemplate" or "ContentTemplateSelector" or "ContentStringFormat";
    }

    private static bool TryReadCode(string value, out string code)
    {
        code = value.Trim();
        if (code.StartsWith("{", StringComparison.Ordinal))
        {
            if (!MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(code, out var inner) ||
                !inner.StartsWith("=", StringComparison.Ordinal)) return false;
            code = inner.Substring(1).Trim();
        }
        return code.Length != 0;
    }

    private static bool HasText(XElement element) =>
        element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value));

    private static void Report(BindingContext context, XObject source, string message)
    {
        var (line, column) = Position(source);
        var diagnostic = new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        if (source is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, new XamlPropertyAssignment(
                attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, false, line, column),
                new TextSpan(0, attribute.Value.Length));
    }

    private static (int Line, int Column) Position(XObject value)
    {
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);
    }

    private sealed record Branch(XElement Element, XAttribute? When, string? Code, XAttribute? Resource, XElement? Template);
    private sealed record Match(XElement Collection, ImmutableArray<Branch> Cases, Branch? Default);
}
