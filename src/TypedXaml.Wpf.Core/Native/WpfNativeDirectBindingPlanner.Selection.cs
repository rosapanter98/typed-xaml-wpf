using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeDirectBindingPlanner
{
    private INamedTypeSymbol?[]? selectionModeStyleTargets;

    // The pair probe and the real selection must make the same decision, independent of attribute order.
    // ItemsSource has already passed its own binding checks by the time either route is registered.
    private bool CanWriteNullableSelection(XamlObjectNode node, XElement element, INamedTypeSymbol target,
        string property, ITypeSymbol valueType, BindingContext context)
    {
        if (target.ContainingAssembly.Name != "PresentationFramework" ||
            target.ToDisplayString() is not ("System.Windows.Controls.ListBox" or "System.Windows.Controls.ComboBox") ||
            FindPropertyAttribute(element, "ItemsSource") is null ||
            SelectionProperties.Count(name => FindPropertyAttribute(element, name) is not null) != 1 ||
            FindPropertyAttribute(element, "SelectionMode") is { Value: not "Single" } ||
            FindPropertyAttribute(element, "IsEditable") is { Value: not "False" } ||
            FindPropertyAttribute(element, "IsSynchronizedWithCurrentItem") is { Value: not "False" } ||
            FindPropertyAttribute(element, "Style") is not null ||
            element.Elements().Any(child => AfterDot(child.Name.LocalName) is "Style" or "SelectionMode" or "IsEditable" or "IsSynchronizedWithCurrentItem") ||
            element.Attributes().Any(a => AfterDot(a.Name.LocalName) == "SelectedItems") ||
            WpfNativeItemsSourceType.Infer(node, target, context) is not { } item)
            return false;

        selectionModeStyleTargets ??= element.Document!.Descendants(Presentation + "Setter")
            .Where(setter => setter.Attribute("Property") is { } member &&
                AfterDot(member.Value.Trim()) is "SelectionMode" or "IsEditable" or "IsSynchronizedWithCurrentItem")
            .Select(setter => SelectionStyleTarget(setter, context)).ToArray();
        if (selectionModeStyleTargets.Any(owner => owner is null || TypeMemberFinder.IsSameOrDerivedFrom(target, owner)))
            return false;

        if (property == "SelectedItem")
            return SymbolEqualityComparer.Default.Equals(item, valueType);

        // WPF obtains SelectedValue through a runtime PropertyPath. A mutable key can change
        // without a SelectionChanged event, which is the direct writer's only signal.
        return item.IsSealed && !WpfBindingPathValidator.IsRuntimeShaped(item) &&
            FindPropertyAttribute(element, "SelectedValuePath") is { } path &&
            TryResolveSteps(item, path.Value, context.Compilation, out var key) && key.Length == 1 &&
            !key[0].Notifies && key[0].Property.SetMethod is null or { IsInitOnly: true } &&
            SymbolEqualityComparer.Default.Equals(key[0].PropertyType, valueType);
    }
}
