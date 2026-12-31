using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using MarkupBinding = TypedXaml.Wpf.Core.Native.WpfNativeBindingEmitter.MarkupBinding;

namespace TypedXaml.Wpf.Core.Native;

// The watch driver compiles the same evaluator methods in a separate, watched C#
// document. Only the body can change. WPF keeps the converter and all its inputs.
internal static class HotReloadExpressionEmitter
{
    internal static bool IsEnabled(CSharpParseOptions? options) =>
        options?.PreprocessorSymbolNames.Contains("TYPED_XAML_EXPRESSION_HOT_RELOAD") == true &&
        options.PreprocessorSymbolNames.Contains("DEBUG");

    internal static string Lift(XamlDocumentModel document, List<XAttribute> targets,
        ImmutableArray<MarkupBinding>.Builder bindings, ImmutableArray<ResolvedPropertyAssignment> assignments,
        bool check)
    {
        var methods = new StringBuilder();
        var contract = new StringBuilder();
        var parser = new MarkupExpressionParser();
        for (var index = 0; index < bindings.Count; index++)
        {
            var target = targets[index];
            // Report the compiler's actual decision. The CLI must never infer
            // eligibility from a second parser, or print the expression body.
            void Report(string decision)
            {
                if (!check) return;
                var path = new string(document.TargetPath.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? '_' : c).ToArray());
                contract.Append("// Typed XAML watch: ").Append(path).Append('(')
                    .Append(assignments[index].Line.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(assignments[index].Column.ToString(CultureInfo.InvariantCulture)).Append("): ")
                    .AppendLine(decision);
            }

            if (!target.Value.TrimStart().StartsWith("{=", StringComparison.Ordinal))
            {
                if (!parser.TryParseMarkupExtension(target.Value, out var markup) ||
                    !markup.Name.EndsWith(":Expression", StringComparison.Ordinal)) continue;
                if (markup.Arguments.Length != 1)
                {
                    Report("Rebuild required. Expression options cannot be reloaded.");
                    continue;
                }
            }
            if (target.Name != "Text" || target.Parent is not { } owner ||
                owner.Name != XName.Get("TextBlock", WpfXmlNamespaces.Presentation))
            {
                Report("Rebuild required. Only TextBlock.Text supports expression reload.");
                continue;
            }
            if (owner.Ancestors().Any(a => a.Name.LocalName is "DataTemplate" or "ControlTemplate" or
                    "HierarchicalDataTemplate" or "ItemsPanelTemplate" or "ResourceDictionary" or "Style"))
            {
                Report("Rebuild required. Templates, resources and styles cannot be reloaded.");
                continue;
            }

            var binding = bindings[index];
            var lifted = false;
            for (var i = 0; i < binding.Statements.Length; i++)
            {
                var statement = binding.Statements[i];
                if (!statement.StartsWith("__wxsgBinding.Converter = ", StringComparison.Ordinal) ||
                    !TryLift(statement, index, methods, contract, out var rewritten))
                    continue;

                bindings[index] = binding with
                {
                    Statements = binding.Statements.SetItem(i, rewritten)
                        .Add("#if TYPED_XAML_EXTERNAL_EXPRESSIONS")
                        .Add("__wxsgBinding.Bindings.Add(global::TypedXaml.Wpf.HotReload.ExpressionRefresh.Observe());")
                        .Add("#endif")
                };
                lifted = true;
                break;
            }
            Report(lifted ? "Eligible. Keep the same binding inputs in the same order."
                : "Rebuild required. Use a single-line, one-way expression with direct model properties, literals and arithmetic.");
        }

        if (methods.Length == 0) return contract.ToString();
        var ns = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        var output = new StringBuilder().AppendLine().Append(contract)
            .AppendLine("#if !TYPED_XAML_EXTERNAL_EXPRESSIONS");
        if (ns.Length != 0) output.Append("namespace ").Append(ns).AppendLine(" {");
        output.Append("partial class ").Append(CodeGenUtilities.EscapeIdentifier(document.ClassName)).AppendLine(" {")
            .Append(methods).AppendLine("}");
        if (ns.Length != 0) output.AppendLine("}");
        return output.AppendLine("#endif").ToString();
    }

    private static bool TryLift(string statement, int index, StringBuilder methods,
        StringBuilder contract, out string rewritten)
    {
        rewritten = statement;
        var syntax = SyntaxFactory.ParseStatement(statement);
        // Retain the original type guard, missing-source handling, #line mapping
        // and conversion. The extracted expression reads only a typed model.
        if (syntax.ContainsDiagnostics ||
            syntax is not ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax
                { Right: ObjectCreationExpressionSyntax { ArgumentList: { Arguments.Count: > 0 } arguments } } } ||
            arguments.Arguments[0].Expression is not SimpleLambdaExpressionSyntax { Body: BlockSyntax body } ||
            body.Statements.Count != 2 || body.Statements[0] is not IfStatementSyntax guard ||
            guard.Condition.DescendantNodesAndSelf().OfType<DeclarationPatternSyntax>().FirstOrDefault() is not
                { Designation: SingleVariableDesignationSyntax { Identifier.ValueText: "__context" } } model ||
            body.Statements[1] is not ReturnStatementSyntax { Expression: CastExpressionSyntax
                { Type: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.ObjectKeyword }, Expression: var value } } ||
            !Supported(value))
            return false;

        var name = "__TypedXamlEvaluate_" + index.ToString(CultureInfo.InvariantCulture);
        var signature = "private static object " + name + "(" + model.Type + " __context)";
        var reads = value.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().ToArray();
        if (reads.Length == 0 || value.ContainsDirectives || value.ToString().IndexOfAny(new[] { '\r', '\n' }) >= 0)
            return false;

        // The driver compares every generated byte outside the method block,
        // including these ordered reads. A different path must never accidentally
        // reuse an old set of observers, even if it has the same CLR type.
        contract.Append("// Typed XAML expression: ").Append(signature);
        foreach (var read in reads)
            contract.Append(' ').Append(read.Name.Identifier.Text);
        contract.AppendLine();
        methods.Append(signature).Append(" => (object)").Append(value.WithoutTrivia()).AppendLine(";");
        rewritten = syntax.ReplaceNode(value, SyntaxFactory.ParseExpression(name + "(__context)").WithTriviaFrom(value)).ToFullString();
        return true;
    }

    private static bool IsLiteral(SyntaxToken token) =>
        token.Kind() is SyntaxKind.NumericLiteralToken or SyntaxKind.StringLiteralToken;

    private static bool Supported(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax grouped => Supported(grouped.Expression),
        LiteralExpressionSyntax literal => IsLiteral(literal.Token),
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "__context" },
            Name: IdentifierNameSyntax } => true,
        BinaryExpressionSyntax binary when binary.Kind() is SyntaxKind.AddExpression or SyntaxKind.SubtractExpression
            or SyntaxKind.MultiplyExpression or SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression
            => Supported(binary.Left) && Supported(binary.Right),
        _ => false
    };
}
