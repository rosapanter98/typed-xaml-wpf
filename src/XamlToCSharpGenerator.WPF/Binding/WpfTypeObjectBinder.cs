using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Resolves a canonical x:Type object into its already-provided CLR Type.</summary>
internal static class WpfTypeObjectBinder
{
    internal static ResolvedObjectNode Bind(XamlObjectNode node, BindingContext context)
    {
        XamlPropertyAssignment? typeName = null;
        foreach (var assignment in node.PropertyAssignments)
        {
            if (assignment.PropertyName != "TypeName" || assignment.XmlNamespace.Length != 0 || assignment.IsAttached)
                return Error(node, context, "Unsupported property '" + assignment.PropertyName + "'.",
                    assignment.Line, assignment.Column);
            if (typeName is not null)
                return Error(node, context, "TypeName may be supplied only once.", assignment.Line, assignment.Column);
            typeName = assignment;
        }

        if (!node.PropertyElements.IsDefaultOrEmpty)
        {
            var property = node.PropertyElements[0];
            return Error(node, context, "Use one literal TypeName attribute; property elements are unsupported.",
                property.Line, property.Column);
        }
        if (!node.ConstructorArguments.IsDefaultOrEmpty)
        {
            var argument = node.ConstructorArguments[0];
            return Error(node, context, "Use one literal TypeName attribute; constructor arguments are unsupported.",
                argument.Line, argument.Column);
        }
        if (!node.ChildObjects.IsDefaultOrEmpty)
        {
            var child = node.ChildObjects[0];
            return Error(node, context, "Use one literal TypeName attribute; child objects are unsupported.",
                child.Line, child.Column);
        }
        if (!string.IsNullOrWhiteSpace(node.TextContent) || !string.IsNullOrWhiteSpace(node.RawTextContent) ||
            node.FactoryMethod is not null || !node.TypeArguments.IsDefaultOrEmpty ||
            node.ArrayItemType is not null || node.DataType is not null || node.CompileBindings.HasValue)
            return Error(node, context, "Use one literal TypeName attribute; this object shape is unsupported.",
                node.Line, node.Column);

        if (typeName is null || string.IsNullOrWhiteSpace(typeName.Value))
            return Error(node, context, "A nonempty literal TypeName attribute is required.",
                typeName?.Line ?? node.Line, typeName?.Column ?? node.Column);

        // Object attributes are literal XML strings. Do not apply inline-markup argument unquoting.
        var token = typeName.Value.Trim();
        if (token.StartsWith("{", StringComparison.Ordinal))
            return Error(node, context, "TypeName must be a literal type name, not a markup extension.",
                typeName.Line, typeName.Column);
        var type = TypeResolver.ResolveTypeToken(token, context);
        if (type is null)
            return Error(node, context, "Cannot resolve TypeName '" + token + "'.", typeName.Line, typeName.Column);

        if (HasOpenTypeParameters(type))
            return Error(node, context, "Open generic TypeName '" + token + "' is unsupported.", typeName.Line, typeName.Column);
        var caller = (ISymbol?)context.Compilation.GetTypeByMetadataName(context.Document.ClassFullName ?? string.Empty)
            ?? context.Compilation.Assembly;
        if (!context.Compilation.IsSymbolAccessibleWithin(type, caller))
            return Error(node, context, "TypeName '" + token + "' is inaccessible from the generated view.",
                typeName.Line, typeName.Column);

        return Value(node, context, "typeof(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")");
    }

    private static bool HasOpenTypeParameters(ITypeSymbol type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.ContainingType)
        {
            if (current.IsUnboundGenericType) return true;
            foreach (var argument in current.TypeArguments)
                if (argument.TypeKind == TypeKind.TypeParameter) return true;
        }
        return false;
    }

    private static ResolvedObjectNode Error(XamlObjectNode node, BindingContext context, string message, int line, int column)
    {
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0202", "x:Type: " + message,
            context.Document.FilePath, line, column, true));
        // Keep the provided-value type even on failure, avoiding secondary object-to-Type C# errors.
        return Value(node, context, "default(global::System.Type)");
    }

    private static ResolvedObjectNode Value(XamlObjectNode node, BindingContext context, string expression) => new(
        KeyExpression: WpfSemanticBinder.BuildObjectNodeKeyExpression(node.Key, context, node.Line, node.Column),
        Name: node.Name, TypeName: "global::System.Type",
        IsBindingObjectNode: false, FactoryExpression: expression, FactoryValueRequirements: ResolvedValueRequirements.None,
        UseServiceProviderConstructor: false, UseTopDownInitialization: false,
        PropertyAssignments: ImmutableArray<ResolvedPropertyAssignment>.Empty,
        PropertyElementAssignments: ImmutableArray<ResolvedPropertyElementAssignment>.Empty,
        EventSubscriptions: ImmutableArray<ResolvedEventSubscription>.Empty,
        Children: ImmutableArray<ResolvedObjectNode>.Empty, ChildAttachmentMode: ResolvedChildAttachmentMode.None,
        ContentPropertyName: null, Line: node.Line, Column: node.Column, Condition: node.Condition,
        SemanticFlags: ResolvedObjectNodeSemanticFlags.IsProvidedValue);
}