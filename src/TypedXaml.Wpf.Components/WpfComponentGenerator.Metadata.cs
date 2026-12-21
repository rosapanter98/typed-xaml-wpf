using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static string? MetadataError(Compilation compilation, IPropertySymbol property, bool readOnly,
        bool hasAcceptedState, out string metadata, out string hook)
    {
        metadata = hook = "";
        var owner = property.ContainingType;
        var type = property.Type;
        var signature = type.ToDisplayString(Signature);
        var attribute = property.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.DependencyPropertyAttribute");
        if (attribute is null) return "Cannot resolve [DependencyProperty].";
        var options = new Dictionary<string, TypedConstant>();
        foreach (var pair in attribute.NamedArguments)
        {
            if (pair.Value.Kind == TypedConstantKind.Error ||
                pair.Key is "DefaultMember" or "Changed" or "Coerce" or "Validate" &&
                (pair.Value.Kind != TypedConstantKind.Primitive || string.IsNullOrWhiteSpace(pair.Value.Value as string)))
                return $"Specify a valid {pair.Key} for '{property.Name}'.";
            options[pair.Key] = pair.Value;
        }

        if (attribute.ConstructorArguments.Length == 1)
        {
            if (options.ContainsKey("Default")) return "Use either a positional default or Default.";
            if (attribute.ConstructorArguments[0].Kind == TypedConstantKind.Error)
                return $"Specify a valid Default for '{property.Name}'.";
            options.Add("Default", attribute.ConstructorArguments[0]);
        }

        var twoWay = options.TryGetValue("TwoWay", out var mode) && mode.Value is true;
        if (twoWay && readOnly) return "TwoWay requires a public setter.";

        var initial = $"default({signature})";
        if (options.TryGetValue("DefaultMember", out var member))
        {
            if (options.ContainsKey("Default")) return "Specify either Default or DefaultMember.";
            var name = (string)member.Value!;
            var expression = DefaultMember(owner, name, type);
            if (expression is null)
                return $"DefaultMember '{name}' must be a static field, readable property or parameterless method returning {signature}.";
            initial = expression;
        }
        else if (options.TryGetValue("Default", out var value))
        {
            var expression = DefaultConstant(compilation, type, value);
            if (expression is null)
                return $"Default must be a constant compatible with {signature}. Use DefaultMember for other values.";
            initial = expression;
        }

        var sender = $"(({TypeName(owner)})target)";
        if (ChangeError(compilation, property, options, sender, hasAcceptedState, out var changed, out hook) is { } changeError)
            return changeError;
        if (!readOnly && options.Count == 0 && changed == "null") return null;

        var coerce = "null";
        if (options.TryGetValue("Coerce", out var coercion))
        {
            var name = (string)coercion.Value!;
            var callbacks = owner.GetMembers(name).OfType<IMethodSymbol>().Where(m =>
                Matches(m, false, type) && SymbolEqualityComparer.Default.Equals(m.ReturnType, type) ||
                m.ReturnType.SpecialType == SpecialType.System_Object && Matches(m, true,
                    compilation.GetTypeByMetadataName("System.Windows.DependencyObject"), compilation.GetSpecialType(SpecialType.System_Object))).ToArray();
            if (callbacks.Length != 1)
                return $"Coerce '{name}' must uniquely match {signature} {name}({signature}) or static object {name}(DependencyObject, object).";
            coerce = callbacks[0].IsStatic ? $"@{name}" : $"(target, value) => {sender}.@{name}(({signature})value)";
        }

        var flags = new List<string>();
        if (twoWay) flags.Add("global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault");
        if (options.TryGetValue("AffectsMeasure", out var measure) && measure.Value is true)
            flags.Add("global::System.Windows.FrameworkPropertyMetadataOptions.AffectsMeasure");
        metadata = flags.Count > 0
            ? $", new global::System.Windows.FrameworkPropertyMetadata({initial}, {string.Join(" | ", flags)}, {changed}, {coerce})"
            : $", new global::System.Windows.PropertyMetadata({initial}, {changed}, {coerce})";
        if (options.TryGetValue("Validate", out var validation))
        {
            var name = (string)validation.Value!;
            if (owner.GetMembers(name).OfType<IMethodSymbol>().Count(m =>
                    Matches(m, true, type) && m.ReturnType.SpecialType == SpecialType.System_Boolean) != 1)
                return $"Validate '{name}' must match static bool {name}({signature}).";
            metadata += $", value => {TypeName(owner)}.@{name}(({signature})value)";
        }
        return null;
    }

    private static string? ChangeError(Compilation compilation, IPropertySymbol property,
        Dictionary<string, TypedConstant> options, string sender, bool hasState, out string changed, out string hook)
    {
        var owner = property.ContainingType;
        var type = property.Type;
        var signature = type.ToDisplayString(Signature);
        var convention = $"On{property.Name}Changed";
        var partials = owner.GetMembers(convention).OfType<IMethodSymbol>().Where(IsPartialImplementation).ToArray();
        hook = "";
        changed = "null";
        string? callback = null;
        var newValue = $"({signature})args.NewValue";
        if (partials.Length != 0)
        {
            if (options.ContainsKey("Changed")) return $"Specify either Changed or a partial {convention} hook.";
            if (partials.Length != 1 || partials[0].DeclaredAccessibility != Accessibility.Private ||
                !partials[0].ReturnsVoid || !Matches(partials[0], false, type))
                return $"Use partial void {convention}({signature} value).";
            var syntax = (MethodDeclarationSyntax)partials[0].DeclaringSyntaxReferences[0].GetSyntax();
            var prefix = syntax.Modifiers.Any(SyntaxKind.PrivateKeyword) ? "private " : "";
            hook = $"\n\n    {prefix}partial void {convention}({signature} @{partials[0].Parameters[0].Name});";
            callback = $"{sender}.{convention}({newValue})";
        }
        else if (options.TryGetValue("Changed", out var change))
        {
            var name = (string)change.Value!;
            var callbacks = owner.GetMembers(name).OfType<IMethodSymbol>().Where(m => m.ReturnsVoid &&
                (Matches(m, false, type) || Matches(m, false, type, type) ||
                 Matches(m, true, compilation.GetTypeByMetadataName("System.Windows.DependencyObject"),
                     compilation.GetTypeByMetadataName("System.Windows.DependencyPropertyChangedEventArgs")))).ToArray();
            if (callbacks.Length != 1)
                return $"Changed '{name}' must uniquely match void {name}({signature}), void {name}({signature}, {signature}) or static void {name}(DependencyObject, DependencyPropertyChangedEventArgs).";
            var oldValue = callbacks[0].Parameters.Length == 2 ? $"({signature})args.OldValue, " : "";
            if (callbacks[0].IsStatic && !hasState)
            {
                changed = $"@{name}";
                return null;
            }
            callback = callbacks[0].IsStatic
                ? $"{TypeName(owner)}.@{name}(target, args)"
                : $"{sender}.@{name}({oldValue}{newValue})";
        }

        if (hasState)
        {
            var update = $"{sender}.__Update{property.Name}State(true)";
            callback = callback is null ? update : $"{{ {callback}; {update}; }}";
        }
        if (callback is not null) changed = $"(target, args) => {callback}";
        return null;
    }

    private static bool IsPartialImplementation(IMethodSymbol method) =>
        !method.IsPartialDefinition && method.PartialDefinitionPart is null &&
        method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is MethodDeclarationSyntax syntax &&
            syntax.Modifiers.Any(SyntaxKind.PartialKeyword));

    private static bool Matches(IMethodSymbol method, bool isStatic, params ITypeSymbol?[] parameters)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsStatic != isStatic || method.IsGenericMethod ||
            method.ReturnsByRef || method.ReturnsByRefReadonly || method.IsPartialDefinition && method.PartialImplementationPart is null ||
            method.Parameters.Length != parameters.Length) return false;
        for (var i = 0; i < parameters.Length; i++)
            if (method.Parameters[i].RefKind != RefKind.None ||
                !SymbolEqualityComparer.Default.Equals(method.Parameters[i].Type, parameters[i])) return false;
        return true;
    }

    private static ITypeSymbol UnderlyingType(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : type;

    private static string? DefaultMember(INamedTypeSymbol owner, string name, ITypeSymbol type)
    {
        foreach (var member in owner.GetMembers(name))
        {
            var source = member switch
            {
                IFieldSymbol { IsStatic: true, CanBeReferencedByName: true } field => field.Type,
                IPropertySymbol { IsStatic: true, GetMethod: not null } property => property.Type,
                IMethodSymbol method when Matches(method, true) => method.ReturnType,
                _ => null
            };
            if (SymbolEqualityComparer.Default.Equals(source, type) ||
                SymbolEqualityComparer.Default.Equals(source, UnderlyingType(type)))
                return $"@{name}" + (member is IMethodSymbol ? "()" : "");
        }
        return null;
    }

    private static string? DefaultConstant(Compilation compilation, ITypeSymbol type, TypedConstant value)
    {
        if (value.Kind == TypedConstantKind.Error) return null;
        if (value.IsNull)
            return type.IsReferenceType || !SymbolEqualityComparer.Default.Equals(UnderlyingType(type), type) ? "null" : null;
        if (value.Kind == TypedConstantKind.Array || value.Type is null ||
            compilation.ClassifyConversion(value.Type, type) is not { IsImplicit: true, IsUserDefined: false })
            return null;
        if (value.Value is ITypeSymbol namedType) return $"typeof({TypeName(namedType)})";
        // Preserve the original boxed type (including small integers, floats and enum constants)
        // before applying the property's implicit conversion. WPF checks the boxed default at registration.
        var literal = value.Value switch
        {
            double d when double.IsNaN(d) => "double.NaN",
            double d when double.IsInfinity(d) => d < 0 ? "double.NegativeInfinity" : "double.PositiveInfinity",
            float f when float.IsNaN(f) => "float.NaN",
            float f when float.IsInfinity(f) => f < 0 ? "float.NegativeInfinity" : "float.PositiveInfinity",
            _ => SymbolDisplay.FormatPrimitive(value.Value!, quoteStrings: true, useHexadecimalNumbers: false)
        };
        return $"({TypeName(type)})({TypeName(value.Type)})({literal})";
    }
}
