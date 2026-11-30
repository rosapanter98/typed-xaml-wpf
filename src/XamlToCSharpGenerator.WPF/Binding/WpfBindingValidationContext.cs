using System.Linq;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Validates generated binding code in the same lexical owner that will contain its factories.</summary>
internal static class WpfBindingValidationContext
{
    internal sealed record Snapshot(Compilation Compilation, SyntaxTree Tree, SemanticModel Model,
        ImmutableArray<Diagnostic> Diagnostics);

    internal static Snapshot GetSnapshot(BindingContext context, string methodName, string parameters,
        string expression, string returnType = "object")
    {
        if (context.ValidationSession is { } session)
            return session.GetSnapshot(context, methodName, parameters, expression, returnType);
        var tree = Create(context, methodName, parameters, expression, returnType);
        var compilation = context.Compilation.AddSyntaxTrees(tree);
        var model = compilation.GetSemanticModel(tree);
        return new Snapshot(compilation, tree, model, model.GetDiagnostics());
    }

    internal static SyntaxTree Create(BindingContext context, string methodName, string parameters, string expression, string returnType = "object")
    {
        var ns = context.Document.ClassNamespace;
        var declaration = "partial class " + CodeGenUtilities.EscapeIdentifier(context.NativeTemplateFactoryOwner ?? context.Document.ClassName) +
            " { private static " + returnType + " " + methodName + "(" + parameters + ") => " + expression + "; }";
        if (!string.IsNullOrEmpty(ns))
            declaration = "namespace " + string.Join(".", ns.Split('.').Select(CodeGenUtilities.EscapeIdentifier)) +
                " { " + declaration + " }";
        return CSharpSyntaxTree.ParseText("#nullable disable warnings\n" + declaration,
            context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions);
    }
}
