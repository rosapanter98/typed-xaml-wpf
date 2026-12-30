using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TypedXaml.Wpf.Core.Binding;

// Direct expressions have already been limited to individual __context properties.
// Keep a single Boolean for simple decisions. Nested decisions record the arms
// actually reached in C# evaluation order, without re-evaluating any predicate.
internal sealed record WpfDirectExpressionBranches(
    string? Predicate, ImmutableArray<string> TrueOnly, ImmutableArray<string> FalseOnly)
{
    private Dictionary<string, ulong>? Routes { get; init; }
    private Dictionary<ulong, ulong>? Ancestors { get; init; }
    internal bool Nested => Routes is not null;
    internal bool HasRoutes => Nested || !TrueOnly.IsEmpty || !FalseOnly.IsEmpty;
    internal ulong Mask(string name) => Routes is not null && Routes.TryGetValue(name, out var mask) ? mask : 0;

    // A computed property may rely on a second observed property for refresh.
    // Each path that reads the first must also reach an arm that reads the second.
    internal bool CouldMiss(string target, string sibling)
    {
        if (!Nested)
            return (TrueOnly.Contains(sibling, StringComparer.OrdinalIgnoreCase) && !TrueOnly.Contains(target, StringComparer.OrdinalIgnoreCase)) ||
                (FalseOnly.Contains(sibling, StringComparer.OrdinalIgnoreCase) && !FalseOnly.Contains(target, StringComparer.OrdinalIgnoreCase));
        var wake = Mask(sibling);
        if (wake == 0) return false;
        var reads = Mask(target);
        return reads == 0 || Ancestors!.Any(arm => (arm.Key & reads) != 0 && (arm.Value & wake) == 0);
    }

    // Use one bit per conditional arm, including the RHS of a short-circuit
    // operator. The enclosing arm is included in the proof even when several
    // sibling expressions make independent decisions in that arm.
    internal static WpfDirectExpressionBranches? ExtractNested(ExpressionSyntax original, SemanticModel model,
        ref ExpressionSyntax rewritten, bool profile)
    {
        while (original is ParenthesizedExpressionSyntax p) original = p.Expression;
        var decisions = original.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Where(IsDecision).ToArray();
        if (decisions.Length == 0 || decisions.Length == 1 && decisions[0] == original) return null;
        // The fast path has bounded state. Leave overloaded short-circuit
        // operators and pattern variables under the original C# flow analysis.
        if (decisions.Length > 64 || original.DescendantNodesAndSelf().Any(n => n is VariableDesignationSyntax))
            return null;
        foreach (var decision in decisions)
        {
            if (model.GetTypeInfo(Test(decision)).Type?.SpecialType != SpecialType.System_Boolean ||
                decision is BinaryExpressionSyntax && model.GetOperation(decision) is not
                    IBinaryOperation { OperatorMethod: null, Type.SpecialType: SpecialType.System_Boolean }) return null;
        }
        var nodes = rewritten.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Where(IsDecision).ToArray();
        if (!decisions.Select(n => n.Kind()).SequenceEqual(nodes.Select(n => n.Kind()))) return null;
        var arms = new Dictionary<SyntaxNode, ulong>();
        var ancestors = new Dictionary<ulong, ulong>();
        var tests = new Dictionary<ExpressionSyntax, (ulong True, ulong False)>();
        foreach (var node in nodes)
        {
            var parent = ContainingArm(node);
            if (node is ConditionalExpressionSyntax c)
            {
                if (arms.Count > 62) return null;
                tests.Add(c.Condition, (Add(c.WhenTrue, parent), Add(c.WhenFalse, parent)));
            }
            else if (node is BinaryExpressionSyntax b)
            {
                if (arms.Count == 64) return null;
                var rhs = Add(b.Right, parent);
                tests.Add(b.Left, b.IsKind(SyntaxKind.LogicalAndExpression) ? (rhs, 0UL) : (0UL, rhs));
            }
        }
        var routes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in rewritten.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>())
        {
            if (member.Expression is not IdentifierNameSyntax { Identifier.ValueText: "__context" }) continue;
            var name = member.Name.Identifier.ValueText;
            var arm = ContainingArm(member);
            routes[name] = !routes.TryGetValue(name, out var prior) ? arm :
                prior == 0 || arm == 0 ? 0 : prior | arm;
        }
        if (routes.Values.All(mask => mask == 0)) return null;
        // In A && B && C, reaching C proves that B was observed as well,
        // even though the left-associative syntax makes them siblings.
        foreach (var test in tests)
        {
            AddPrerequisites(test.Key, test.Value.True, SyntaxKind.LogicalAndExpression);
            AddPrerequisites(test.Key, test.Value.False, SyntaxKind.LogicalOrExpression);
        }
        rewritten = rewritten.ReplaceNodes(tests.Keys, (before, after) =>
        {
            var mask = tests[before];
            return SyntaxFactory.InvocationExpression(SyntaxFactory.IdentifierName("__txVisit"),
                SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(new[]
                {
                    SyntaxFactory.Argument(SyntaxFactory.ParenthesizedExpression(after.WithoutTrivia())),
                    SyntaxFactory.Argument(SyntaxFactory.IdentifierName("__txRoutes")).WithRefKindKeyword(
                        SyntaxFactory.Token(SyntaxKind.RefKeyword).WithTrailingTrivia(SyntaxFactory.Space)),
                    Bit(mask.True), Bit(mask.False)
                }))).WithTriviaFrom(before);
        });
        string? predicate = null;
        if (profile && IsDecision(original))
        {
            var outer = rewritten;
            while (outer is ParenthesizedExpressionSyntax group) outer = group.Expression;
            var test = Test(outer);
            predicate = test.ToString();
            rewritten = outer.ReplaceNode(test, SyntaxFactory.IdentifierName("__txActive").WithTriviaFrom(test));
        }
        return new(predicate, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty) { Routes = routes, Ancestors = ancestors };

        static bool IsDecision(ExpressionSyntax node) => node is ConditionalExpressionSyntax ||
            node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression);
        static ExpressionSyntax Test(ExpressionSyntax node) => node is ConditionalExpressionSyntax c
            ? c.Condition : ((BinaryExpressionSyntax)node).Left;
        static ArgumentSyntax Bit(ulong bit) => SyntaxFactory.Argument(
            SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(bit)));
        ulong Add(SyntaxNode node, ulong parent)
        {
            var bit = 1UL << arms.Count;
            arms.Add(node, bit);
            ancestors.Add(bit, parent == 0 ? bit : bit | ancestors[parent]);
            return bit;
        }
        ulong ContainingArm(SyntaxNode node)
        {
            foreach (var ancestor in node.AncestorsAndSelf())
                if (arms.TryGetValue(ancestor, out var bit)) return bit;
            return 0;
        }
        void AddPrerequisites(ExpressionSyntax condition, ulong arm, SyntaxKind required)
        {
            if (arm == 0) return;
            var prior = Required(condition);
            if (prior == 0) return;
            foreach (var bit in arms.Values)
                if ((ancestors[bit] & arm) != 0) ancestors[bit] |= prior;

            ulong Required(ExpressionSyntax expression)
            {
                while (expression is ParenthesizedExpressionSyntax group) expression = group.Expression;
                return expression is BinaryExpressionSyntax b && b.IsKind(required)
                    ? arms[b.Right] | Required(b.Left) | Required(b.Right) : 0;
            }
        }
    }

    internal static WpfDirectExpressionBranches? Extract(ExpressionSyntax original, SemanticModel model,
        ref ExpressionSyntax rewritten, bool profile = false)
    {
        while (original is ParenthesizedExpressionSyntax p) original = p.Expression;
        ExpressionSyntax condition;
        ExpressionSyntax? whenTrue, whenFalse;
        switch (original)
        {
            case ConditionalExpressionSyntax choice:
                condition = choice.Condition;
                whenTrue = choice.WhenTrue;
                whenFalse = choice.WhenFalse;
                break;
            case BinaryExpressionSyntax binary when
                (binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression)) &&
                model.GetOperation(binary) is IBinaryOperation { OperatorMethod: null, Type.SpecialType: SpecialType.System_Boolean }:
                condition = binary.Left;
                whenTrue = binary.IsKind(SyntaxKind.LogicalAndExpression) ? binary.Right : null;
                whenFalse = whenTrue is null ? binary.Right : null;
                break;
            default:
                return null;
        }
        if (model.GetTypeInfo(condition).Type?.SpecialType != SpecialType.System_Boolean) return null;

        // The dispatcher matches names without regard to case. A name in the
        // predicate or in both arms must never be filtered out of that route.
        var trueOnly = Reads(whenTrue);
        var falseOnly = Reads(whenFalse);
        var shared = Reads(condition);
        shared.UnionWith(trueOnly.Intersect(falseOnly, StringComparer.OrdinalIgnoreCase));
        trueOnly.ExceptWith(shared);
        falseOnly.ExceptWith(shared);
        if (!profile && trueOnly.Count + falseOnly.Count == 0) return null;

        // Preserve interpolated-string lowering on both the condition and arms.
        // The emitter evaluates the condition once, then uses the same value
        // for the actual expression and for the next notification decision.
        var expression = rewritten;
        while (expression is ParenthesizedExpressionSyntax p) expression = p.Expression;
        if (expression.Kind() != original.Kind()) return null;
        var predicate = expression is ConditionalExpressionSyntax c ? c.Condition : ((BinaryExpressionSyntax)expression).Left;
        rewritten = expression.ReplaceNode(predicate, SyntaxFactory.IdentifierName("__txActive").WithTriviaFrom(predicate));
        return new(predicate.ToString(), trueOnly.ToImmutableArray(), falseOnly.ToImmutableArray());

        static HashSet<string> Reads(ExpressionSyntax? arm)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (arm is null) return names;
            foreach (var node in arm.DescendantNodesAndSelf())
                if (node is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "__context" } } member)
                    names.Add(member.Name.Identifier.ValueText);
            return names;
        }
    }
}
