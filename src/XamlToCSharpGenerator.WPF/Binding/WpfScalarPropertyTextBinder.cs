using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfScalarPropertyTextBinder
{
    internal static bool IsXmlSpace(XamlPropertyAssignment assignment) =>
        assignment.XmlNamespace == "http://www.w3.org/XML/1998/namespace" && assignment.PropertyName == "space";

    internal static ResolvedPropertyElementAssignment Bind(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context,
        ITypeSymbol? frameworkValueType = null, IPropertySymbol? frameworkConverterProperty = null)
    {
        var slot = ResolveSlot(source.PropertyName, source.XmlNamespace, objectXmlNamespace, objectType, context);
        if (slot is null)
        {
            if (resolved.ClrPropertyTypeName is not null && source.ObjectValues.IsDefaultOrEmpty)
                Report(context, source, "Scalar member '" + source.PropertyName + "' is not applicable to the owning object.");
            return resolved;
        }
        var target = slot.Value;
        var valueType = frameworkValueType ?? target.Type;
        var hasText = WpfScalarTextSemantics.TryGetValue(source, out var text);
        var collection = TypeMemberFinder.IsCollectionLikeType(valueType) || TypeMemberFinder.IsDictionaryLikeType(valueType);
        if (collection)
        {
            if (hasText && source.ObjectValues.IsDefaultOrEmpty)
                Report(context, source, "Use object elements for text in collection member '" + source.PropertyName + "'.");
            return resolved;
        }

        if (source.ObjectValues.Length > 1 || HasNonWhitespaceText(source) && !source.ObjectValues.IsDefaultOrEmpty)
        {
            Report(context, source, "Scalar member '" + source.PropertyName + "' cannot contain multiple values or mixed text and objects.");
            return resolved;
        }
        if (!source.ObjectValues.IsDefaultOrEmpty) return resolved;

        resolved = resolved with { IsScalarText = true };
        if (source.HasNamespaceDeclarations || !source.Attributes.IsDefaultOrEmpty)
        {
            Report(context, source, "Declare namespaces and XML directives on the owning object, not scalar property element '" + source.PropertyName + "'.");
            return resolved;
        }
        if (frameworkValueType is null && !target.CanWrite)
        {
            Report(context, source, "Scalar member '" + source.PropertyName + "' requires an accessible setter.");
            return resolved;
        }
        // An empty or discarded-whitespace member is a declaration without a value.
        if (!hasText) return resolved;

        var value = MarkupExtensionResolver.ConvertScalarTextValue(text, context, source.Line, source.Column, valueType,
            frameworkValueType is null ? target.Property : frameworkConverterProperty);
        return resolved with { ScalarValue = new ResolvedValueConversionResult(value.ValueExpression, value.ValueKind) };
    }

    internal static void ValidateDeclarations(XamlObjectNode source, INamedTypeSymbol? type, BindingContext context,
        ImmutableArray<ResolvedPropertyElementAssignment>.Builder properties)
    {
        var hasScalarText = properties.Any(property => property.IsScalarText);
        var hasImplicitContent = !source.ChildObjects.IsDefaultOrEmpty ||
            HasNonWhitespaceXmlText(source.RawTextContent ?? source.TextContent);
        if (!hasScalarText && !hasImplicitContent) return;
        var declared = new Dictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
        foreach (var attribute in source.PropertyAssignments)
        {
            if (IsXmlSpace(attribute)) continue;
            var slot = ResolveSlot(attribute.PropertyName, attribute.XmlNamespace, source.XmlNamespace, type, context);
            if (slot is { } found) declared[found.Member.OriginalDefinition] = false;
        }
        var contentName = TypeMemberFinder.FindContentPropertyName(type);
        if (!string.IsNullOrEmpty(contentName) && hasImplicitContent)
        {
            var content = ResolveSlot(contentName!, source.XmlNamespace, source.XmlNamespace, type, context);
            if (content is { } found)
            {
                var key = found.Member.OriginalDefinition;
                if (declared.ContainsKey(key))
                    Report(context, source, "Member '" + contentName + "' is declared both as an attribute and implicit content.");
                declared[key] = false;
            }
        }
        if (!hasScalarText) return;
        for (var index = 0; index < source.PropertyElements.Length; index++)
        {
            var property = source.PropertyElements[index];
            var slot = ResolveSlot(property.PropertyName, property.XmlNamespace, source.XmlNamespace, type,
                context.WithXmlNamespaces(property.XmlNamespaces));
            if (slot is not { } found) continue;
            var key = found.Member.OriginalDefinition;
            var scalar = properties[index].IsScalarText;
            if (declared.TryGetValue(key, out var previousScalar) && (scalar || previousScalar))
                Report(context, property, "Member '" + property.PropertyName + "' is declared more than once.");
            declared[key] = scalar || previousScalar;
        }
    }

    private static (ISymbol Member, ITypeSymbol Type, IPropertySymbol? Property, bool CanWrite)? ResolveSlot(
        string token, string propertyXmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? objectType, BindingContext context)
    {
        if (objectType is null) return null;
        var owner = objectType;
        var name = token;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(token, out var ownerToken, out var member))
        {
            name = member;
            owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
            if (owner is null) return null;
        }
        var ownerConversion = context.Compilation.ClassifyCommonConversion(objectType, owner);
        // Owner-qualified declarations retain the selected CLR slot identity.
        var property = ownerConversion.IsIdentity || ownerConversion.IsImplicit && ownerConversion.IsReference
            ? TypeMemberFinder.FindProperty(owner, name) : null;
        var caller = (ISymbol?)(context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
        if (property is { IsStatic: false })
            return (property, property.Type, property, property.SetMethod is { } setter && context.Compilation.IsSymbolAccessibleWithin(setter, caller));
        foreach (var current in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var setter = current.GetMembers("Set" + name).OfType<IMethodSymbol>().FirstOrDefault(method =>
                method.IsStatic && method.Parameters.Length == 2 && context.Compilation.IsSymbolAccessibleWithin(method, caller));
            if (setter is not null) return (setter, setter.Parameters[1].Type, null, true);
            var getter = current.GetMembers("Get" + name).OfType<IMethodSymbol>().FirstOrDefault(method =>
                method.IsStatic && method.Parameters.Length == 1 && context.Compilation.IsSymbolAccessibleWithin(method, caller));
            if (getter is not null) return (getter, getter.ReturnType, null, false);
        }
        return null;
    }

    internal static bool HasUnsupportedPreservedInlineText(XamlObjectNode source, INamedTypeSymbol? type, BindingContext context)
    {
        if (!source.PreserveWhitespace || string.IsNullOrEmpty(source.RawTextContent)) return false;
        if (HasNonWhitespaceXmlText(source.RawTextContent) ||
            source.ChildObjects.IsDefaultOrEmpty && source.PropertyElements.IsDefaultOrEmpty) return true;

        var contentName = TypeMemberFinder.FindContentPropertyName(type);
        var contentType = TypeMemberFinder.FindProperty(type, contentName ?? string.Empty)?.Type as INamedTypeSymbol;
        if (contentType is null || !TypeMemberFinder.IsCollectionLikeType(contentType) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Markup", "WhitespaceSignificantCollectionAttribute",
                context.Compilation, out var whitespaceAttribute) || whitespaceAttribute is null) return false;

        for (var current = contentType; current is not null; current = current.BaseType)
            foreach (var attribute in current.GetAttributes())
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, whitespaceAttribute)) return true;
        return false;
    }

    internal static bool HasNonWhitespaceXmlText(string? text) =>
        text is not null && text.Any(character => character is not (' ' or '\t' or '\r' or '\n'));

    private static bool HasNonWhitespaceText(XamlPropertyElement property) =>
        HasNonWhitespaceXmlText(property.RawTextContent);

    private static void Report(BindingContext context, XamlObjectNode source, string message) =>
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0220", message, context.Document.FilePath, source.Line, source.Column, true));

    private static void Report(BindingContext context, XamlPropertyElement property, string message) =>
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0220", message, context.Document.FilePath, property.Line, property.Column, true));
}
