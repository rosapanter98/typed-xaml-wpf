using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfExplicitBindingSource
{
    private const string RelativeSource = "global::System.Windows.Data.RelativeSource";
    private static readonly MarkupExpressionParser Parser = new();

    // Returns true when an explicit source was requested, even if it could not be resolved.
    internal static bool TryResolve(MarkupExtensionInfo markup, INamedTypeSymbol? targetType,
        BindingContext context, bool directNativeTarget, out INamedTypeSymbol? sourceType,
        out string? bindingOption, out string? error)
    {
        sourceType = null;
        bindingOption = null;
        error = null;
        var hasName = markup.NamedArguments.TryGetValue("ElementName", out var name);
        var hasRelativeSource = markup.NamedArguments.TryGetValue("RelativeSource", out var relativeSource);
        if (!hasName && !hasRelativeSource) return false;
        if (hasName && hasRelativeSource || markup.NamedArguments.ContainsKey("Source"))
        {
            error = "Specify only one of ElementName, RelativeSource or Source.";
            return true;
        }
        if (!directNativeTarget || context.NativeBindingArguments is null || targetType is null)
        {
            error = "Typed ElementName and RelativeSource require a direct dependency-property target in Native XAML.";
            return true;
        }
        if (hasName)
        {
            var elementName = Literal(name!);
            sourceType = WpfElementSource.Resolve(elementName, context, out error);
            if (sourceType is not null)
                bindingOption = "ElementName = " + CodeGenUtilities.EscapeStringLiteral(elementName);
            return true;
        }

        sourceType = ResolveRelativeSource(Literal(relativeSource!), targetType, context, out bindingOption, out error);
        return true;
    }

    // WPF resolves registered dependency properties before CLR wrappers.
    internal static IFieldSymbol? FindDependencyProperty(INamedTypeSymbol receiver, IPropertySymbol property,
        Compilation compilation, out WpfDependencyPropertyRegistration? registration)
    {
        registration = null;
        var dependencyProperty = compilation.GetTypeByMetadataName("System.Windows.DependencyProperty");
        for (var type = receiver; type is not null; type = type.BaseType)
        {
            var field = type.GetMembers(property.Name + "Property").OfType<IFieldSymbol>().FirstOrDefault(candidate =>
                candidate.IsStatic && SymbolEqualityComparer.Default.Equals(candidate.Type, dependencyProperty));
            if (field is null) continue;
            if (WpfDependencyPropertyRegistrationResolver.TryResolve(field, compilation, out var known, out _))
            {
                if (known.Name != property.Name ||
                    !known.OwnerTypes.Any(owner => TypeMemberFinder.IsSameOrDerivedFrom(receiver, owner)))
                    continue;
                registration = known;
            }
            return field;
        }
        return null;
    }

    private static INamedTypeSymbol? ResolveRelativeSource(string raw, INamedTypeSymbol targetType, BindingContext context,
        out string? bindingOption, out string? error)
    {
        bindingOption = null;
        error = null;
        if (!Parser.TryParseMarkupExtension(raw, out var relative) ||
            WpfMarkupExtensionSemantics.Classify(relative.Name, context) != XamlMarkupExtensionKind.RelativeSource)
        {
            error = "Use the WPF RelativeSource markup extension with Self or FindAncestor.";
            return null;
        }

        var positional = relative.PositionalArguments;
        var named = relative.NamedArguments;
        if (positional.Length is not (0 or 1 or 3) ||
            positional.Length != 0 && named.ContainsKey("Mode") ||
            positional.Length == 3 && (named.ContainsKey("AncestorType") || named.ContainsKey("AncestorLevel")) ||
            relative.Arguments.Count(argument => argument.IsNamed) != named.Count ||
            named.Keys.Any(key => key is not ("Mode" or "AncestorType" or "AncestorLevel")))
        {
            error = "Use one RelativeSource mode and specify each ancestor option at most once.";
            return null;
        }

        var ancestor = positional.Length == 3 ? positional[1] :
            named.TryGetValue("AncestorType", out var ancestorType) ? ancestorType : null;
        var level = positional.Length == 3 ? positional[2] :
            named.TryGetValue("AncestorLevel", out var ancestorLevel) ? ancestorLevel : "1";
        var mode = positional.Length != 0 ? Literal(positional[0]) :
            named.TryGetValue("Mode", out var namedMode) ? Literal(namedMode) :
            ancestor is null && !named.ContainsKey("AncestorLevel") ? null : "FindAncestor";
        if (mode == "Self" && ancestor is null && positional.Length != 3 && !named.ContainsKey("AncestorLevel"))
        {
            bindingOption = "RelativeSource = " + RelativeSource + ".Self";
            return targetType;
        }
        if (mode != "FindAncestor")
        {
            error = "Use RelativeSource Self without ancestor options, or FindAncestor. Use Binding for other modes.";
            return null;
        }
        if (ancestor is null || ResolveAncestorType(Literal(ancestor), context) is not INamedTypeSymbol source)
        {
            error = "RelativeSource FindAncestor requires a resolvable AncestorType.";
            return null;
        }
        if (source.TypeKind != TypeKind.Class ||
            context.Compilation.GetTypeByMetadataName("System.Windows.DependencyObject") is not { } dependencyObject ||
            !TypeMemberFinder.IsSameOrDerivedFrom(source, dependencyObject))
        {
            error = "Typed FindAncestor requires a DependencyObject class as AncestorType. Use Binding for other ancestor types.";
            return null;
        }
        if (!int.TryParse(Literal(level), NumberStyles.Integer, CultureInfo.InvariantCulture, out var depth) || depth < 1)
        {
            error = "RelativeSource AncestorLevel must be a positive integer.";
            return null;
        }
        bindingOption = "RelativeSource = new " + RelativeSource +
            "(global::System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(" +
            source.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "), " +
            depth.ToString(CultureInfo.InvariantCulture) + ")";
        return source;
    }

    private static ITypeSymbol? ResolveAncestorType(string raw, BindingContext context)
    {
        if (!Parser.TryParseMarkupExtension(raw, out var markup))
            return TypeResolver.ResolveTypeToken(raw, context);
        if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type ||
            markup.Arguments.Length != 1)
            return null;
        var argument = markup.Arguments[0];
        return argument.IsNamed && argument.Name is not ("Type" or "TypeName")
            ? null : TypeResolver.ResolveTypeToken(Literal(argument.Value), context);
    }

    private static string Literal(string value) => XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
}
