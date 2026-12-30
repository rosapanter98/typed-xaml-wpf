using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TypedXaml.Wpf.Core.Binding;

internal sealed record WpfDependencyPropertyRegistration(
    ITypeSymbol ValueType, string Name, ImmutableArray<INamedTypeSymbol> OwnerTypes, bool? IsReadOnly);

// Proves registration identity from source operations. Only canonical published
// WPF metadata members have a trusted wrapper/accessor type mapping.
internal static class WpfDependencyPropertyRegistrationResolver
{
    internal static bool TryResolve(IFieldSymbol field, BindingContext context,
        out WpfDependencyPropertyRegistration registration, out string? reason) =>
        TryResolve(field, context.Compilation, out registration, out reason);

    internal static bool TryResolve(IFieldSymbol field, Compilation compilation,
        out WpfDependencyPropertyRegistration registration, out string? reason) =>
        new Resolver(compilation).ResolveField(field, out registration, out reason);

    internal static bool TryResolveBindingTarget(IFieldSymbol field, BindingContext context,
        out WpfDependencyPropertyRegistration registration) =>
        new Resolver(context.Compilation).ResolveField(field, out registration, out _, allowConstructedTarget: true);

    internal static bool HasCanonicalColumnSortIdentity(IFieldSymbol field, BindingContext context)
    {
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation,
                out var element) || element is null) return false;
        const string metadataName = "System.Windows.Controls.DataGridColumn";
        var owner = element.ContainingAssembly.GetTypeByMetadataName(metadataName) ??
            element.ContainingAssembly.ResolveForwardedType(metadataName);
        var canonical = owner?.GetMembers("SortMemberPathProperty").OfType<IFieldSymbol>().SingleOrDefault();
        if (canonical is null) return false;
        var resolver = new Resolver(context.Compilation, canonical);
        return resolver.ResolveField(field, out _, out _) && resolver.ResolvedColumnSortIdentity;
    }

    private sealed class Resolver
    {
        private readonly Compilation compilation;
        private readonly INamedTypeSymbol? dependencyProperty;
        private readonly ITypeSymbol? dependencyPropertyKey;
        private readonly HashSet<IFieldSymbol> resolving = new(SymbolEqualityComparer.Default);
        private readonly IFieldSymbol? canonicalColumnSort;
        internal bool ResolvedColumnSortIdentity { get; private set; }

        internal Resolver(Compilation compilation, IFieldSymbol? canonicalColumnSort = null)
        {
            this.compilation = compilation;
            this.canonicalColumnSort = canonicalColumnSort;
            WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", compilation, out dependencyProperty);
            dependencyPropertyKey = dependencyProperty?.GetMembers("RegisterReadOnly").OfType<IMethodSymbol>()
                .FirstOrDefault(method => method.IsStatic)?.ReturnType;
        }

        internal bool ResolveField(IFieldSymbol field, out WpfDependencyPropertyRegistration registration, out string? reason,
            bool allowConstructedTarget = false)
        {
            if (dependencyProperty is null || !field.IsStatic || !field.IsReadOnly ||
                !(Same(field.Type, dependencyProperty) || Same(field.Type, dependencyPropertyKey)))
                return Unsupported("A canonical static readonly DependencyProperty or DependencyPropertyKey field is required.", out registration, out reason);
            if (!resolving.Add(field.OriginalDefinition))
                return Unsupported("The dependency-property field aliases form a cycle.", out registration, out reason);
            try
            {
                // Only the dedicated column-sort query supplies this exact framework
                // field. Its alias/AddOwner chain must reach the same DP instance;
                // matching registration names or owner types alone is insufficient.
                if (Same(field, canonicalColumnSort))
                {
                    ResolvedColumnSortIdentity = true;
                    registration = new WpfDependencyPropertyRegistration(
                        compilation.GetSpecialType(SpecialType.System_String), "SortMemberPath",
                        ImmutableArray.Create(field.ContainingType), IsReadOnly: null);
                    reason = null;
                    return true;
                }
                if (field.DeclaringSyntaxReferences.IsDefaultOrEmpty)
                    return ResolveMetadata(field, out registration, out reason);
                var genericOwner = field.ContainingType.IsGenericType;
                if (genericOwner && !allowConstructedTarget)
                    return Unsupported("Source registration in a generic declaring type requires type substitution and is not supported.", out registration, out reason);
                foreach (var reference in field.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax() is not VariableDeclaratorSyntax { Initializer: { } initializer }) continue;
                    var operation = compilation.GetSemanticModel(reference.SyntaxTree).GetOperation(initializer.Value);
                    if (operation is null) continue;
                    if (!genericOwner) return ResolveValue(operation, out registration, out reason);

                    // The initializer belongs to Picker<T>, while this lookup may be on
                    // Picker<Customer>. Let Roslyn substitute even nested type arguments
                    // through the wrapper, but only after proving the open registration.
                    if (operation is IInvocationOperation { TargetMethod.Name: "Register" } &&
                        ResolveValue(operation, out registration, out reason) &&
                        Same(registration.OwnerTypes[0], field.ContainingType.OriginalDefinition) &&
                        TypeMemberFinder.FindProperty(field.ContainingType, registration.Name) is { IsStatic: false } wrapper &&
                        Same(wrapper.ContainingType, field.ContainingType) &&
                        Same(wrapper.OriginalDefinition.Type, registration.ValueType))
                    {
                        registration = registration with
                        {
                            ValueType = wrapper.Type,
                            OwnerTypes = ImmutableArray.Create(field.ContainingType)
                        };
                        return true;
                    }
                    return Unsupported("The constructed dependency-property registration cannot be proven.", out registration, out reason);
                }
                return Unsupported("The source field has no supported direct initializer; static-constructor assignments are not supported.", out registration, out reason);
            }
            finally { resolving.Remove(field.OriginalDefinition); }
        }

        private bool ResolveValue(IOperation operation, out WpfDependencyPropertyRegistration registration, out string? reason)
        {
            if (operation is IConversionOperation conversion && !conversion.Conversion.IsUserDefined)
                return ResolveValue(conversion.Operand, out registration, out reason);
            if (operation is IParenthesizedOperation parenthesized)
                return ResolveValue(parenthesized.Operand, out registration, out reason);
            if (operation is IFieldReferenceOperation field)
                return ResolveField(field.Field, out registration, out reason);
            if (operation is IPropertyReferenceOperation property && property.Instance is { } key &&
                property.Property.Name == "DependencyProperty" && Same(property.Property.ContainingType, dependencyPropertyKey) &&
                Same(property.Property.Type, dependencyProperty))
                return ResolveValue(key, out registration, out reason);
            if (operation is not IInvocationOperation invocation || !Same(invocation.TargetMethod.ContainingType, dependencyProperty))
                return Unsupported("The initializer is not a proven canonical registration, field alias, key projection or AddOwner chain.", out registration, out reason);

            var method = invocation.TargetMethod;
            if (!method.IsStatic && method.Name == "AddOwner" && invocation.Instance is { } instance)
            {
                if (Argument(invocation, 0) is not ITypeOfOperation { TypeOperand: INamedTypeSymbol owner })
                    return Unsupported("AddOwner requires a statically bound typeof owner.", out registration, out reason);
                if (!ResolveValue(instance, out registration, out reason)) return false;
                if (!registration.OwnerTypes.Any(existing => Same(existing, owner)))
                    registration = registration with { OwnerTypes = registration.OwnerTypes.Add(owner) };
                return true;
            }
            if (!method.IsStatic || method.Name is not ("Register" or "RegisterAttached" or "RegisterReadOnly" or "RegisterAttachedReadOnly"))
                return Unsupported("Only canonical Register, RegisterAttached and read-only registration methods are supported.", out registration, out reason);
            var nameArgument = Argument(invocation, 0);
            if (nameArgument is null || !nameArgument.ConstantValue.HasValue || nameArgument.ConstantValue.Value is not string name || name.Length == 0 ||
                Argument(invocation, 1) is not ITypeOfOperation { TypeOperand: { } valueType } ||
                Argument(invocation, 2) is not ITypeOfOperation { TypeOperand: INamedTypeSymbol registeredOwner })
                return Unsupported("Registration requires a constant name and statically bound typeof value and owner types.", out registration, out reason);
            registration = new WpfDependencyPropertyRegistration(valueType, name, ImmutableArray.Create(registeredOwner),
                method.Name is "RegisterReadOnly" or "RegisterAttachedReadOnly");
            reason = null;
            return true;
        }

        private bool ResolveMetadata(IFieldSymbol field, out WpfDependencyPropertyRegistration registration, out string? reason)
        {
            var owner = field.ContainingType;
            if (!Same(field.Type, dependencyProperty) || field.DeclaredAccessibility != Accessibility.Public ||
                !IsCanonicalMetadataOwner(field) ||
                !field.Name.EndsWith("Property", StringComparison.Ordinal) || field.Name.Length == "Property".Length)
                return Unsupported("Custom or noncanonical metadata registrations cannot be proven from CLR wrapper names.", out registration, out reason);
            var name = field.Name.Substring(0, field.Name.Length - "Property".Length);
            var wrapper = TypeMemberFinder.FindProperty(owner, name);
            ITypeSymbol? valueType = wrapper is { IsStatic: false, DeclaredAccessibility: Accessibility.Public } && wrapper.Parameters.IsEmpty
                ? wrapper.Type : null;
            if (valueType is null)
            {
                var getters = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner)
                    .SelectMany(type => type.GetMembers("Get" + name).OfType<IMethodSymbol>())
                    .Where(method => method.IsStatic && !method.IsGenericMethod && !method.ReturnsVoid &&
                        method.DeclaredAccessibility == Accessibility.Public && method.Parameters.Length == 1 &&
                        method.Parameters[0].RefKind == RefKind.None).ToArray();
                if (getters.Length > 0 && getters.All(getter => Same(getter.ReturnType, getters[0].ReturnType)))
                    valueType = getters[0].ReturnType;
            }
            if (valueType is null)
                return Unsupported("The canonical WPF metadata field has no published wrapper or unambiguous attached getter type.", out registration, out reason);
            // The mapping proves the published value type/access owner, not DP read-only state.
            registration = new WpfDependencyPropertyRegistration(valueType, name, ImmutableArray.Create(owner), IsReadOnly: null);
            reason = null;
            return true;
        }

        private bool IsCanonicalMetadataOwner(IFieldSymbol field)
        {
            var owner = field.ContainingType;
            if (WpfKnownTypeResolver.TryResolve(owner.ContainingNamespace.ToDisplayString(), owner.MetadataName,
                    compilation, out var knownOwner) && Same(owner, knownOwner)) return true;
            // DatePicker and Calendar also have stock registrations outside the BAML known-type table.
            if (owner.ContainingNamespace.ToDisplayString() == "System.Windows.Controls" &&
                owner.MetadataName is "DatePicker" or "Calendar" &&
                field.Name is "SelectedDateProperty" or "DisplayDateProperty" or "DisplayDateStartProperty" or "DisplayDateEndProperty" &&
                WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var frameworkElement) &&
                frameworkElement is not null)
            {
                var controlName = "System.Windows.Controls." + owner.MetadataName;
                var assembly = frameworkElement.ContainingAssembly;
                return Same(owner, assembly.GetTypeByMetadataName(controlName) ?? assembly.ResolveForwardedType(controlName));
            }
            // AutomationProperties is outside the BAML known-type table. Anchor
            // its metadata to WPF's UIElement assembly, without changing QName lookup.
            const string metadataName = "System.Windows.Automation.AutomationProperties";
            if (owner.MetadataName != "AutomationProperties" ||
                owner.ContainingNamespace.ToDisplayString() != "System.Windows.Automation" ||
                !WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", compilation, out var element) ||
                element is null) return false;
            var canonicalOwner = element.ContainingAssembly.GetTypeByMetadataName(metadataName) ??
                element.ContainingAssembly.ResolveForwardedType(metadataName);
            return Same(owner, canonicalOwner);
        }

        private static IOperation? Argument(IInvocationOperation invocation, int ordinal) =>
            invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == ordinal)?.Value;

        private static bool Same(ISymbol? left, ISymbol? right) =>
            left is not null && right is not null && SymbolEqualityComparer.Default.Equals(left, right);

        private static bool Unsupported(string message, out WpfDependencyPropertyRegistration registration, out string? reason)
        {
            registration = null!;
            reason = message;
            return false;
        }
    }
}
