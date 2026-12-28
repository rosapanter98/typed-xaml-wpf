using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeLocalization
{
    internal ImmutableArray<(string BaseName, string Key, int Arguments)> GetFormatContracts()
    {
        if (sourceType is null || !usages.Any(u => u.Arguments > 0) ||
            FindPublicStaticProperty(sourceType, "ResourceManager", context.Compilation) is not { } manager ||
            LocalResourceName(manager) is not { Length: > 0 } name || !ValidXml(name))
            return ImmutableArray<(string, string, int)>.Empty;

        SemanticModel? model = null;
        var contracts = ImmutableArray.CreateBuilder<(string, string, int)>();
        foreach (var (property, count) in usages.Where(u => u.Arguments > 0).Select(u => (u.Property, u.Arguments)).Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ResourceKey(property, manager, ref model) ?? property.Name;
            if (ValidXml(key)) contracts.Add((name, key, count));
        }
        return contracts.ToImmutable();

        // An opaque manager can use any CLR string. Keys that cannot occur in
        // XML have no corresponding .resx entry and cannot enter the manifest.
        static bool ValidXml(string value)
        {
            try { XmlConvert.VerifyXmlChars(value); return true; }
            catch (XmlException) { return false; }
        }
    }

    // Do not guess the resource base name from a class or XAML prefix. Follow
    // a direct local ResourceManager constructor or ResGen's cached getter.
    // External assemblies, custom managers and computed sources remain opaque.
    private string? LocalResourceName(IPropertySymbol manager)
    {
        if (manager.SetMethod is not null || manager.DeclaringSyntaxReferences.Length != 1 ||
            manager.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not PropertyDeclarationSyntax syntax ||
            !context.Compilation.ContainsSyntaxTree(syntax.SyntaxTree)) return null;

        // A field-backed getter can return something other than its initializer.
        var direct = syntax.Initializer is { } initial && syntax.AccessorList?.Accessors.All(a =>
            a.Body is null && a.ExpressionBody is null) == true ? initial.Value : GetterExpression(manager, cancellationToken);
        var creation = direct as BaseObjectCreationExpressionSyntax;
        if (creation is null && manager.ContainingType.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
                attribute.ConstructorArguments.Length == 2 &&
                attribute.ConstructorArguments[0].Value is "System.Resources.Tools.StronglyTypedResourceBuilder"))
        {
            var constructors = syntax.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().Take(2).ToArray();
            if (constructors.Length == 1) creation = constructors[0];
        }
        if (creation is null ||
            context.Compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(creation, cancellationToken)
                is not IObjectCreationOperation constructor ||
            !SymbolEqualityComparer.Default.Equals(constructor.Type,
                context.Compilation.GetTypeByMetadataName("System.Resources.ResourceManager"))) return null;

        if (constructor.Arguments.Length == 1 && constructor.Arguments[0].Value is ITypeOfOperation
            { TypeOperand: INamedTypeSymbol { IsGenericType: false, ContainingType: null } type } && IsLocal(type))
            return type.ToDisplayString(new SymbolDisplayFormat(typeQualificationStyle:
                SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces));

        if (constructor.Arguments.Length == 2 &&
            constructor.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value.ConstantValue
                is { HasValue: true, Value: string baseName } &&
            constructor.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 1)?.Value is IPropertyReferenceOperation
                { Property.Name: "Assembly", Instance: ITypeOfOperation owner } && IsLocal(owner.TypeOperand))
            return baseName;
        return null;

        bool IsLocal(ITypeSymbol symbol) =>
            SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, context.Compilation.Assembly);
    }
}
