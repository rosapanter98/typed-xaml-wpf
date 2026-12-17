using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeBooleanGuard
{
    private static readonly MarkupExpressionParser Parser = new();

    internal static bool TryRead(string value, BindingContext scope, out string compiledMarkup) =>
        TryRead(value, scope, out compiledMarkup, out _);

    internal static bool TryRead(string value, BindingContext scope, out string compiledMarkup, out IPropertySymbol? property)
    {
        property = null;
        compiledMarkup = string.Empty;
        if (scope.DataType is not { } model || !scope.CompiledBindingsAllowed ||
            !WpfCompiledBinding.IsReadSource(model, requiresNotifications: true, explicitSource: false) ||
            !WpfCompiledBinding.IsDirectMarker(value, scope) ||
            !Parser.TryParseMarkupExtension(value, out var markup) || markup.Arguments.Length != 1 ||
            markup.Arguments[0] is { IsNamed: true, Name: not "Path" })
            return false;

        var argument = markup.Arguments[0];
        var path = XamlQuotedValueSemantics.TrimAndUnquote(argument.RawValue ?? argument.Value).Trim();
        property = ResolveBooleanPath(path, scope, model);
        if (property is null) return false;

        // The behavior observes the condition even on a TwoWay or OneTime page.
        compiledMarkup = "{" + markup.Name + " " + path + ", Mode=OneWay}";
        return true;
    }

    internal static bool IsBooleanPath(string path, BindingContext scope, INamedTypeSymbol model) =>
        ResolveBooleanPath(path, scope, model) is not null;

    private static IPropertySymbol? ResolveBooleanPath(string path, BindingContext scope, INamedTypeSymbol model)
    {
        IPropertySymbol? Supported(string name) =>
            TypeMemberFinder.FindProperty(model, name) is { Type.SpecialType: SpecialType.System_Boolean } property &&
            WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) ? property : null;

        if (scope.NativePathQuery is { ProbeMember: { } marker, Members: { } members } query && marker == path)
        {
            foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model))
            foreach (var candidate in type.GetMembers())
                if (candidate is IPropertySymbol && candidate.Name.StartsWith(query.Prefix, System.StringComparison.OrdinalIgnoreCase) &&
                    Supported(candidate.Name) is not null)
                    members.Add(candidate.Name);
            return null;
        }
        return WpfCompiledBinding.TryParsePath(path, out var names) && names.Length == 1 ? Supported(names[0]) : null;
    }
}
