using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace TypedXaml.Wpf.Core.Binding;

internal static partial class WpfBindingPathValidator
{
    // A setter on a container can change the source of every binding below it,
    // including while a trigger is active. Never migrate those paths as root reads.
    private static bool StyleMaySetDataContext(XamlObjectNode owner, INamedTypeSymbol? ownerType,
        BindingContext context, WpfNativeResourceLookup? resources)
    {
        var style = ReadStyle(owner, "Style");
        if (style is null) return false;
        var visited = new HashSet<(int, int)>();
        while (style is not null)
        {
            if (!visited.Add((style.Line, style.Column)) || CheckStyle(style)) return true;
            style = ReadStyle(style, "BasedOn");
        }
        return false;

        XamlObjectNode? ReadStyle(XamlObjectNode node, string member)
        {
            foreach (var property in node.PropertyElements)
                if (LocalProperty(property.PropertyName) == member)
                    return property.ObjectValues.Length == 1 ? property.ObjectValues[0] : null;
            if (resources is null) return null;
            foreach (var assignment in node.PropertyAssignments)
            {
                if (LocalProperty(assignment.PropertyName) != member) continue;
                if (MarkupParser.TryParseMarkupExtension(assignment.Value, out var markup) &&
                    WpfMarkupExtensionSemantics.Classify(markup.Name, context.WithXmlNamespaces(node.XmlNamespaces)) ==
                        XamlMarkupExtensionKind.StaticResource &&
                    markup.Arguments.Length == 1 && markup.Arguments[0] is { Name: null or "ResourceKey" } argument &&
                    WpfNativeResourceLookup.ReadLiteralKey(XamlQuotedValueSemantics.TrimAndUnquote(argument.RawValue ?? argument.Value)) is { } key)
                    return resources.FindStableStaticResource(node, key, assignment, resolvingBasedOn: member == "BasedOn");
                // Any local Style, including {x:Null}, suppresses implicit lookup.
                return null;
            }
            return member == "Style" && ownerType is not null ? resources.FindAuthoredImplicitStyle(node, ownerType) : null;
        }

        bool CheckStyle(XamlObjectNode style)
        {
            var local = context.WithXmlNamespaces(style.XmlNamespaces);
            var type = TypeResolver.ResolveTypeSymbol(style.XmlNamespace, style.XmlTypeName, style.TypeArguments, local);
            if (WpfNativeStyleScope.Create(style, type, local, normalizedObjectTarget: null) is not { } scope) return false;
            return Visit(style);

            bool Visit(XamlObjectNode node)
            {
                if (node.XmlTypeName == "Setter")
                {
                    var active = local.WithXmlNamespaces(node.XmlNamespaces);
                    var setter = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, active);
                    return WpfNativeStyleScope.UsesInheritedDataContext(node, setter, active, scope) != false;
                }
                return node.ChildObjects.Any(Visit) || node.PropertyElements.Any(property =>
                    LocalProperty(property.PropertyName) is "Setters" or "Triggers" &&
                    property.ObjectValues.Any(Visit));
            }
        }
    }

    private static bool CanMigrateDisplay(MarkupExtensionInfo markup, XamlObjectNode owner, INamedTypeSymbol target,
        XamlPropertyAssignment position, BindingContext context, WpfNativeResourceLookup? resources,
        bool oneWayTarget, out MarkupExtensionArgument? option)
    {
        option = null;
        foreach (var arg in markup.Arguments)
        {
            if (!arg.IsNamed || arg.Name is "Path" or "Mode") continue;
            if (option.HasValue || arg.RawValue is null) return false;
            option = arg;
        }
        return option switch
        {
            null => oneWayTarget,
            { Name: "StringFormat" } => oneWayTarget && position.PropertyName == "Text",
            { Name: "Converter", RawValue: { } raw } => position.PropertyName == "Visibility" &&
                CanMigrateVisibility(raw, owner, target, position, context, resources),
            _ => false
        };
    }

    private static bool IsSupportedDisplayFormat(ITypeSymbol source, MarkupExtensionArgument option)
    {
        var numeric = WpfCompiledBinding.IsNumericColumn(source);
        if (!numeric && source.SpecialType != SpecialType.System_DateTime) return false;
        var raw = option.RawValue!;
        var value = WpfBindingLiteral.ReadMarkupText(option);
        if (value.StartsWith("{}", StringComparison.Ordinal)) value = value.Substring(2);
        else if (value.StartsWith("{", StringComparison.Ordinal)) return false;
        // WPF and the typed parser must agree on the same literal. Never migrate
        // nested markup, escaped delimiters or formats requiring additional values.
        if (value.Length == 0 || raw.Any(c => c is '\\' or '\n' or '\r' or '\t') ||
            !Emission.WpfNativeDirectBindingEmitter.TryParseSingleCompositeFormat(value, out _, out var spec, out _))
            return false;
        if (spec is null) return true;
        if (!numeric)
            return spec.Length == 1
                ? "dDfFgGMmOoRrstTuUYy".IndexOf(spec[0]) >= 0
                : spec.All(c => "dfFghHKmMstyz:/.- ".IndexOf(c) >= 0) && spec.Any(char.IsLetter) &&
                  !spec.Contains("ffffffff") && !spec.Contains("FFFFFFFF");

        if (!char.IsLetter(spec[0]))
            return spec.Any(c => c is '0' or '#') && spec.All(c => "0#.,% +-".IndexOf(c) >= 0);
        if (spec.Length > 3 || spec.Skip(1).Any(c => c is < '0' or > '9')) return false;
        return char.ToUpperInvariant(spec[0]) switch
        {
            'C' or 'E' or 'F' or 'G' or 'N' or 'P' => true,
            'D' or 'X' => source.SpecialType is not (SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal),
            'R' => source.SpecialType is SpecialType.System_Double or SpecialType.System_Single,
            _ => false
        };
    }

    private static bool CanMigrateVisibility(string raw, XamlObjectNode owner, INamedTypeSymbol target,
        XamlPropertyAssignment position, BindingContext context, WpfNativeResourceLookup? resources)
    {
        // The key is arbitrary. Follow the actual lexical resource scopes and
        // require both the WPF extension and the resolved converter's identity.
        if (resources is null ||
            !IsStockOneWayDisplayProperty(target, "Visibility", context.Compilation) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", context.Compilation, out var ui) ||
            ui is null || !SymbolEqualityComparer.Default.Equals(TypeMemberFinder.FindProperty(target, "Visibility")?.ContainingType, ui) ||
            !MarkupParser.TryParseMarkupExtension(raw, out var converter) ||
            WpfMarkupExtensionSemantics.Classify(converter.Name, context) != XamlMarkupExtensionKind.StaticResource ||
            converter.Arguments.Length != 1 ||
            converter.Arguments[0] is not { Name: null or "ResourceKey", RawValue: { } key } ||
            key.Length == 0 || key.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
            resources.FindStableStaticResource(owner, key, position) is not
                { Condition: null, FactoryMethod: null, ConstructorArguments.IsDefaultOrEmpty: true } resource ||
            !WpfVisibilityBinding.HasConverter(context.Compilation)) return false;
        var actual = TypeResolver.ResolveTypeSymbol(resource.XmlNamespace, resource.XmlTypeName, resource.TypeArguments,
            context.WithXmlNamespaces(resource.XmlNamespaces));
        return SymbolEqualityComparer.Default.Equals(actual,
            context.Compilation.GetTypeByMetadataName("System.Windows.Controls.BooleanToVisibilityConverter"));
    }
}
