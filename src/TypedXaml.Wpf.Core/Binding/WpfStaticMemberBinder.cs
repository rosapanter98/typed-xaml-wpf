using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Resolves x:Static into its already-provided value.</summary>
internal static class WpfStaticMemberBinder
{
    internal static ResolvedObjectNode BindMarkup(MarkupExtensionInfo markup, BindingContext context, int line, int column)
    {
        var node = CreateMarkupNode(markup, line, column);
        if (markup.PositionalArguments.Length > 1)
            return Error(node, context, "x:Static accepts one positional Member reference.");
        return Bind(node, context);
    }

    /// <summary>Resolves the original lookup owner and member without evaluating or emitting its value.</summary>
    internal static bool TryResolveReference(MarkupExtensionInfo markup, BindingContext context, int line, int column,
        out INamedTypeSymbol owner, out string memberName)
    {
        var node = CreateMarkupNode(markup, line, column);
        if (markup.PositionalArguments.Length > 1)
        {
            owner = null!;
            memberName = string.Empty;
            return ReferenceError(node, context, "x:Static accepts one positional Member reference.");
        }
        return TryResolveReference(node, context, out owner, out memberName);
    }

    /// <summary>Resolves the original lookup owner and member without evaluating or emitting its value.</summary>
    internal static bool TryResolveReference(XamlObjectNode node, BindingContext context,
        out INamedTypeSymbol owner, out string memberName) =>
        TryResolveReference(node, context, out owner, out memberName, out _);

    private static XamlObjectNode CreateMarkupNode(MarkupExtensionInfo markup, int line, int column)
    {
        var assignments = ImmutableArray.CreateBuilder<XamlPropertyAssignment>();
        foreach (var argument in markup.Arguments)
            assignments.Add(new XamlPropertyAssignment(
                PropertyName: argument.IsNamed ? argument.Name! : "Member", XmlNamespace: string.Empty,
                Value: XamlQuotedValueSemantics.TrimAndUnquote(argument.Value), IsAttached: false, Line: line, Column: column));

        return new XamlObjectNode(
            XmlNamespace: Framework.WpfXmlNamespaces.Xaml, XmlTypeName: "Static",
            Key: null, Name: null, FieldModifier: null, DataType: null, CompileBindings: null,
            FactoryMethod: null, TypeArguments: ImmutableArray<string>.Empty, ArrayItemType: null,
            ConstructorArguments: ImmutableArray<XamlObjectNode>.Empty, TextContent: null,
            PropertyAssignments: assignments.ToImmutable(), ChildObjects: ImmutableArray<XamlObjectNode>.Empty,
            PropertyElements: ImmutableArray<XamlPropertyElement>.Empty, Line: line, Column: column);
    }

    internal static ResolvedObjectNode Bind(XamlObjectNode node, BindingContext context)
    {
        if (!TryResolveReference(node, context, out var owner, out var memberName, out var member))
            return Value(node, context, "object", "default(object)");

        if (owner.TypeKind == TypeKind.Enum)
        {
            if (TryResolveEnum(owner, memberName, out var enumExpression))
                return Value(node, context, owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), enumExpression);
            return Error(node, context, "'" + memberName + "' is not a valid enum value of '" + owner.Name + "'.", member);
        }

