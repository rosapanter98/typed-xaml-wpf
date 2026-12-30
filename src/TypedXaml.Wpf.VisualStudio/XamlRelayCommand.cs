using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.VisualStudio;

// Resolve the delegates actually wired by the Toolkit. Stripping "Command" or
// appending "Async" can lead to an unrelated overload or another partial class.
internal static class XamlRelayCommand
{
    internal static (IMethodSymbol Execute, ISymbol? Guard)? Resolve(IPropertySymbol property,
        Project project, Compilation compilation, CancellationToken token)
    {
        if (!property.Name.EndsWith("Command", System.StringComparison.Ordinal) ||
            property.DeclaringSyntaxReferences.Length != 1 ||
            !property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is
                    "CommunityToolkit.Mvvm.SourceGenerators.RelayCommandGenerator")) return null;
        // A model can be in a loaded project reference. Only use the exact
        // compilation that owns this symbol, never a name or file-path match.
        if (!SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly))
        {
            if (compilation.References.OfType<CompilationReference>().FirstOrDefault(r =>
                SymbolEqualityComparer.Default.Equals(r.Compilation.Assembly, property.ContainingAssembly)) is not { } reference)
                return null;
            compilation = reference.Compilation;
        }
        if (compilation.GetTypeByMetadataName("CommunityToolkit.Mvvm.Input.RelayCommandAttribute") is not
                { ContainingAssembly.Name: "CommunityToolkit.Mvvm" } attribute ||
            property.DeclaringSyntaxReferences[0].GetSyntax(token) is not PropertyDeclarationSyntax declaration ||
            !compilation.ContainsSyntaxTree(declaration.SyntaxTree) ||
            project.Solution.GetDocument(declaration.SyntaxTree) is { } authored &&
            authored.Project.DocumentIds.Contains(authored.Id)) return null;

        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        var references = declaration.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(id => id.Ancestors().OfType<BaseObjectCreationExpressionSyntax>().Any())
            .Select(id => model.GetSymbolInfo(id, token).Symbol).OfType<ISymbol>()
            .Distinct(SymbolEqualityComparer.Default).ToArray();
        var methods = references.OfType<IMethodSymbol>().Where(m =>
            SymbolEqualityComparer.Default.Equals(m.ContainingType, property.ContainingType) &&
            m.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute))).ToArray();
        if (methods.Length != 1) return null;
        var execute = methods[0];
        var guardName = execute.GetAttributes().Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute))
            .SelectMany(a => a.NamedArguments).FirstOrDefault(a => a.Key == "CanExecute").Value.Value as string;
        if (guardName is null) return (execute, null);
        var guards = references.Where(symbol => symbol.Name == guardName && symbol is
            IMethodSymbol { ReturnType.SpecialType: SpecialType.System_Boolean } or
            IPropertySymbol { Type.SpecialType: SpecialType.System_Boolean }).ToArray();
        return (execute, guards.Length == 1 ? AuthoredGuard(guards[0], compilation, token) : null);
    }

    // A CanExecute Boolean can itself be generated. Follow only an actual
    // Toolkit getter back to its annotated field, never a naming convention.
    private static ISymbol AuthoredGuard(ISymbol guard, Compilation compilation, CancellationToken token)
    {
        if (guard is not IPropertySymbol property || property.DeclaringSyntaxReferences.Length != 1 ||
            !property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is
                    "CommunityToolkit.Mvvm.SourceGenerators.ObservablePropertyGenerator") ||
            property.DeclaringSyntaxReferences[0].GetSyntax(token) is not PropertyDeclarationSyntax declaration ||
            !compilation.ContainsSyntaxTree(declaration.SyntaxTree) ||
            declaration.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.ValueText == "get")?.ExpressionBody?.Expression is not { } body ||
            compilation.GetSemanticModel(body.SyntaxTree).GetSymbolInfo(body, token).Symbol is not IFieldSymbol field ||
            !SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType) ||
            !field.GetAttributes().Any(a => a.AttributeClass?.ContainingAssembly.Name == "CommunityToolkit.Mvvm" &&
                a.AttributeClass.ToDisplayString() == "CommunityToolkit.Mvvm.ComponentModel.ObservablePropertyAttribute"))
            return guard;
        return field;
    }
}
