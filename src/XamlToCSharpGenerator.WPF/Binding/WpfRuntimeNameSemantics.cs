using System;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfRuntimeNameSemantics
{
    private const string RuntimeNamePropertyAttributeMetadataName =
        "System.Windows.Markup.RuntimeNamePropertyAttribute";

    internal static XamlObjectNode Resolve(
        XamlObjectNode node,
        INamedTypeSymbol? type,
        BindingContext context)
    {
        var declaration = node.NameDeclaration;
        var directiveName = declaration is { IsDirective: true }
            ? declaration.Name
            : declaration is null ? node.Name : null;
        var aliasName = FindRuntimeNamePropertyName(type, context.Compilation);
        XamlPropertyAssignment? aliasAssignment = null;
        XamlPropertyElement? aliasElement = null;

        if (type is not null && !string.IsNullOrEmpty(aliasName))
        {
            foreach (var assignment in node.PropertyAssignments)
            {
                if (IsRuntimeNameProperty(assignment.PropertyName, assignment.XmlNamespace,
                        aliasName!, type, node, context))
                {
                    aliasAssignment = assignment;
                    break;
                }
            }

            foreach (var element in node.PropertyElements)
            {
                if (IsRuntimeNameProperty(element.PropertyName, element.XmlNamespace,
                        aliasName!, type, node, context.WithXmlNamespaces(element.XmlNamespaces)))
                {
                    aliasElement = element;
                    break;
                }
            }
        }

        if (directiveName is not null && (aliasAssignment is not null || aliasElement is not null))
        {
            AddDiagnostic(context,
                "The runtime name property '" + aliasName + "' cannot be assigned together with x:Name.",
                aliasAssignment?.Line ?? aliasElement!.Line,
                aliasAssignment?.Column ?? aliasElement!.Column);
            return node with { Name = null };
        }

        if (aliasAssignment is not null && aliasElement is not null)
        {
            AddDiagnostic(context,
                "The runtime name property '" + aliasName + "' cannot be assigned both as an attribute and a property element.",
                aliasElement.Line, aliasElement.Column);
            return node with { Name = null };
        }

        if (aliasElement is not null && !aliasElement.ObjectValues.IsDefaultOrEmpty)
        {
            AddDiagnostic(context,
                "Object-valued runtime name property '" + aliasName + "' is not supported in compiled WPF. Use a literal text property element or compile this Page with TypedXamlCompile=false.",
                aliasElement.Line, aliasElement.Column);
            return node with { Name = null };
        }

        var name = directiveName ?? aliasAssignment?.Value ??
            (aliasElement is null ? null : aliasElement.TextContent ?? string.Empty);
        if (name is null)
        {
            // Plain CLR Name properties are data unless runtime-name metadata aliases them.
            return node with { Name = null };
        }

        if (!string.IsNullOrEmpty(aliasName))
        {
            var property = TypeMemberFinder.FindProperty(type, aliasName!);
            if (property is null || property.IsStatic || property.IsIndexer ||
                property.Type.SpecialType != SpecialType.System_String ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                property.SetMethod?.DeclaredAccessibility != Accessibility.Public)
            {
                AddDiagnostic(context,
                    "The runtime name property '" + aliasName + "' must be a public read/write string property.",
                    aliasAssignment?.Line ?? aliasElement?.Line ?? declaration?.Line ?? node.Line,
                    aliasAssignment?.Column ?? aliasElement?.Column ?? declaration?.Column ?? node.Column);
                return node with { Name = null };
            }

            if (aliasElement is not null)
            {
                // Normalize only the metadata-proven naming property; ordinary scalar
                // property elements retain their existing binding and emission path.
                var assignment = new XamlPropertyAssignment(
                    PropertyName: property.Name,
                    XmlNamespace: aliasElement.XmlNamespace,
                    Value: name,
                    IsAttached: false,
                    Line: aliasElement.Line,
                    Column: aliasElement.Column,
                    Condition: aliasElement.Condition);
                return node with
                {
                    Name = name,
                    PropertyAssignments = node.PropertyAssignments.Add(assignment),
                    PropertyElements = node.PropertyElements.Remove(aliasElement)
                };
            }

            if (directiveName is not null)
            {
                var assignment = new XamlPropertyAssignment(
                    PropertyName: property.Name,
                    XmlNamespace: string.Empty,
                    Value: directiveName,
                    IsAttached: false,
                    Line: declaration?.Line ?? node.Line,
                    Column: declaration?.Column ?? node.Column);
                return node with
                {
                    Name = name,
                    PropertyAssignments = node.PropertyAssignments.Add(assignment)
                };
            }
        }

        return node with { Name = name };
    }

    internal static bool CreatesNameScope(INamedTypeSymbol? type, Compilation compilation)
    {
        var frameworkTemplate = compilation.GetTypeByMetadataName("System.Windows.FrameworkTemplate");
        if (frameworkTemplate is null)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, frameworkTemplate))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FindRuntimeNamePropertyName(INamedTypeSymbol? type, Compilation compilation)
    {
        var attributeType = compilation.GetTypeByMetadataName(RuntimeNamePropertyAttributeMetadataName);
        if (attributeType is null)
        {
            return null;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
                {
                    // The nearest declaration replaces inherited alias metadata.
                    return attribute.ConstructorArguments.Length == 1
                        ? attribute.ConstructorArguments[0].Value as string
                        : null;
                }
            }
        }

        return null;
    }

    private static bool IsRuntimeNameProperty(
        string propertyToken,
        string propertyXmlNamespace,
        string aliasName,
        INamedTypeSymbol objectType,
        XamlObjectNode node,
        BindingContext context)
    {
        if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(
                propertyToken, out var ownerToken, out var propertyName))
        {
            return propertyToken.Equals(aliasName, StringComparison.Ordinal);
        }

        if (!propertyName.Equals(aliasName, StringComparison.Ordinal))
        {
            return false;
        }

        var ownerType = TypeResolver.ResolveOwnerQualifiedTypeSymbol(
            ownerToken, propertyXmlNamespace, node.XmlNamespace, context);
        return ownerType is not null && TypeMemberFinder.IsSameOrDerivedFrom(objectType, ownerType);
    }

    private static void AddDiagnostic(BindingContext context, string message, int line, int column)
    {
        context.Diagnostics.Add(new DiagnosticInfo(
            "TX0217", message, context.Document.FilePath, line, column, true));
    }
}
