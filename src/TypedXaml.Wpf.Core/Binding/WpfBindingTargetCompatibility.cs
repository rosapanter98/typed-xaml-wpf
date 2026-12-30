using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Binding;

// A failed C# assignment alone is insufficient: WPF also converts primitives,
// strings and nullable values, consults TypeDescriptor, and tests interfaces at runtime.
internal static class WpfBindingTargetCompatibility
{
    internal static void Validate(XamlPropertyAssignment assignment, string path, ITypeSymbol source,
        IPropertySymbol? leaf, Compilation pathCompilation, INamedTypeSymbol owner, string property,
        ITypeSymbol target, BindingContext context)
    {
        // A runtime value behind an interface (including IEnumerable<T>) can
        // implement a second, unrelated contract that the declaration hides.
        if (source.TypeKind is TypeKind.Interface or TypeKind.Dynamic ||
            source.SpecialType is SpecialType.System_Object or SpecialType.System_String ||
            pathCompilation is not CSharpCompilation compilation ||
            !WpfValidationTargetTypes.TryMap(target, context.Compilation, compilation, out var destination) ||
            compilation.ClassifyConversion(source, destination).IsImplicit ||
            HasConverter(leaf) || HasConverter(TypeMemberFinder.FindProperty(owner, property)) ||
            HasRuntimeConversion(source) || HasRuntimeConversion(destination))
            return;

        if (destination.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
        {
            // WPF tests interface compatibility per instance. A List<Supplier>
            // subclass can also implement IEnumerable<Customer>.
            if (source is not IArrayTypeSymbol && !source.IsSealed ||
                WpfNativeItemsSourceType.GetItemType(source, compilation) is not { } from ||
                WpfNativeItemsSourceType.GetItemType(destination, compilation) is not { } to ||
                HasRuntimeConversion(from) || HasRuntimeConversion(to) ||
                !Disjoint(from, to, compilation)) return;
        }
        else if (!Disjoint(source, destination, compilation)) return;

        var diagnostic = new DiagnosticInfo("TX0248",
            $"Binding path '{path}' has type '{source.ToDisplayString()}', but '{owner.ToDisplayString()}.{property}' " +
            $"expects '{destination.ToDisplayString()}'. Bind a compatible property or specify a Converter.",
            context.Document.FilePath, assignment.Line, assignment.Column, IsError: true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, new TextSpan(0, assignment.Value.Length));
    }

    internal static bool Disjoint(ITypeSymbol source, ITypeSymbol target, CSharpCompilation compilation) =>
        source.TypeKind is TypeKind.Class or TypeKind.Struct && target.TypeKind is TypeKind.Class or TypeKind.Struct &&
        source.SpecialType == SpecialType.None && target.SpecialType == SpecialType.None &&
        source.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T &&
        target.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T &&
        !compilation.ClassifyConversion(source, target).Exists && !compilation.ClassifyConversion(target, source).Exists;

    internal static bool HasRuntimeConversion(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (HasConverter(current)) return true;
        return type.AllInterfaces.Any(contract => contract.ToDisplayString() is
            "System.ComponentModel.ICustomTypeDescriptor" or "System.Reflection.ICustomTypeProvider" or
            "System.Dynamic.IDynamicMetaObjectProvider" or "System.ComponentModel.IListSource");
    }

    internal static bool HasConverter(ISymbol? symbol) => symbol is not null &&
        symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() is
            "System.ComponentModel.TypeConverterAttribute" or "System.ComponentModel.TypeDescriptionProviderAttribute");
}
