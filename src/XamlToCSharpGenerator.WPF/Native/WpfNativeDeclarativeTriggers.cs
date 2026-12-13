using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Normalizes typed trigger models and lowers admitted conditions to stock WPF DataTrigger markup.</summary>
internal sealed class WpfNativeDeclarativeTriggers
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XName Trigger = XName.Get("Trigger", WpfXmlNamespaces.TypedXaml);
    private readonly Dictionary<(int Line, int Column), XElement> authored = new();
    private readonly HashSet<(int Line, int Column)> visited = new();
    private readonly List<XAttribute> lowered = new();

    internal WpfNativeDeclarativeTriggers(XElement root, ImmutableHashSet<string> ignoredNamespaces,
        CancellationToken cancellationToken)
    {
        foreach (var element in root.DescendantsAndSelf(Trigger))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!element.AncestorsAndSelf().Any(ancestor =>
                    ancestor.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
                    ignoredNamespaces.Contains(ancestor.Name.NamespaceName)))
                authored.Add(Position(element), element);
        }
    }

    internal XamlDocumentModel Normalize(XamlDocumentModel document, WpfNativeCompactStyles compactStyles)
    {
        if (authored.Count == 0 && !compactStyles.HasDeclarations) return document;
        // Normalize the semantic identity before the resource lookup indexes
        // parents. WPF's existing trigger Setter rules can then resolve the
        // owning Style and selected dependency property.
        return document with { RootObject = NormalizeNode(document.RootObject) };

        XamlObjectNode NormalizeNode(XamlObjectNode node)
        {
            var isTrigger = IsDeclared(node);
            if (compactStyles.HasDeclarations) node = WpfNativeCompactStyles.NormalizeOwner(node, compactStyles.ImplicitProperties);
            return node with
            {
                XmlTypeName = isTrigger ? "DataTrigger" : node.XmlTypeName,
                XmlNamespace = isTrigger ? WpfXmlNamespaces.Presentation : node.XmlNamespace,
                ConstructorArguments = node.ConstructorArguments.Select(NormalizeNode).ToImmutableArray(),
                ChildObjects = node.ChildObjects.Select(NormalizeNode).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Select(property => property with
                {
                    ObjectValues = property.ObjectValues.Select(NormalizeNode).ToImmutableArray()
                }).ToImmutableArray()
            };
        }
    }

    internal bool IsDeclared(XamlObjectNode node) => authored.ContainsKey((node.Line, node.Column));

    internal ResolvedPropertyAssignment? Bind(XamlObjectNode node, BindingContext context, bool inTriggerCollection,
        INamedTypeSymbol? sourceType)
    {
        var position = (node.Line, node.Column);
        if (!authored.TryGetValue(position, out var element)) return null;
        visited.Add(position);
        if (!inTriggerCollection)
        {
            Report(context, element, "tx:Trigger must be directly inside Style.Triggers, DataTemplate.Triggers, or ControlTemplate.Triggers.");
            return null;
        }
        var when = element.Attribute("When");
        if (when is null || element.Attributes().Any(attribute => attribute != when && !attribute.IsNamespaceDeclaration) ||
            node.Condition is not null || !node.ConstructorArguments.IsDefaultOrEmpty ||
            !node.PropertyElements.IsDefaultOrEmpty ||
            node.ChildObjects.IsDefaultOrEmpty ||
            node.ChildObjects.Any(setter => setter.XmlNamespace != WpfXmlNamespaces.Presentation || setter.XmlTypeName != "Setter") ||
            !string.IsNullOrWhiteSpace(node.TextContent))
        {
            Report(context, when ?? (XObject)element, "tx:Trigger requires one When attribute and direct WPF Setter children.");
            return null;
        }
        if (sourceType is null)
        {
            Report(context, when, "tx:Trigger requires a resolvable DataContext type on its owning Style or template.");
            return null;
        }
        if (!TryReadCode(when.Value, out var code))
        {
            Report(context, when, "tx:Trigger When requires a C# condition or the {= ...} shorthand.");
            return null;
        }

        var (line, column) = Position(when);
        var assignment = new XamlPropertyAssignment("When", "", when.Value, false, line, column);
        var conditionContext = context.WithDataType(sourceType).WithCompiledBindings().WithoutElementNames();
        if (!WpfExpressionBinding.TryBindDeclarativeTrigger(assignment, conditionContext, code, out var expression))
        {
            WpfExpressionBinding.Report(context, line, column, "tx:Trigger requires an observed Boolean When expression.");
            return null;
        }
        lowered.Add(when);
        return new ResolvedPropertyAssignment(
            PropertyName: "Binding", ValueExpression: expression, ClrPropertyOwnerTypeName: "global::System.Windows.DataTrigger",
            ClrPropertyTypeName: "global::System.Windows.Data.BindingBase", Line: line, Column: column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: "global::System.Windows.DataTrigger",
                PropertyFieldName: null));
    }

    internal void ReportUnvisited(BindingContext context)
    {
        foreach (var entry in authored)
            if (!visited.Contains(entry.Key))
                Report(context, entry.Value, "tx:Trigger must belong to a modeled WPF trigger collection.");
    }

    internal void Apply()
    {
        foreach (var when in lowered)
        {
            var element = when.Parent!;
            var binding = new XAttribute("Binding", when.Value);
            NativeXamlSourceMap.CopyOrigin(when, binding);
            when.Remove();
            element.Name = Wpf + "DataTrigger";
            element.Add(binding, new XAttribute("Value", "True"));
        }
    }

    private static bool TryReadCode(string value, out string code)
    {
        code = value.Trim();
        if (code.StartsWith("{", StringComparison.Ordinal))
        {
            if (!MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(code, out var inner) ||
                !inner.StartsWith("=", StringComparison.Ordinal))
                return false;
            code = inner.Substring(1).Trim();
        }
        return code.Length != 0;
    }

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
}
