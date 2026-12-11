using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfBindBack
{
    internal static bool TryEmit(string readCode, string writeName, INamedTypeSymbol model, ITypeSymbol targetType,
        BindingContext context, WpfAuthoredLocation location, out string accessor, out string? error)
    {
        accessor = string.Empty;
        var parseOptions = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        if (SyntaxFactory.ParseExpression(readCode, options: parseOptions) is not InvocationExpressionSyntax
            { Expression: IdentifierNameSyntax read, ContainsDiagnostics: false } invocation ||
            invocation.ArgumentList.Arguments.Count != 1 ||
            invocation.ArgumentList.Arguments[0] is not
                { NameColon: null, RefKindKeyword.RawKind: 0, Expression: IdentifierNameSyntax source })
        {
            error = "BindBack requires a forward call with one source property, such as Format(Distance).";
            return false;
        }

        if (SyntaxFactory.ParseExpression(writeName, options: parseOptions) is not IdentifierNameSyntax
            { ContainsDiagnostics: false } write)
        {
            error = "BindBack requires a reverse method name, such as BindBack=Parse.";
            return false;
        }

        var property = TypeMemberFinder.FindProperty(model, source.Identifier.ValueText);
        if (property is null || !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false))
        {
            error = "BindBack cannot read source property '" + source.Identifier.ValueText + "' on '" + model.ToDisplayString() + "'.";
            return false;
        }

        var sourceName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var targetName = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var propertyAccess = "__source.@" + property.Name;
        var readCall = Invoke(read, propertyAccess);
        var forward = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateBindBackRead",
            sourceName + " __source", readCall, targetName);
        if (!TryGetMethod(forward, "BindBack forward call", out _, out error))
            return false;

        var writeCall = Invoke(write, "__value");
        var writeParameters = sourceName + " __source, " + targetName + " __value";
        var backward = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateBindBackWrite",
            writeParameters, writeCall, returnType: "void");
        if (!TryGetMethod(backward, "BindBack reverse call", out var reverse, out error))
            return false;

        if (!reverse.ReturnsVoid)
        {
            if (property.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
            {
                error = "A BindBack method that returns a value requires a public, non-init setter on '" + property.Name + "'.";
                return false;
            }
            writeCall = propertyAccess + " = " + writeCall;
            var assignment = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateBindBackAssignment",
                writeParameters, writeCall, returnType: "void");
            if (assignment.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } invalid)
            {
                error = "BindBack reverse result must be assignable to '" + property.Name + "': " + invalid.GetMessage();
                return false;
            }
        }

        accessor = PropertyDescriptorEmitter.EmitAccessor(model, targetType, CodeGenUtilities.EscapeStringLiteral(property.Name),
            "__source => " + readCall, writeCall, location, shared: context.SharedDescriptors);
        return true;
    }

    private static string Invoke(IdentifierNameSyntax method, string argument) =>
        "__source." + method.Identifier.Text + "(" + argument + ")";

    private static bool TryGetMethod(WpfBindingValidationContext.Snapshot validation, string label,
        out IMethodSymbol method, out string? error)
    {
        method = null!;
        if (validation.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } diagnostic)
        {
            error = label + ": " + diagnostic.GetMessage();
            return false;
        }

        var call = validation.Tree.GetRoot().DescendantNodes().OfType<ArrowExpressionClauseSyntax>().Single().Expression;
        if (validation.Model.GetSymbolInfo(call).Symbol is not IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary } resolved)
        {
            error = label + " requires an instance method.";
            return false;
        }

        method = resolved;
        error = null;
        return true;
    }
}
