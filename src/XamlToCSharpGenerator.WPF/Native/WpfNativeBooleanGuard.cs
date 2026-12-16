using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeBooleanGuard
{
    private static readonly MarkupExpressionParser Parser = new();

    internal static bool TryRead(string value, BindingContext scope, out string compiledMarkup)
    {
        compiledMarkup = string.Empty;
        if (scope.DataType is not { } model || !scope.CompiledBindingsAllowed ||
            !WpfCompiledBinding.IsReadSource(model, requiresNotifications: true, explicitSource: false) ||
            !WpfCompiledBinding.IsDirectMarker(value, scope) ||
            !Parser.TryParseMarkupExtension(value, out var markup) || markup.Arguments.Length != 1 ||
            markup.Arguments[0] is { IsNamed: true, Name: not "Path" })
            return false;

        var argument = markup.Arguments[0];
        var path = XamlQuotedValueSemantics.TrimAndUnquote(argument.RawValue ?? argument.Value).Trim();
        if (!IsBooleanPath(path, scope, model)) return false;

        // The behavior observes the condition even on a TwoWay or OneTime page.
        compiledMarkup = "{" + markup.Name + " " + path + ", Mode=OneWay}";
        return true;
    }

    internal static bool IsBooleanPath(string path, BindingContext scope, INamedTypeSymbol model)
    {
        bool Supported(string name) =>
            TypeMemberFinder.FindProperty(model, name) is { Type.SpecialType: SpecialType.System_Boolean } property &&
            WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false);

        if (scope.NativePathQuery is { ProbeMember: { } marker, Members: { } members } query && marker == path)
        {
            foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model))
            foreach (var candidate in type.GetMembers())
                if (candidate is IPropertySymbol && candidate.Name.StartsWith(query.Prefix, System.StringComparison.OrdinalIgnoreCase) &&
                    Supported(candidate.Name))
                    members.Add(candidate.Name);
            return false;
        }
        return WpfCompiledBinding.TryParsePath(path, out var names) && names.Length == 1 && Supported(names[0]);
    }
}
