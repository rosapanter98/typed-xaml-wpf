using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

// A Style's control target is distinct from the ViewModel contract in BindingContext.
// Only direct Style setters receive this scope; resources, templates and value objects do not.
internal sealed class WpfNativeStyleScope
{
    private readonly INamedTypeSymbol? targetType;
    private readonly bool hasExplicitDataType;

    private WpfNativeStyleScope(INamedTypeSymbol? targetType, bool hasExplicitDataType, bool hasResolvedDataType)
    {
        this.targetType = targetType;
        this.hasExplicitDataType = hasExplicitDataType;
        HasOwnSourceContract = hasExplicitDataType && hasResolvedDataType;
    }

    internal bool HasOwnSourceContract { get; }
    internal INamedTypeSymbol? TargetType => targetType;

    internal static WpfNativeStyleScope? Create(XamlObjectNode node, INamedTypeSymbol? objectType, BindingContext context,
        INamedTypeSymbol? normalizedObjectTarget)
    {
        if (objectType is null || !WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var style) ||
            style is null || !TypeMemberFinder.IsSameOrDerivedFrom(objectType, style)) return null;
        var target = WpfNativeMarkupRewriter.ResolveTargetType(node, objectType, context, "System.Windows", "Style",
            normalizedObjectTarget);
        return new WpfNativeStyleScope(target, !string.IsNullOrWhiteSpace(node.DataType),
            context.DataType is { TypeKind: not TypeKind.Error });
    }

    internal static bool IsStyleProperty(string name, string xmlNamespace, XamlObjectNode node,
        INamedTypeSymbol? objectType, BindingContext context, string member) =>
        WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, objectType, context,
            "System.Windows", "Style", member);

    internal static bool IsTriggerProperty(string name, string xmlNamespace, XamlObjectNode node,
        INamedTypeSymbol? objectType, BindingContext context, string ownerName, string member) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", ownerName, context.Compilation, out var owner) &&
        owner is not null && SymbolEqualityComparer.Default.Equals(objectType, owner) &&
        WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, objectType, context,
            "System.Windows", ownerName, member);

    internal static bool IsSetterProperty(string name, string xmlNamespace, XamlObjectNode node,
        INamedTypeSymbol? objectType, BindingContext context, string member) =>
        WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, objectType, context,
            "System.Windows", "Setter", member);

    // A Style describes its eventual target's DataContext. A binding that sets that
    // DP (or canonical Content on a ContentPresenter) instead reads the target's
    // parent; the Style cannot type that source.
    // Null means the native target is not statically proven, not that it is another DP.
    internal static bool? UsesInheritedDataContext(XamlObjectNode setter, INamedTypeSymbol? setterType,
        BindingContext context, WpfNativeStyleScope? scope)
    {
        if (setter.Condition is not null || setter.PropertyAssignments.Any(property =>
                IsSetterProperty(property.PropertyName, property.XmlNamespace, setter, setterType, context, "TargetName")) ||
            setter.PropertyElements.Any(property => IsSetterProperty(property.PropertyName, property.XmlNamespace,
                setter, setterType, context.WithXmlNamespaces(property.XmlNamespaces), "TargetName"))) return null;
        var attributes = setter.PropertyAssignments.Where(property => IsSetterProperty(property.PropertyName,
            property.XmlNamespace, setter, setterType, context, "Property")).ToArray();
        var properties = setter.PropertyElements.Where(property => IsSetterProperty(property.PropertyName,
            property.XmlNamespace, setter, setterType, context.WithXmlNamespaces(property.XmlNamespaces), "Property")).ToArray();
        if (attributes.Length + properties.Length != 1) return null;

        IFieldSymbol? identifier = null;
        string? propertyName = null;
        if (attributes.Length == 1 && attributes[0].Condition is null)
        {
            var parser = new MarkupExpressionParser();
            if (parser.TryParseMarkupExtension(attributes[0].Value, out var markup))
            {
                if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Static &&
                    markup.Arguments.Count(argument => !argument.IsNamed || argument.Name == "Member") == 1 &&
                    markup.Arguments.Count(argument => argument.IsNamed && argument.Name == "MemberType") <= 1 &&
                    markup.Arguments.All(argument => !argument.IsNamed || argument.Name is "Member" or "MemberType") &&
                    WpfStaticMemberBinder.TryResolveReference(markup, QuietContext(context), attributes[0].Line,
                        attributes[0].Column, out var owner, out var member))
                    identifier = FindStaticField(owner, member, context);
            }
            else identifier = ResolvePropertyIdentifier(attributes[0].Value, context, scope, out propertyName);
        }
        else if (properties.Length == 1 && properties[0].Condition is null &&
            properties[0].Attributes.IsDefaultOrEmpty)
        {
            var property = properties[0];
            var valueContext = context.WithXmlNamespaces(property.XmlNamespaces);
            if (property.ObjectValues.IsDefaultOrEmpty)
                identifier = ResolvePropertyIdentifier(property.RawTextContent ?? property.TextContent ?? "", valueContext, scope, out propertyName);
            else if (property.ObjectValues.Length == 1 &&
                string.IsNullOrWhiteSpace(property.RawTextContent ?? property.TextContent))
            {
                var value = property.ObjectValues[0];
                valueContext = valueContext.WithXmlNamespaces(value.XmlNamespaces);
                if (WpfNativeMarkupRewriter.IsBareLanguageObject(value, "Static") &&
                    value.PropertyAssignments.Count(assignment => assignment.PropertyName == "Member") == 1 &&
                    value.PropertyAssignments.Count(assignment => assignment.PropertyName == "MemberType") <= 1 &&
                    value.PropertyAssignments.All(assignment => assignment.XmlNamespace.Length == 0 &&
                        assignment.Condition is null && assignment.PropertyName is "Member" or "MemberType") &&
                    WpfStaticMemberBinder.TryResolveReference(value, QuietContext(valueContext), out var owner, out var member))
                    identifier = FindStaticField(owner, member, valueContext);
            }
        }
        if (identifier is null || !WpfDependencyPropertyRegistrationResolver.TryResolve(identifier, context,
                out var registration, out _) || registration.OwnerTypes.IsDefaultOrEmpty) return null;
        if (propertyName is not null && registration.Name != propertyName) return null;
        return WpfBindingSourceContext.UsesInheritedDataContext(registration, scope?.targetType, context,
            allowDerivedReceiver: true);
    }

    private static IFieldSymbol? ResolvePropertyIdentifier(string value, BindingContext context,
        WpfNativeStyleScope? scope, out string? propertyName)
    {
        var token = value.Trim();
        propertyName = null;
        if (token.Length == 0 || token.Any(char.IsWhiteSpace) || token.IndexOfAny(new[] { '{', '}' }) >= 0) return null;
        var owner = scope?.targetType;
        propertyName = token;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(token, out var ownerToken, out var member))
        {
            propertyName = member;
            if (!WpfNativeMarkupRewriter.TryResolveTypeQName(ownerToken, context, out _, out _, out owner)) return null;
        }
        return owner is null ? null : FindDependencyProperty(owner, propertyName, context);
    }

    private static IFieldSymbol? FindStaticField(INamedTypeSymbol owner, string member, BindingContext context)
    {
        // StaticExtension searches public fields through the hierarchy before properties.
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var field = type.GetMembers(member).OfType<IFieldSymbol>().FirstOrDefault(candidate =>
                candidate.IsStatic && candidate.DeclaredAccessibility == Accessibility.Public);
            if (field is not null)
                return context.Compilation.IsSymbolAccessibleWithin(field, context.Compilation.Assembly) ? field : null;
        }
        return null;
    }

    private static BindingContext QuietContext(BindingContext context) => new(
        context.Document, context.Compilation, context.XmlnsMap, ImmutableArray.CreateBuilder<DiagnosticInfo>(),
        context.StrictMode, context.CSharpExpressionsEnabled, context.ImplicitCSharpExpressionsEnabled,
        context.DataType, context.MissingTypeReason, context.XmlNamespaces, context.CompiledBindingsAllowed,
        context.NativeTemplateFactoryOwner, context.ValidationSession);

    internal bool TryResolveValueType(XamlObjectNode setter, INamedTypeSymbol? setterType,
        XamlPropertyAssignment value, BindingContext context, out ITypeSymbol? expectedType, out ITypeSymbol? registeredType) =>
        TryResolveValueType(setter, setterType, value, context, out expectedType, out registeredType, out _);

    internal bool TryResolveValueType(XamlObjectNode setter, INamedTypeSymbol? setterType,
        XamlPropertyAssignment value, BindingContext context, out ITypeSymbol? expectedType, out ITypeSymbol? registeredType,
        out IFieldSymbol? identifier)
    {
        expectedType = null;
        registeredType = null;
        if (ResolveProperty(setter, setterType, context, out identifier, out var member) is { } failure)
            return ReportTargetFailure(context, value, failure);
        if (WpfDependencyPropertyRegistrationResolver.TryResolve(identifier!, context, out var registration, out _) &&
            registration.Name == member)
            registeredType = registration.ValueType;
        // A derived CLR wrapper can hide a member without changing the inherited DP identifier.
        var propertyOwner = identifier!.ContainingType;
        var instance = TypeMemberFinder.FindProperty(propertyOwner, member);
        if (instance is { IsStatic: false, IsIndexer: false } && instance.GetMethod?.DeclaredAccessibility == Accessibility.Public)
            expectedType = instance.Type;
        else
        {
            var setters = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(propertyOwner)
                .SelectMany(type => type.GetMembers("Set" + member).OfType<IMethodSymbol>())
                .Where(method => method.IsStatic && method.DeclaredAccessibility == Accessibility.Public &&
                    method.Parameters.Length == 2 && method.ReturnsVoid &&
                    method.Parameters.All(parameter => parameter.RefKind == RefKind.None)).ToArray();
            if (setters.Length == 1) expectedType = setters[0].Parameters[1].Type;
        }
        return expectedType is not null || Fail("Cannot resolve the public value type of Setter.Property '" + member + "'.");

        bool Fail(string message) => ReportTargetFailure(context, value, message);
    }

    internal bool TryResolveBindingTarget(XamlObjectNode setter, INamedTypeSymbol? setterType,
        XamlPropertyAssignment value, BindingContext context, out INamedTypeSymbol? owner,
        out string member, out INamedTypeSymbol? receiver, out bool attached)
    {
        owner = null;
        member = string.Empty;
        receiver = targetType;
        attached = false;
        if (!hasExplicitDataType && string.IsNullOrWhiteSpace(setter.DataType))
        {
            WpfCompiledBinding.Report(context, value.Line, value.Column,
                "A compiled Style binding requires an explicit x:DataType on its Style or this Setter; a view root contract is not the styled source contract.");
            return false;
        }
        if (ResolveProperty(setter, setterType, context, out var identifier, out member) is { } failure)
            return ReportTargetFailure(context, value, failure);
        owner = identifier!.ContainingType;
        if (WpfDependencyPropertyRegistrationResolver.TryResolve(identifier, context, out var registration, out _) &&
            registration.IsReadOnly is true)
            return ReportTargetFailure(context, value, "A compiled Style binding cannot target the read-only dependency property '" + member + "'.");
        attached = TypeMemberFinder.FindProperty(owner, member) is null;
        return true;
    }

    internal bool MaySetProperty(XamlObjectNode setter, INamedTypeSymbol? setterType, BindingContext context,
        string expectedName) =>
        // Fields with the same property name can alias one WPF registration through AddOwner.
        ResolveProperty(setter, setterType, context, out _, out var member) is not null ||
        member == expectedName;

    internal bool MaySetItemTemplateContent(XamlObjectNode setter, INamedTypeSymbol? setterType, BindingContext context,
        bool onControl = false)
    {
        if (ResolveProperty(setter, setterType, context, out var identifier, out _, requireTargetType: false) is not null ||
            !WpfDependencyPropertyRegistrationResolver.TryResolve(identifier!, context, out var registration, out _))
            return true;
        var owner = registration.OwnerTypes[0];
        if (onControl && owner.Name == "ItemsControl" && registration.Name is "ItemContainerStyle" or "ItemContainerStyleSelector")
            return true;
        return owner.ContainingAssembly.Name == "PresentationFramework" &&
            (owner.Name, registration.Name) is
                ("ContentControl" or "ContentPresenter", "Content") or
                ("HeaderedItemsControl" or "HeaderedContentControl", "Header") or
                ("Control", "Template") or ("ContentPresenter", "ContentSource");
    }

    private string? ResolveProperty(XamlObjectNode setter, INamedTypeSymbol? setterType,
        BindingContext context, out IFieldSymbol? identifier, out string member, bool requireTargetType = true)
    {
        const string missingTarget = "A reactive Style setter requires one statically resolved Style.TargetType; BasedOn and dynamic target values cannot supply it.";
        identifier = null;
        member = string.Empty;
        if (targetType is null && requireTargetType) return missingTarget;
        if (setter.PropertyAssignments.Any(property => IsSetterProperty(property.PropertyName, property.XmlNamespace,
                setter, setterType, context, "TargetName")) ||
            setter.PropertyElements.Any(property => IsSetterProperty(property.PropertyName, property.XmlNamespace,
                setter, setterType, context.WithXmlNamespaces(property.XmlNamespaces), "TargetName")))
            return "Reactive Style setters with TargetName are not supported; use a native Binding for named targets.";
        var properties = setter.PropertyAssignments.Where(property => IsSetterProperty(property.PropertyName,
            property.XmlNamespace, setter, setterType, context, "Property")).ToArray();
        if (properties.Length != 1 || properties[0].Condition is not null || setter.PropertyElements.Any(property =>
                IsSetterProperty(property.PropertyName, property.XmlNamespace, setter, setterType,
                    context.WithXmlNamespaces(property.XmlNamespaces), "Property")))
            return "A reactive Style setter requires one literal Setter.Property declaration.";
        var token = properties[0].Value.Trim();
        var owner = targetType;
        member = token;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(token, out var ownerToken, out var propertyName))
        {
            member = propertyName;
            if (!WpfNativeMarkupRewriter.TryResolveTypeQName(ownerToken, context, out _, out _, out owner) || owner is null)
                return "Cannot resolve the owner of Setter.Property '" + token + "'.";
        }
        if (owner is null) return missingTarget;
        identifier = FindDependencyProperty(owner, member, context);
        return identifier is null ? "Cannot resolve a public dependency property for Setter.Property '" + token + "'." : null;
    }

    private static bool ReportTargetFailure(BindingContext context, XamlPropertyAssignment value, string message)
    {
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message,
            context.Document.FilePath, value.Line, value.Column, true));
        return false;
    }

    internal static IFieldSymbol? FindDependencyProperty(INamedTypeSymbol owner, string member, BindingContext context)
    {
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", context.Compilation, out var dp) || dp is null)
            return null;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var members = type.GetMembers(member + "Property");
            if (members.IsEmpty) continue;
            return members.OfType<IFieldSymbol>().FirstOrDefault(field => field.IsStatic &&
                field.DeclaredAccessibility == Accessibility.Public && SymbolEqualityComparer.Default.Equals(field.Type, dp));
        }
        return null;
    }
}
