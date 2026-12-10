using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeTemplateSourceType
{
    private static readonly MarkupExpressionParser Parser = new();

    internal static bool IsDirectStockTemplateValue(XamlPropertyElement property, BindingContext context)
    {
        if (property.Condition is not null || property.ObjectValues.Length != 1 ||
            !property.Attributes.IsDefaultOrEmpty || !string.IsNullOrWhiteSpace(property.TextContent))
            return false;

        var template = property.ObjectValues[0];
        return template is { Key: null, Name: null, IsShared: null, Condition: null, FactoryMethod: null } &&
            template.ConstructorArguments.IsDefaultOrEmpty &&
            WpfKnownTypeResolver.TryResolve("System.Windows", "DataTemplate", context.Compilation, out var stockTemplate) &&
            stockTemplate is not null && SymbolEqualityComparer.Default.Equals(stockTemplate, TypeResolver.ResolveTypeSymbol(
                template.XmlNamespace, template.XmlTypeName, template.TypeArguments, context.WithXmlNamespaces(template.XmlNamespaces)));
    }

    internal static INamedTypeSymbol? Infer(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context,
        INamedTypeSymbol? itemsSourceType = null)
    {
        if (node.DataType is not null || node.Condition is not null || node.FactoryMethod is not null || type is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "DataTemplate", context.Compilation, out var template) ||
            template is null || !TypeMemberFinder.IsSameOrDerivedFrom(type, template)) return null;

        XamlPropertyAssignment? dataType = null;
        foreach (var assignment in node.PropertyAssignments)
        {
            if (!IsStockDataType(assignment.PropertyName, assignment.XmlNamespace, context)) continue;
            if (dataType is not null || assignment.Condition is not null) return null;
            dataType = assignment;
        }

        // An authored WPF DataType takes precedence over the enclosing ItemsSource,
        // even when its value cannot be determined at build time.
        XamlPropertyElement? dataTypeElement = null;
        foreach (var property in node.PropertyElements)
        {
            if (!IsStockDataType(property.PropertyName, property.XmlNamespace,
                    context.WithXmlNamespaces(property.XmlNamespaces), respectExplicitOwner: true)) continue;
            if (dataType is not null || dataTypeElement is not null || property.Condition is not null) return null;
            dataTypeElement = property;
        }
        if (dataTypeElement is not null) return ResolveTypeElement(dataTypeElement, context);
        if (dataType is null) return itemsSourceType;
        if (!Parser.TryParseMarkupExtension(dataType.Value, out var markup) || markup.Arguments.Length != 1 ||
            !XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var extension) ||
            extension is not ("Type" or "TypeExtension") || markup.Name != prefix + ":" + extension ||
            !context.XmlNamespaces.TryGetValue(prefix, out var extensionNamespace)) return null;
        if (extensionNamespace != WpfXmlNamespaces.Xaml &&
            (!IsSystemXamlMarkupNamespace(extensionNamespace) ||
             WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type)) return null;

        var argument = markup.Arguments[0];
        if (argument.IsNamed && argument.Name != "TypeName") return null;
        return ResolveTypeName(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim(), context);

        bool IsStockDataType(string property, string xmlNamespace, BindingContext memberContext,
            bool respectExplicitOwner = false) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(property, xmlNamespace, node.XmlNamespace, type,
                memberContext, "System.Windows", "DataTemplate", "DataType", respectExplicitOwner);
    }

    private static INamedTypeSymbol? ResolveTypeElement(XamlPropertyElement property, BindingContext context)
    {
        if (property.ObjectValues.Length != 1 || !property.Attributes.IsDefaultOrEmpty || property.PreserveWhitespace ||
            !string.IsNullOrWhiteSpace(property.RawTextContent ?? property.TextContent)) return null;

        var value = property.ObjectValues[0];
        if (value.XmlTypeName is not ("Type" or "TypeExtension") || value.PropertyAssignments.Length != 1) return null;
        var valueContext = context.WithXmlNamespaces(property.XmlNamespaces).WithXmlNamespaces(value.XmlNamespaces);
        if (value.XmlNamespace != WpfXmlNamespaces.Xaml)
        {
            if (!IsSystemXamlMarkupNamespace(value.XmlNamespace)) return null;
            var prefix = valueContext.XmlNamespaces.FirstOrDefault(mapping => mapping.Value == value.XmlNamespace).Key;
            if (prefix is null || WpfMarkupExtensionSemantics.Classify(
                    prefix.Length == 0 ? value.XmlTypeName : prefix + ":" + value.XmlTypeName,
                    valueContext) != XamlMarkupExtensionKind.Type) return null;

            // The CLR alias resolved to the same stock language extension.
            value = value with { XmlNamespace = WpfXmlNamespaces.Xaml };
        }
        if (!WpfNativeMarkupRewriter.IsBareLanguageObject(value, value.XmlTypeName)) return null;

        var argument = value.PropertyAssignments[0];
        if (argument is not { PropertyName: "TypeName", XmlNamespace: "", IsAttached: false, Condition: null }) return null;
        var token = argument.Value;
        if (token.Length == 0 || token.Any(char.IsWhiteSpace) || token.IndexOf('{') >= 0 || token.IndexOf('}') >= 0)
            return null;
        return ResolveTypeName(token, valueContext);
    }

    private static bool IsSystemXamlMarkupNamespace(string xmlNamespace) =>
        XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly) &&
        clrNamespace == "System.Windows.Markup" && string.Equals(assembly, "System.Xaml", StringComparison.OrdinalIgnoreCase);

    private static INamedTypeSymbol? ResolveTypeName(string token, BindingContext context)
    {
        if (!WpfNativeMarkupRewriter.TryResolveTypeQName(token, context, out _, out _, out var source) ||
            source is null || !context.Compilation.IsSymbolAccessibleWithin(source, context.Compilation.Assembly)) return null;
        for (var current = source; current is not null; current = current.ContainingType)
            if (current.TypeKind == TypeKind.Error || current.IsUnboundGenericType || current.Arity != 0) return null;
        return source;
    }
}
