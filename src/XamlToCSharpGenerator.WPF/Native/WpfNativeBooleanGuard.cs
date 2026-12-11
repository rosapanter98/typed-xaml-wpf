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
        if (!WpfCompiledBinding.TryParsePath(path, out var names) || names.Length != 1 ||
            TypeMemberFinder.FindProperty(model, names[0]) is not { Type.SpecialType: SpecialType.System_Boolean } property ||
            !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false))
            return false;

        // The behavior observes the condition even on a TwoWay or OneTime page.
        compiledMarkup = "{" + markup.Name + " " + path + ", Mode=OneWay}";
        return true;
    }
}
