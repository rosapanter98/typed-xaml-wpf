using System.Collections.Generic;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfCompiledIndexer
{
    internal static bool TryParse(string path, bool startsWithIndexer, out string? access)
    {
        access = null;
        var expression = SyntaxFactory.ParseExpression(startsWithIndexer ? "source" + path : "source." + path);
        if (expression.ContainsDiagnostics) return false;

        // Rebuild the input from allowed syntax only. XAML never contributes executable C#.
        var parts = new Stack<string>();
        while (true)
        {
            switch (expression)
            {
                case MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } member
                    when member.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                    parts.Push(".@" + name.Identifier.ValueText);
                    expression = member.Expression;
                    continue;
                case ElementAccessExpressionSyntax element when TryGetArgument(element, out var argument, out _):
                    parts.Push("[" + argument + "]");
                    expression = element.Expression;
                    continue;
                case IdentifierNameSyntax root when root.Identifier.ValueText == "source":
                    access = "source" + string.Concat(parts);
                    return true;
                default:
                    return false;
            }
        }
    }

    internal static bool TryResolve(ElementAccessExpressionSyntax element, SemanticModel model, ITypeSymbol receiver,
        out IPropertySymbol? property, out ITypeSymbol? valueType, out string? argument)
    {
        property = null;
        valueType = null;
        if (!TryGetArgument(element, out argument, out var keyType)) return false;
        if (receiver is IArrayTypeSymbol { IsSZArray: true } array && keyType == SpecialType.System_Int32)
        {
            valueType = array.ElementType;
            return true;
        }
        if (receiver is not INamedTypeSymbol { TypeKind: TypeKind.Class } ||
            model.GetSymbolInfo(element).Symbol is not IPropertySymbol { IsIndexer: true } indexer ||
            indexer.GetMethod?.DeclaredAccessibility != Accessibility.Public || indexer.ReturnsByRef || indexer.ReturnsByRefReadonly ||
            indexer.Parameters.Length != 1 || indexer.Parameters[0].Type.SpecialType != keyType ||
            indexer.Type.IsRefLikeType || indexer.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return false;

        property = indexer;
        valueType = indexer.Type;
        return true;
    }

    private static bool TryGetArgument(ElementAccessExpressionSyntax element, out string? argument, out SpecialType keyType)
    {
        argument = null;
        keyType = SpecialType.None;
        var arguments = element.ArgumentList.Arguments;
        if (arguments.Count != 1 || arguments[0] is not { NameColon: null, RefKindKeyword.RawKind: 0, Expression: LiteralExpressionSyntax literal })
            return false;
        if (literal.IsKind(SyntaxKind.NumericLiteralExpression) && literal.Token.Value is int number && number >= 0)
        {
            keyType = SpecialType.System_Int32;
            argument = number.ToString(CultureInfo.InvariantCulture);
        }
        else if (literal.Token.IsKind(SyntaxKind.StringLiteralToken) && literal.Token.Value is string text)
        {
            keyType = SpecialType.System_String;
            argument = SymbolDisplay.FormatLiteral(text, quote: true);
        }
        return argument is not null;
    }
}
