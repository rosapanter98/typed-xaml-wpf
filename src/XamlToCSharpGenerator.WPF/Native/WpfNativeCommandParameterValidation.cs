using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeCommandParameterValidation
{
    private static readonly MarkupExpressionParser Parser = new();

    internal readonly record struct ElementParameter(int Line, int Column, SpecialType BoxedType);

    internal sealed class BindingCapture(XamlPropertyAssignment command, XamlPropertyAssignment? parameter,
        ElementParameter? elementParameter)
    {
        internal XamlPropertyAssignment Command { get; } = command;
        internal XamlPropertyAssignment? Parameter { get; } = parameter;
        internal ElementParameter? LiteralElement { get; } = elementParameter;
        internal WpfCompiledBinding.BoundValueType? CommandValue { get; private set; }
        internal WpfCompiledBinding.BoundValueType? ParameterValue { get; private set; }

        internal Action<WpfCompiledBinding.BoundValueType>? For(XamlPropertyAssignment assignment)
        {
            if (ReferenceEquals(assignment, Command)) return RecordCommand;
            return ReferenceEquals(assignment, Parameter) ? RecordParameter : null;
        }

        private void RecordCommand(WpfCompiledBinding.BoundValueType value) => CommandValue = value;
        private void RecordParameter(WpfCompiledBinding.BoundValueType value) => ParameterValue = value;
    }

    internal static BindingCapture? TryCreateCapture(XamlObjectNode node, INamedTypeSymbol? target, BindingContext context)
    {
        if (target is null || node.FactoryMethod is not null || !context.CompiledBindingsAllowed ||
            context.Compilation is not CSharpCompilation compilation)
            return null;

        XamlPropertyAssignment? command = null;
        XamlPropertyAssignment? parameter = null;
        foreach (var assignment in node.PropertyAssignments)
        {
            if (!IsDirectAttribute(assignment)) continue;
            if (assignment.PropertyName == "Command") command = assignment;
            else if (assignment.PropertyName == "CommandParameter") parameter = assignment;
        }

        if (command is null || !WpfCompiledBinding.IsDirectMarker(command.Value, context) ||
            !IsWpfCommandSource(target, compilation)) return null;

        var literalElement = parameter is null ? FindLiteralParameterElement(node, target, context) : null;
        return parameter is not null || literalElement.HasValue ? new BindingCapture(command, parameter, literalElement) : null;
    }

    internal static void Validate(BindingCapture? capture, BindingContext context, int firstAttributeDiagnostic)
    {
        if (capture is null || capture.CommandValue is not { } commandValue ||
            commandValue.Type is not INamedTypeSymbol commandType ||
            GetParameterContract(commandType, out var usesDefaultForNull) is not { } expected)
            return;
        var command = capture.Command;
        var parameter = capture.Parameter;
        var literalElement = capture.LiteralElement;
        var parameterLine = parameter?.Line ?? literalElement!.Value.Line;
        var parameterColumn = parameter?.Column ?? literalElement!.Value.Column;
        var compilation = commandValue.Compilation;

        // The ordinary binder owns syntax, source scope, and invalid binding option diagnostics.
        for (var i = firstAttributeDiagnostic; i < context.Diagnostics.Count; i++)
        {
            var diagnostic = context.Diagnostics[i];
            if (diagnostic.IsError &&
                ((diagnostic.Line == command.Line && diagnostic.Column == command.Column) ||
                 (diagnostic.Line == parameterLine && diagnostic.Column == parameterColumn)))
                return;
        }

        ITypeSymbol actual;
        if (literalElement is { } literal)
        {
            if (literal.BoxedType == SpecialType.None)
            {
                ValidateNull();
                return;
            }
            actual = compilation.GetSpecialType(literal.BoxedType);
        }
        else
        {
            var raw = parameter!.Value.Trim();
            if (raw.StartsWith("{", StringComparison.Ordinal) && !raw.StartsWith("{}", StringComparison.Ordinal))
            {
                if (Parser.TryParseMarkupExtension(raw, out var markup) && markup.Arguments.IsEmpty &&
                    WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Null)
                {
                    ValidateNull();
                    return;
                }
                if (capture.ParameterValue is not { } parameterValue) return;
                // Serial probes can resolve the command and parameter in different compilations.
                if (!ReferenceEquals(compilation, parameterValue.Compilation) &&
                    !WpfValidationTargetTypes.TryMap(expected, compilation, parameterValue.Compilation, out expected))
                    return;
                compilation = parameterValue.Compilation;
                actual = parameterValue.Type;
            }
            else
            {
                // The stock CommandParameter property is object-valued. An untyped XAML literal is a string.
                actual = compilation.GetSpecialType(SpecialType.System_String);
            }
        }

        if (!IsKnownType(actual) || CanPassBoxedValue(actual, expected, compilation))
            return;
        Report("'" + actual.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "'");

        void ValidateNull()
        {
            if (!usesDefaultForNull && expected.IsValueType && SymbolEqualityComparer.Default.Equals(UnwrapNullable(expected), expected))
                Report("null");
        }

        void Report(string parameterType) => context.Diagnostics.Add(new DiagnosticInfo("TX0225",
            "CommandParameter of type " + parameterType + " cannot be passed to a command expecting '" +
            expected.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "'.",
            context.Document.FilePath, parameterLine, parameterColumn, true));
    }

    private static ElementParameter? FindLiteralParameterElement(XamlObjectNode node, INamedTypeSymbol target, BindingContext context)
    {
        var parameter = TypeMemberFinder.FindProperty(target, "CommandParameter");
        var matching = node.PropertyElements.Where(IsCommandParameter).Take(2).ToArray();
        if (matching.Length != 1) return null;
        var element = matching[0];
        if (element.ObjectValues.Length != 1 || !element.Attributes.IsDefaultOrEmpty ||
            !string.IsNullOrWhiteSpace(element.RawTextContent ?? element.TextContent)) return null;

        var value = element.ObjectValues[0];
        if (!value.PropertyAssignments.IsDefaultOrEmpty) return null;
        if (WpfNativeMarkupRewriter.IsBareLanguageObject(value, "Null"))
            return new ElementParameter(element.Line, element.Column, SpecialType.None);

        // Keep the check on simple stock CLR literals. A custom object, unresolved alias,
        // or markup extension may supply a different value at runtime.
        if (value.XmlTypeName is not ("String" or "Int32" or "Boolean") ||
            !XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(value.XmlNamespace, out var clrNamespace, out var assembly) ||
            clrNamespace != "System" || assembly is not ("mscorlib" or "System.Runtime" or "System.Private.CoreLib") ||
            value.Condition is not null || value.Key is not null || value.Name is not null || value.FieldModifier is not null ||
            value.DataType is not null || value.CompileBindings is not null || value.FactoryMethod is not null ||
            value.ArrayItemType is not null || value.IsShared is not null || !value.TypeArguments.IsDefaultOrEmpty ||
            !value.ConstructorArguments.IsDefaultOrEmpty || !value.ChildObjects.IsDefaultOrEmpty ||
            !value.PropertyElements.IsDefaultOrEmpty || (value.RawTextContent ?? value.TextContent) is not { } text ||
            text.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;

        var boxedType = TypeResolver.ResolveTypeSymbol(value.XmlNamespace, value.XmlTypeName, value.TypeArguments,
            context.WithXmlNamespaces(value.XmlNamespaces))?.SpecialType ?? SpecialType.None;
        var isLiteral = boxedType switch
        {
            SpecialType.System_String => true,
            SpecialType.System_Int32 => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            SpecialType.System_Boolean => bool.TryParse(text, out _),
            _ => false
        };
        return isLiteral ? new ElementParameter(element.Line, element.Column, boxedType) : null;

        bool IsCommandParameter(XamlPropertyElement property)
        {
            if (property.Condition is not null || !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(
                    property.PropertyName, out var ownerName, out var member) || member != "CommandParameter") return false;
            var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbolWithNamespace(ownerName, property.XmlNamespace,
                node.XmlNamespace, context.WithXmlNamespaces(property.XmlNamespaces), out var ownerNamespace, out _);
            return owner is not null && property.XmlNamespace == ownerNamespace &&
                TypeMemberFinder.IsSameOrDerivedFrom(target, owner) &&
                TypeMemberFinder.FindProperty(owner, member) is { } wrapper &&
                SymbolEqualityComparer.Default.Equals(parameter, wrapper);
        }
    }

    private static bool IsDirectAttribute(XamlPropertyAssignment assignment) =>
        assignment.Condition is null && !assignment.IsAttached && assignment.XmlNamespace.Length == 0;

    // A custom control can change the stock CommandParameter coercion through
    // metadata registered outside the control's own declaration.
    internal static bool HasKnownTargetMetadata(INamedTypeSymbol target, Compilation compilation)
    {
        if (WpfKnownTypeResolver.TryResolve("System.Windows.Controls.Primitives", "ButtonBase", compilation, out var button) &&
            button is not null && SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, button.ContainingAssembly))
            return true;

        return WpfKnownTypeResolver.TryResolve("System.Windows.Input", "InputBinding", compilation, out var input) &&
            input is not null && SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, input.ContainingAssembly) &&
            TypeMemberFinder.IsSameOrDerivedFrom(target, input);
    }

    private static bool IsWpfCommandSource(INamedTypeSymbol target, Compilation compilation)
    {
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Input", "RoutedCommand", compilation, out var routed) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls.Primitives", "ButtonBase", compilation, out var button) ||
            routed?.ContainingAssembly is not { } core || button?.ContainingAssembly is not { } framework ||
            core.GetTypeByMetadataName("System.Windows.Input.ICommandSource") is not { } commandSource)
            return false;

        // Resolve the public WPF CLR properties themselves so a shadowing member or a
        // custom ICommandSource implementation cannot supply a different XAML contract.
        return UsesStockProperty("Command") && UsesStockProperty("CommandParameter");

        bool UsesStockProperty(string name)
        {
            var contract = commandSource.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            return contract is not null && TypeMemberFinder.FindProperty(target, name) is { } property &&
                (SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, core) ||
                 SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, framework)) &&
                SymbolEqualityComparer.Default.Equals(property, target.FindImplementationForInterfaceMember(contract));
        }
    }

    private static ITypeSymbol? GetParameterContract(INamedTypeSymbol commandType, out bool usesDefaultForNull)
    {
        usesDefaultForNull = false;
        if (commandType.MetadataName == "ReactiveCommand`2" &&
            commandType.ContainingNamespace.ToDisplayString() == "ReactiveUI" &&
            commandType.ContainingAssembly.Name == "ReactiveUI")
        {
            // ReactiveCommand executes a null ICommand argument as default(TParam).
            usesDefaultForNull = true;
            var reactiveParameter = commandType.TypeArguments[0];
            return IsKnownType(reactiveParameter) ? reactiveParameter : null;
        }

        if (commandType.MetadataName == "DelegateCommand`1" &&
            commandType.ContainingNamespace.ToDisplayString() == "Prism.Commands" &&
            commandType.ContainingAssembly.Name == "Prism")
        {
            var prismParameter = commandType.TypeArguments[0];
            return IsKnownType(prismParameter) ? prismParameter : null;
        }

        ITypeSymbol? parameterType = null;
        foreach (var type in commandType.AllInterfaces.Prepend(commandType))
        {
            if (type.MetadataName is not ("IRelayCommand`1" or "IAsyncRelayCommand`1") ||
                type.ContainingNamespace.ToDisplayString() != "CommunityToolkit.Mvvm.Input" ||
                type.ContainingAssembly.Name != "CommunityToolkit.Mvvm")
                continue;

            var candidate = type.TypeArguments[0];
            if (!IsKnownType(candidate) ||
                parameterType is not null && !SymbolEqualityComparer.Default.Equals(parameterType, candidate))
                return null;
            parameterType = candidate;
        }
        return parameterType;
    }

    private static bool IsKnownType(ITypeSymbol type) =>
        type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter);

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            ? named.TypeArguments[0] : type;

    private static bool CanPassBoxedValue(ITypeSymbol actual, ITypeSymbol expected, CSharpCompilation compilation)
    {
        var conversion = compilation.ClassifyConversion(UnwrapNullable(actual), UnwrapNullable(expected));
        // These commands receive the boxed WPF value. A numeric or user-defined conversion here
        // would require changing the object that WPF actually passes to Execute.
        return conversion.Exists && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsUnboxing);
    }
}
