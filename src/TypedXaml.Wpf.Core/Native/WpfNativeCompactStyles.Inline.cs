using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeCompactStyles
{
    private readonly Dictionary<(int, int), XElement> inlineOwners = new();
    private readonly Dictionary<XElement, INamedTypeSymbol> inlineTargets = new();

    internal void BindInline(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        if (!inlineOwners.TryGetValue((node.Line, node.Column), out var host)) return;
        if (type is null || host.Name.Namespace != Wpf || !WpfNativeTemplateBindings.IsVisualElement(type, context) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element) ||
            !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, element?.ContainingAssembly))
        {
            Report(host, "Inline When requires a stock WPF visual element.", context);
            return;
        }
        inlineTargets[host] = type;
        foreach (var when in host.Elements(When))
        {
            var condition = when.Attribute("Condition");
            if (condition is null || context.DataType is not { } model || !context.CompiledBindingsAllowed ||
                !WpfCompiledBinding.IsReadSource(model, requiresNotifications: true, explicitSource: false) ||
                !WpfNativeBooleanGuard.IsBooleanPath(condition.Value.Trim(), context, model))
                Report(condition ?? (XObject)when,
                    "Inline When Condition requires one public Boolean property on a typed, notifying model.", context);
            else
            {
                var (line, column) = WpfBindingMigrationEdits.Position(condition);
                // The marker is internal. It works even in a view with no declared tx prefix.
                var source = context.WithXmlNamespaces(context.XmlNamespaces.SetItem("tx", WpfXmlNamespaces.TypedXaml));
                var assignment = new XamlPropertyAssignment("Binding", "",
                    "{tx:Bind " + condition.Value.Trim() + ", Mode=OneWay}", false, line, column);
                if (WpfCompiledBinding.TryBindNativeTrigger(assignment, type, source, out var expression))
                    bindings.Add(new ResolvedPropertyAssignment("Binding", expression, null, null, line, column,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                            PropertyFieldName: null, BindingKind: WpfCompiledBinding.BindingKind)));
                else Report(condition, "Cannot compile this inline When condition.", context);
            }
            if (when.HasElements || !Properties(when).Any(a => a != condition))
                Report(when, "Inline When requires at least one setter attribute and no child elements.", context);
        }
    }

    private void ExpandInline(XElement owner, INamedTypeSymbol target, BindingContext context)
    {
        var style = CreateInlineStyle(owner, context);
        var triggers = new XElement(Wpf + "Style.Triggers");
        foreach (var when in owner.Elements(When).Where(declarations.Contains).ToArray())
        {
            var condition = when.Attribute("Condition")!;
            var setters = new List<XElement>();
            foreach (var property in Properties(when).Where(a => a != condition))
            {
                if (property.Name == "DataContext")
                    Report(property, "Inline When cannot replace its own DataContext.", context);
                else AddSetter(setters, target, property, null, context);
            }
            // Compact previews retain the authored condition in place of generated factories.
            var binding = new XAttribute("Binding", condition.Value.StartsWith("{", StringComparison.Ordinal)
                ? condition.Value : "{Binding " + condition.Value.Trim() + ", Mode=OneWay}");
            NativeXamlSourceMap.CopyOrigin(condition, binding);
            Properties(when).Remove();
            when.Name = Wpf + "DataTrigger";
            when.Add(binding, new XAttribute("Value", "True"));
            when.ReplaceNodes(setters);
            when.Remove();
            triggers.Add(when);
        }
        style.Add(triggers);
    }

    internal static XElement CreateInlineStyle(XElement owner, BindingContext context)
    {
        var prefix = owner.GetPrefixOfNamespace(Wpf);
        var style = new XElement(Wpf + "Style", new XAttribute("TargetType",
            string.IsNullOrEmpty(prefix) ? owner.Name.LocalName : prefix + ":" + owner.Name.LocalName));
        if (owner.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal)) is { } conflict)
        {
            // Hover.* and the other state setters have already become a Style without a source position.
            if (!((System.Xml.IXmlLineInfo)conflict).HasLineInfo() && owner.Elements(When).FirstOrDefault() is { } when)
                Report(when, "tx:When cannot be combined with inline state setters such as Hover.Background on the same element. Move one of them to a keyed Style.", context);
            else Report(conflict, "An inline style is already present. Move it to a keyed resource and use Style=\"{StaticResource ...}\".", context);
            return style;
        }
        if (owner.Attribute("Style") is { } existing)
        {
            if (!existing.Value.TrimStart().StartsWith("{StaticResource ", StringComparison.Ordinal))
                Report(existing, "Inline styles require a StaticResource for the base Style.", context);
            var basedOn = new XAttribute("BasedOn", existing.Value);
            NativeXamlSourceMap.CopyOrigin(existing, basedOn);
            existing.Remove();
            style.Add(basedOn);
        }
        else WpfNativeImplicitStyle.Extend(style, owner, context);
        var property = new XElement(Wpf + (owner.Name.LocalName + ".Style"), style);
        // Owner resources must precede references from BasedOn or inline setters.
        if (owner.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)) is { } resources)
            resources.AddAfterSelf(property);
        else owner.AddFirst(property);
        return style;
    }
}
