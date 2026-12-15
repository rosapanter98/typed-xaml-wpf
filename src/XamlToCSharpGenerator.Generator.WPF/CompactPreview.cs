using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;
using XamlToCSharpGenerator.WPF.Parsing;

namespace XamlToCSharpGenerator.Generator.WPF;

// Advisory only. Inspect the original names before shortening them loses their identity.
internal sealed class CompactPreview(Compilation compilation, CancellationToken cancellationToken) : IXamlDocumentEnricher
{
    internal sealed record Finding(string File, int Line, int Column, string Message);
    internal List<Finding> Findings { get; } = new();

    public (XamlDocumentModel Document, ImmutableArray<DiagnosticInfo> Diagnostics) Enrich(
        XamlDocumentModel document, XamlDocumentParseContext parseContext)
    {
        var parser = new MarkupExpressionParser();
        var root = document.RootObject;
        BindingContext? bindingContext = null;
        BindingContext Context() => bindingContext ??= new BindingContext(document, compilation,
            XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation), ImmutableArray.CreateBuilder<DiagnosticInfo>(),
            strictMode: false, csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false,
            xmlNamespaces: root.XmlNamespaces, implicitExtensions: true);

        CheckRootModel();
        CheckPropertyAliases();
        Visit(root);
        return (document, ImmutableArray<DiagnosticInfo>.Empty);

        void Add(int line, int column, string message) =>
            Findings.Add(new Finding(document.FilePath, line, column, message));

        void CheckRootModel()
        {
            if (!document.IsClassBacked || root.XmlNamespace != WpfXmlNamespaces.Presentation ||
                root.XmlTypeName is not ("Window" or "UserControl" or "Page") || root.DataType is not { Length: > 0 } model)
                return;

            if (WpfNativeTypeScopeEnricher.HasDataTypeMember(document, compilation))
                Add(root.Line, root.Column, "The view declares DataType. Keep the explicit Typed XAML scope.");
            var shortName = model.Substring(Math.Max(model.LastIndexOf('.'), model.LastIndexOf(':')) + 1).Trim();
            var matches = WpfNativeTypeScopeEnricher.FindCompactTypes(compilation, shortName);
            if (matches.Length != 1)
                Add(root.Line, root.Column, matches.Length > 1
                    ? $"Multiple project types are named '{shortName}'. Keep the qualified model name."
                    : $"'{shortName}' is not a project type. Keep the qualified model name.");
            else if (model.IndexOf(':') >= 0 || model.IndexOf('.') >= 0)
            {
                if (!SymbolEqualityComparer.Default.Equals(matches[0], TypeResolver.ResolveTypeToken(model, Context())))
                    Add(root.Line, root.Column, $"'{shortName}' could select a different project type. Keep the qualified model name.");
            }
        }

        void CheckPropertyAliases()
        {
            // Use the original XML so placement sees the real parent, including Grid.Children.
            foreach (var attribute in parseContext.RootElement.DescendantsAndSelf().Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                var name = attribute.Name;
                var gridPlacement = name.Namespace == XNamespace.None && name.LocalName is "Grid.Row" or "Grid.Column";
                if (!gridPlacement && !WpfXmlNamespaces.IsTypedXaml(name.NamespaceName)) continue;
                if (WpfImplicitPropertyAliases.GetAlias(name.LocalName) is not { } alias ||
                    WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, parseContext.IgnoredNamespaces)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var owner = attribute.Parent!;
                if (owner.Attribute(alias) is null && WpfNativeImplicitProperties.AppliesTo(owner, alias, Context())) continue;
                var (line, column) = WpfBindingMigrationEdits.Position(attribute);
                Add(line, column, $"Keep '{name.LocalName}' qualified. '{alias}' is already used or has a different meaning here.");
            }
        }

        bool CanShortenSelection(XamlObjectNode node, XamlPropertyAssignment property)
        {
            if (property.PropertyName != node.XmlTypeName + ".SelectedItems") return false;
            foreach (var other in node.PropertyAssignments)
                if (other is { XmlNamespace.Length: 0, PropertyName: "SelectedItems" }) return false;
            var scope = Context().WithXmlNamespaces(node.XmlNamespaces);
            var host = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, scope);
            return WpfNativeImplicitProperties.IsSelectionHost(node.XmlTypeName,
                WpfSemanticBinder.ResolveMemberReceiverType(node, host, scope), scope) &&
                WpfCompiledBinding.IsDirectMarker(property.Value, scope);
        }

        void Visit(XamlObjectNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.XmlTypeName == "Column" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) &&
                node.XmlNamespaces is { } namespaces &&
                (!namespaces.TryGetValue("", out var defaultNamespace) ||
                 !WpfNativeImplicitProperties.CanUseColumn(node, defaultNamespace, Context())))
                Add(node.Line, node.Column, "Keep the Typed XAML prefix on Column. The default namespace can resolve it differently.");

            foreach (var property in node.PropertyAssignments)
            {
                var name = property.PropertyName;
                if (WpfXmlNamespaces.IsTypedXaml(property.XmlNamespace) &&
                    name is "ListBox.SelectedItems" or "DataGrid.SelectedItems" or "SelectedItems" &&
                    !CanShortenSelection(node, property))
                    Add(property.Line, property.Column, "WPF owns SelectedItems. Keep the explicit Typed XAML attached property.");

                if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(property.Value) ||
                    !parser.TryParseMarkupExtension(property.Value, out var markup)) continue;
                var head = markup.Name;
                var colon = head.IndexOf(':');
                var extension = head.Substring(colon + 1);
                if (!WpfNativeXamlDiscovery.IsImplicitExtensionName(extension) || node.XmlNamespaces is not { } scope) continue;
                scope.TryGetValue("", out var uri);
                if (colon >= 0 && (!scope.TryGetValue(head.Substring(0, colon), out var prefixUri) ||
                    !WpfXmlNamespaces.IsTypedXaml(prefixUri))) continue;
                if (!WpfMarkupExtensionSemantics.IsImplicitExtension(extension, uri, compilation))
                    Add(property.Line, property.Column, colon < 0
                        ? $"'{extension}' may be a custom extension. Preserve the original namespace and spelling."
                        : $"The default namespace can resolve '{extension}' differently. Keep a prefix for the Typed XAML extension.");
            }
            foreach (var child in node.ChildObjects) Visit(child);
            foreach (var child in node.ConstructorArguments) Visit(child);
            foreach (var property in node.PropertyElements)
                foreach (var child in property.ObjectValues) Visit(child);
        }
    }
}
