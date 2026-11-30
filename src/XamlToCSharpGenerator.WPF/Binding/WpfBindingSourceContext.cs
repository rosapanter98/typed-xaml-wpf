using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Binding;

// WPF's source selection depends on both the registered DP and the actual target.
// A Style target is only a constraint on that target, unlike a direct object node.
internal static class WpfBindingSourceContext
{
    internal static bool? UsesInheritedDataContext(WpfDependencyPropertyRegistration registration,
        INamedTypeSymbol? receiver, BindingContext context, bool allowDerivedReceiver)
    {
        if (registration.OwnerTypes.IsDefaultOrEmpty) return null;
        var originalOwner = registration.OwnerTypes[0];
        if (registration.Name == "DataContext")
        {
            if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element) ||
                !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkContentElement", context.Compilation, out var content) ||
                element is null || content is null)
                return null;
            return Same(originalOwner, element) || Same(originalOwner, content);
        }
        if (registration.Name != "Content") return false;
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContentControl", context.Compilation, out var control) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContentPresenter", context.Compilation, out var presenter) ||
            control is null || presenter is null) return null;
        // ContentPresenter adds an owner to ContentControl's Content DP. Canonical
        // metadata exposes either field, whereas source aliases retain the original owner.
        if (!Same(originalOwner, control) && !Same(originalOwner, presenter)) return false;
        if (receiver is null) return null;
        if (TypeMemberFinder.IsSameOrDerivedFrom(receiver, presenter)) return true;
        if (allowDerivedReceiver && TypeMemberFinder.IsSameOrDerivedFrom(presenter, receiver)) return null;
        return false;
    }

    internal static bool IsContentPresenter(INamedTypeSymbol? type, Compilation compilation) =>
        type is not null &&
        WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContentPresenter", compilation, out var presenter) &&
        presenter is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, presenter);

    internal static bool? IsContentProperty(string name, string propertyXmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? receiver, BindingContext context)
    {
        if (!IsContentPresenter(receiver, context.Compilation) || propertyXmlNamespace == WpfXmlNamespaces.Xaml ||
            propertyXmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            propertyXmlNamespace == WpfXmlNamespaces.BlendDesign) return false;
        var owner = receiver;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var member))
        {
            if (member != "Content") return false;
            owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
        }
        else if (name != "Content" || propertyXmlNamespace.Length != 0) return false;
        if (owner is null || !WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty",
                context.Compilation, out var dependencyProperty) || dependencyProperty is null) return null;
        // A hidden CLR Content wrapper leaves the inherited DP intact. A hiding
        // ContentProperty declaration instead prevents proof past that boundary.
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var members = type.GetMembers("ContentProperty");
            if (members.IsEmpty) continue;
            foreach (var candidate in members)
            {
                if (candidate is not IFieldSymbol { IsStatic: true } field || !Same(field.Type, dependencyProperty)) continue;
                if (field.DeclaredAccessibility != Accessibility.Public ||
                    !context.Compilation.IsSymbolAccessibleWithin(field, context.Compilation.Assembly) ||
                    !WpfDependencyPropertyRegistrationResolver.TryResolve(field, context, out var registration, out _) ||
                    registration.Name != "Content") return null;
                return UsesInheritedDataContext(registration, receiver, context, allowDerivedReceiver: false);
            }
            return null;
        }
        return null;
    }

    private static bool Same(ISymbol? left, ISymbol? right) =>
        left is not null && right is not null && SymbolEqualityComparer.Default.Equals(left, right);
}
