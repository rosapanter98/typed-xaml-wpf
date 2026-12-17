using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeVisualStates
{
    private readonly record struct Pair(string WhenTrue, string WhenFalse, int Duration);

    internal static void Validate(XamlObjectNode template, INamedTypeSymbol owner,
        WpfNativeMarkupRewriter markup, BindingContext context)
    {
        // GoToState looks at the visual root only. Compact When siblings are triggers.
        foreach (var root in template.ChildObjects)
        {
            if (root.XmlTypeName == "When" && root.XmlNamespace is WpfXmlNamespaces.TypedXaml or WpfXmlNamespaces.Presentation)
                continue;
            if (root.Condition is not null || root.FactoryMethod is not null || root.PropertyElements.IsDefaultOrEmpty)
                return;
            XamlPropertyElement? groups = null;
            foreach (var property in root.PropertyElements)
            {
                if (property.PropertyName == "VisualStateManager.CustomVisualStateManager") return;
                if (property.PropertyName == "VisualStateManager.VisualStateGroups" &&
                    property.XmlNamespace == WpfXmlNamespaces.Presentation && property.Condition is null)
                    groups = property;
            }
            if (groups is null || groups.ObjectValues.IsDefaultOrEmpty ||
                root.PropertyAssignments.Any(a => a.PropertyName == "VisualStateManager.CustomVisualStateManager")) return;

            Dictionary<string, XamlObjectNode>? states = null;
            foreach (var pair in Pairs(owner))
            {
                states ??= IndexGroups(groups);
                if (states is null) return;
                if (states.TryGetValue(pair.WhenTrue, out var group) &&
                    states.TryGetValue(pair.WhenFalse, out var other) && ReferenceEquals(group, other))
                {
                    if (pair.Duration >= 0)
                        markup.ApplyVisualTransition(group, pair.WhenTrue, pair.WhenFalse, pair.Duration, context);
                    continue;
                }
                context.Diagnostics.Add(new DiagnosticInfo("TX0240",
                    $"The ControlTemplate for '{owner.Name}' requires '{pair.WhenTrue}' and '{pair.WhenFalse}' in the same VisualStateGroup on its root.",
                    context.Document.FilePath, groups.Line, groups.Column, true));
            }
            return;
        }
    }

    // Unknown objects (including resource references) can supply states at load time.
    private static Dictionary<string, XamlObjectNode>? IndexGroups(XamlPropertyElement groups)
    {
        var states = new Dictionary<string, XamlObjectNode>(StringComparer.Ordinal);
        foreach (var group in groups.ObjectValues)
        {
            if (!IsLiteral(group, "VisualStateGroup")) return null;
            var children = group.ChildObjects;
            foreach (var property in group.PropertyElements)
            {
                if (property.PropertyName != "VisualStateGroup.States") continue;
                if (!children.IsDefaultOrEmpty || property.Condition is not null) return null;
                children = property.ObjectValues;
            }
            foreach (var state in children)
            {
                if (!IsLiteral(state, "VisualState") || state.Name is not { Length: > 0 } name ||
                    name[0] == '{' || states.ContainsKey(name)) return null;
                states.Add(name, group);
            }
        }
        return states;

        static bool IsLiteral(XamlObjectNode node, string type) =>
            node.XmlNamespace == WpfXmlNamespaces.Presentation && node.XmlTypeName == type &&
            node.Condition is null && node.FactoryMethod is null;
    }

    private static IEnumerable<Pair> Pairs(INamedTypeSymbol owner)
    {
        for (var type = owner; type is not null; type = type.BaseType)
        {
            var generated = false;
            var templated = false;
            foreach (var attribute in type.GetAttributes())
            {
                if (attribute.AttributeClass is { Name: "TemplatedControlAttribute" } marker &&
                    marker.ToDisplayString() == "TypedXaml.Wpf.TemplatedControlAttribute") templated = true;
                if (attribute.AttributeClass is not { Name: "VisualStatePairAttribute" } pair ||
                    pair.ToDisplayString() != "TypedXaml.Wpf.VisualStatePairAttribute" ||
                    attribute.ConstructorArguments.Length != 3 ||
                    attribute.ConstructorArguments[0].Value is not string whenTrue ||
                    attribute.ConstructorArguments[1].Value is not string whenFalse ||
                    attribute.ConstructorArguments[2].Value is not int duration)
                    continue;
                generated = true;
                yield return new Pair(whenTrue, whenFalse, duration);
            }

            // Editor compilations may contain the source before component generation.
            if (generated || !templated || type.DeclaringSyntaxReferences.IsDefaultOrEmpty) continue;
            foreach (var member in type.GetMembers())
            {
                if (member is not IPropertySymbol { Type.SpecialType: SpecialType.System_Boolean } property) continue;
                var attributes = property.GetAttributes();
                var state = attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.VisualStateAttribute");
                if (state is null || state.ConstructorArguments.Length != 2 ||
                    state.ConstructorArguments[0].Value is not string whenTrue ||
                    state.ConstructorArguments[1].Value is not string whenFalse ||
                    !attributes.Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.DependencyPropertyAttribute")) continue;
                var duration = state.NamedArguments.FirstOrDefault(a => a.Key == "Duration").Value.Value as int? ?? -1;
                yield return new Pair(whenTrue, whenFalse, duration);
            }
        }
    }
}