        // WPF StaticExtension searches fields across the hierarchy before properties.
        // Emit access on the declaring type so C# hiding rules cannot change that result.
        ISymbol? resolved = null;
        ITypeSymbol? resultType = null;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            foreach (var candidate in type.GetMembers(memberName))
                if (candidate is IFieldSymbol { IsStatic: true, DeclaredAccessibility: Accessibility.Public } field)
                { resolved = field; resultType = field.Type; break; }
            if (resolved is not null) break;
        }
        if (resolved is null)
        {
            foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
            {
                foreach (var candidate in type.GetMembers(memberName))
                    if (candidate is IPropertySymbol { IsStatic: true, IsIndexer: false, IsAbstract: false,
                        GetMethod.DeclaredAccessibility: Accessibility.Public } property)
                    { resolved = property; resultType = property.Type; break; }
                if (resolved is not null) break;
            }
        }
        if (resolved is null || resultType is null ||
            !context.Compilation.IsSymbolAccessibleWithin(resolved, context.Compilation.Assembly))
            return Error(node, context, "'" + owner.Name + "." + memberName + "' is not a public readable static field or property.", member);

        var typeName = resultType.TypeKind == TypeKind.Dynamic ? "object" : resultType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var expression = resolved.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." +
            CodeGenUtilities.EscapeIdentifier(resolved.Name);
        return Value(node, context, typeName, expression);
    }

    private static bool TryResolveReference(XamlObjectNode node, BindingContext context,
        out INamedTypeSymbol owner, out string memberName, out XamlPropertyAssignment? member)
    {
        owner = null!;
        memberName = string.Empty;
        member = null;
        XamlPropertyAssignment? memberType = null;
        foreach (var assignment in node.PropertyAssignments)
        {
            if (assignment.PropertyName == "Member") member = assignment;
            else if (assignment.PropertyName == "MemberType") memberType = assignment;
            else return ReferenceError(node, context, "Unsupported property '" + assignment.PropertyName + "'.", assignment);
        }
        if (!node.PropertyElements.IsDefaultOrEmpty || !node.ChildObjects.IsDefaultOrEmpty ||
            !node.ConstructorArguments.IsDefaultOrEmpty || !string.IsNullOrWhiteSpace(node.TextContent))
            return ReferenceError(node, context, "Use Member and optional MemberType attributes for this x:Static form.");
        if (member is null || string.IsNullOrWhiteSpace(member.Value))
            return ReferenceError(node, context, "x:Static requires a Member reference.", member);

        memberName = member.Value.Trim();
        INamedTypeSymbol? resolvedOwner;
        if (memberType is not null)
        {
            var typeToken = memberType.Value.Trim();
            var parser = new MarkupExpressionParser();
            if (parser.TryParseMarkupExtension(typeToken, out var markup))
            {
                if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type)
                    return ReferenceError(node, context, "MemberType must name a type or use x:Type.", memberType);
                if (markup.PositionalArguments.Length == 1) typeToken = XamlQuotedValueSemantics.TrimAndUnquote(markup.PositionalArguments[0]);
                else if (markup.NamedArguments.TryGetValue("TypeName", out var namedType)) typeToken = XamlQuotedValueSemantics.TrimAndUnquote(namedType);
                else return ReferenceError(node, context, "MemberType x:Type requires a type name.", memberType);
            }
            resolvedOwner = ResolveReferenceTypeToken(typeToken, context, out var ambiguous);
            if (ambiguous)
                return ReferenceError(node, context, "Ambiguous MemberType '" + typeToken + "'. Use an explicit CLR namespace prefix.", memberType);
            if (resolvedOwner is null)
                return ReferenceError(node, context, "Cannot resolve MemberType '" + typeToken + "'.", memberType);
        }
        else
        {
            var dot = memberName.LastIndexOf('.');
            if (dot <= 0 || dot >= memberName.Length - 1)
                return ReferenceError(node, context, "Member must be Type.Member when MemberType is omitted.", member);
            var ownerToken = memberName.Substring(0, dot).Trim();
            memberName = memberName.Substring(dot + 1).Trim();
            if (ownerToken.Length == 0 || memberName.Length == 0)
                return ReferenceError(node, context, "Member must be Type.Member when MemberType is omitted.", member);
            resolvedOwner = ResolveReferenceTypeToken(ownerToken, context, out var ambiguous);
            if (ambiguous)
                return ReferenceError(node, context, "Ambiguous static member owner '" + ownerToken + "'. Use an explicit CLR namespace prefix.", member);
            if (resolvedOwner is null)
                return ReferenceError(node, context, "Cannot resolve static member owner '" + ownerToken + "'.", member);
        }
        owner = resolvedOwner;
        return true;
    }

    private static INamedTypeSymbol? ResolveReferenceTypeToken(string typeToken, BindingContext context, out bool ambiguous)
    {
        ambiguous = false;
        var token = XamlTypeTokenSemantics.TrimGlobalQualifier(typeToken.Trim());
        if (token.Length == 0) return null;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, ':', out var prefix, out var name) &&
            context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace))
            return ResolveReferenceXmlType(xmlNamespace, name, context, out ambiguous);

        // Keep the existing default-XML-namespace-before-CLR-token precedence.
        if (context.XmlNamespaces.TryGetValue(string.Empty, out var defaultNamespace))
        {
            var resolved = ResolveReferenceXmlType(defaultNamespace, token, context, out ambiguous);
            if (resolved is not null || ambiguous) return resolved;
        }
        return TypeResolver.ResolveTypeToken(token, context) as INamedTypeSymbol;
    }

    private static INamedTypeSymbol? ResolveReferenceXmlType(string xmlNamespace, string name,
        BindingContext context, out bool ambiguous)
    {
        ambiguous = false;
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out _))
        {
            if (WpfKnownTypeResolver.TryResolve(clrNamespace, name, context.Compilation, out var knownClr))
            {
                ambiguous = knownClr is null;
                return knownClr;
            }
            return TypeResolver.ResolveTypeSymbol(xmlNamespace, name, ImmutableArray<string>.Empty, context);
        }
        if (!context.XmlnsMap.TryGetNamespaces(xmlNamespace, out var mappings)) return null;
        if (WpfKnownTypeResolver.TryResolve(mappings, name, context.Compilation, out var known))
        {
            ambiguous = known is null;
            return known;
        }

        INamedTypeSymbol? resolved = null;
        foreach (var mapping in mappings)
        {
            var candidate = TypeResolver.ResolveClrNamespaceType(mapping.ClrNamespace, name,
                mapping.AssemblyName ?? mapping.DeclaringAssemblyName, context.Compilation);
            if (candidate is null) continue;
            if (resolved is null) resolved = candidate;
            else if (!SymbolEqualityComparer.Default.Equals(resolved, candidate))
            {
                ambiguous = true;
                return null;
            }
        }
        return resolved;
    }

    private static bool ReferenceError(XamlObjectNode node, BindingContext context, string message,
        XamlPropertyAssignment? assignment = null)
    {
        ReportError(node, context, message, assignment);
        return false;
    }

    private static bool TryResolveEnum(INamedTypeSymbol type, string member, out string expression)
    {
        expression = string.Empty;
        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (decimal.TryParse(member, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            var bounds = type.EnumUnderlyingType!.SpecialType switch
            {
                SpecialType.System_SByte => ((decimal)sbyte.MinValue, (decimal)sbyte.MaxValue, ""),
                SpecialType.System_Byte => (0m, (decimal)byte.MaxValue, ""),
                SpecialType.System_Int16 => ((decimal)short.MinValue, (decimal)short.MaxValue, ""),
                SpecialType.System_UInt16 => (0m, (decimal)ushort.MaxValue, ""),
                SpecialType.System_Int32 => ((decimal)int.MinValue, (decimal)int.MaxValue, ""),
                SpecialType.System_UInt32 => (0m, (decimal)uint.MaxValue, "U"),
                SpecialType.System_Int64 => ((decimal)long.MinValue, (decimal)long.MaxValue, "L"),
                _ => (0m, (decimal)ulong.MaxValue, "UL")
            };
            if (number < bounds.Item1 || number > bounds.Item2) return false;
            expression = "(" + typeName + ")(" + number.ToString(CultureInfo.InvariantCulture) + bounds.Item3 + ")";
            return true;
        }
        var values = new List<string>();
        foreach (var token in member.Split(','))
        {
            IFieldSymbol? field = null;
            foreach (var candidate in type.GetMembers(token.Trim()))
                if (candidate is IFieldSymbol { HasConstantValue: true } constant) { field = constant; break; }
            if (field is null) return false;
            values.Add(typeName + "." + CodeGenUtilities.EscapeIdentifier(field.Name));
        }
        if (values.Count == 0) return false;
        expression = string.Join(" | ", values);
        return true;
    }

    private static ResolvedObjectNode Error(XamlObjectNode node, BindingContext context, string message, XamlPropertyAssignment? assignment = null)
    {
        ReportError(node, context, message, assignment);
        return Value(node, context, "object", "default(object)");
    }

    private static void ReportError(XamlObjectNode node, BindingContext context, string message,
        XamlPropertyAssignment? assignment) =>
        context.Diagnostics.Add(new DiagnosticInfo("TX0216", "x:Static: " + message, context.Document.FilePath,
            assignment?.Line ?? node.Line, assignment?.Column ?? node.Column, true));

    private static ResolvedObjectNode Value(XamlObjectNode node, BindingContext context, string type, string expression) => new(
        KeyExpression: WpfSemanticBinder.BuildObjectNodeKeyExpression(node.Key, context, node.Line, node.Column), Name: node.Name, TypeName: type,
        IsBindingObjectNode: false, FactoryExpression: expression, FactoryValueRequirements: ResolvedValueRequirements.None,
        UseServiceProviderConstructor: false, UseTopDownInitialization: false,
        PropertyAssignments: ImmutableArray<ResolvedPropertyAssignment>.Empty,
        PropertyElementAssignments: ImmutableArray<ResolvedPropertyElementAssignment>.Empty,
        EventSubscriptions: ImmutableArray<ResolvedEventSubscription>.Empty,
        Children: ImmutableArray<ResolvedObjectNode>.Empty, ChildAttachmentMode: ResolvedChildAttachmentMode.None,
        ContentPropertyName: null, Line: node.Line, Column: node.Column, Condition: node.Condition,
        SemanticFlags: ResolvedObjectNodeSemanticFlags.IsProvidedValue);
}
