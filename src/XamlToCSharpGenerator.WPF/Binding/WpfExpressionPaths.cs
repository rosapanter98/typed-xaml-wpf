using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Compile-time resolved observation paths. Evaluation retains the original C# tree.</summary>
internal static class WpfExpressionPaths
{
    internal sealed record ObservedPath(string Root, List<IPropertySymbol> Properties);

    // Called before rewriting: these forms read state that cannot be collected
    // as a property chain. In particular, pattern labels are not model operands.
    internal static string? GetUnsupportedRead(SyntaxNode node) => node switch
    {
        ElementAccessExpressionSyntax or ElementBindingExpressionSyntax =>
            "Indexing is not supported in reactive expressions; expose an observable property or use native Binding.",
        ListPatternSyntax =>
            "List patterns are not supported in reactive expressions because they read collection contents.",
        RecursivePatternSyntax pattern when pattern.PositionalPatternClause is not null ||
            pattern.PropertyPatternClause?.Subpatterns.Count > 0 =>
            "Property and positional patterns are not supported in reactive expressions; use explicit property paths.",
        DeclarationPatternSyntax { Designation: not DiscardDesignationSyntax } or
            VarPatternSyntax { Designation: not DiscardDesignationSyntax } or
            RecursivePatternSyntax { Designation: not null and not DiscardDesignationSyntax } =>
            "Pattern variables are not supported in reactive expressions; use an explicit property path or null coalescing.",
        _ => null
    };

    public static bool TryCollect(ExpressionSyntax expression, SemanticModel model,
        out List<ObservedPath> paths, out string? error)
    {
        // Relative member bindings inside ?. cannot be passed as standalone
        // helper arguments. Keep this uncommon form explicit until it has its
        // own receiver-preserving lowering; ordinary ?. and guarded Value work.
        if (expression.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(node =>
            IsRelative(node.Expression) && model.GetSymbolInfo(node).Symbol is IPropertySymbol property &&
            property.Name == "Value" && property.ContainingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
        {
            paths = new List<ObservedPath>();
            error = "Nullable.Value inside conditional access is not supported; use a null-safe property chain with ?. instead.";
            return false;
        }
        var collected = new List<ObservedPath>();
        string? failure = null;
        Walk(expression);
        paths = collected;
        error = failure;
        return failure is null;

        void Walk(SyntaxNode node)
        {
            if (node is ExpressionSyntax candidate && TryPath(candidate, null, out var path, out var root) && path.Count != 0)
            {
                if (!collected.Any(existing => existing.Root == root && existing.Properties.SequenceEqual(path, SymbolEqualityComparer.Default)))
                    collected.Add(new ObservedPath(root, path));
                return;
            }
            // Predefined value leaves are evaluated, never observed as model paths.
            if (node is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax)
            {
                var symbol = model.GetSymbolInfo(node).Symbol;
                if (symbol is IFieldSymbol { IsConst: true, ContainingType.TypeKind: TypeKind.Enum } ||
                    WpfExpressionFontValues.IsValue(symbol, model.Compilation)) return;
                failure ??= "Only public readable instance-property chains rooted in x:DataType and predefined WPF font values are supported.";
                return;
            }
            foreach (var child in node.ChildNodes()) Walk(child);
        }

        bool TryPath(ExpressionSyntax node, ObservedPath? prefix, out List<IPropertySymbol> path, out string root)
        {
            path = new List<IPropertySymbol>();
            root = prefix?.Root ?? string.Empty;
            if (node is ParenthesizedExpressionSyntax parentheses) return TryPath(parentheses.Expression, prefix, out path, out root);
            if (node is IdentifierNameSyntax identifier && identifier.Identifier.ValueText is "__context" or "__element")
            { root = identifier.Identifier.ValueText; return true; }
            if (node is ConditionalAccessExpressionSyntax conditional)
                return TryPath(conditional.Expression, prefix, out var receiver, out var receiverRoot) &&
                    TryPath(conditional.WhenNotNull, new ObservedPath(receiverRoot, receiver), out path, out root);
            if (node is MemberAccessExpressionSyntax member)
            {
                if (!TryPath(member.Expression, prefix, out path, out root)) return false;
            }
            else if (node is MemberBindingExpressionSyntax && prefix is not null) path.AddRange(prefix.Properties);
            else return false;
            if (model.GetSymbolInfo(node).Symbol is not IPropertySymbol property || property.IsStatic || property.IsIndexer ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public || property.Type.IsRefLikeType ||
                property.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer) return false;
            // Nullable values box as their underlying value. Observe the nullable receiver;
            // keep Value/HasValue in the C# evaluation, never in the native path.
            if (property.ContainingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                (property.Name == "Value" || property.Name == "HasValue")) return true;
            path.Add(property);
            return true;
        }
    }

    private static bool IsRelative(ExpressionSyntax expression)
        => expression switch
        {
            MemberBindingExpressionSyntax => true,
            MemberAccessExpressionSyntax member => IsRelative(member.Expression),
            ConditionalAccessExpressionSyntax conditional => IsRelative(conditional.Expression),
            ParenthesizedExpressionSyntax parentheses => IsRelative(parentheses.Expression),
            _ => false
        };

    public static ExpressionSyntax RewriteNullableReads(ExpressionSyntax expression, SemanticModel model)
        => expression.ReplaceNodes(expression.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
            .Where(node => model.GetSymbolInfo(node).Symbol is IPropertySymbol property && property.Name == "Value" &&
                property.ContainingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T),
            (_, rewritten) => SyntaxFactory.ParseExpression("__WXSG_RequireValue(" + rewritten.Expression + ")").WithTriviaFrom(rewritten));

    private static bool IsDependencyObject(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == "System.Windows.DependencyObject") return true;
        return false;
    }

    public static string EmitBinding(ObservedPath observed, string? elementName)
    {
        var path = observed.Properties;
        var format = string.Join(".", path.Select((_, index) => "(" + index + ")"));
        var parameters = path.Select(property =>
        {
            var dependencyProperty = property.ContainingType.GetMembers(property.Name + "Property").OfType<IFieldSymbol>()
                .FirstOrDefault(field => field.IsStatic && field.DeclaredAccessibility == Accessibility.Public &&
                    field.Type.ToDisplayString() == "System.Windows.DependencyProperty");
            if (dependencyProperty is not null && IsDependencyObject(property.ContainingType))
                return dependencyProperty.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".@" + dependencyProperty.Name;
            var owner = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var value = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var changed = TypeMemberFinder.FindEvent(property.ContainingType, property.Name + "Changed");
            var events = changed is { IsStatic: false, DeclaredAccessibility: Accessibility.Public } &&
                changed.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() == "System.EventHandler" &&
                changed.AddMethod?.DeclaredAccessibility == Accessibility.Public && changed.RemoveMethod?.DeclaredAccessibility == Accessibility.Public
                ? ", (__source, __handler) => __source.@" + changed.Name + " += __handler, " +
                    "(__source, __handler) => __source.@" + changed.Name + " -= __handler" : "";
            return "new __WXSG_ObservedProperty<" + owner + ", " + value + ">(" +
                CodeGenUtilities.EscapeStringLiteral(property.Name) + ", __source => __source.@" + property.Name + events + ")";
        });
        return "new global::System.Windows.Data.Binding { " +
            (observed.Root == "__element" ? "ElementName = " + CodeGenUtilities.EscapeStringLiteral(elementName!) + ", " : "") +
            "Path = new global::System.Windows.PropertyPath(" +
            CodeGenUtilities.EscapeStringLiteral(format) + ", " + string.Join(", ", parameters) + ") }";
    }
}
