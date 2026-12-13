using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeCommandParameterValidation
{
    private static readonly MarkupExpressionParser Parser = new();

    private enum ParameterHandling { Standard, NullAsDefault, DirectCast }

    internal readonly record struct ElementParameter(int Line, int Column, ITypeSymbol? BoxedType);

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
        // An x:Class root can apply application-defined dependency property metadata
        // even when its XAML tag names a stock WPF control.
        if (target is null || node.FactoryMethod is not null || !context.CompiledBindingsAllowed ||
            context.Compilation is not CSharpCompilation compilation ||
            (context.Document.IsClassBacked && ReferenceEquals(node, context.Document.RootObject)))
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
            !IsStockCommandSource(target, compilation)) return null;

        var literalElement = parameter is null ? FindLiteralParameterElement(node, target, context) : null;
        return parameter is not null || literalElement.HasValue ? new BindingCapture(command, parameter, literalElement) : null;
    }

    internal static void Validate(BindingCapture? capture, BindingContext context, int firstAttributeDiagnostic,
        Action<DiagnosticInfo, XamlPropertyAssignment, string>? recordMarkupArgument)
    {
        if (capture is null || capture.CommandValue is not { } commandValue ||
            commandValue.Type is not INamedTypeSymbol commandType ||
            GetParameterContract(commandType, out var handling) is not { } expected)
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
        string? markupArgument = null;
        if (literalElement is { } literal)
        {
            if (literal.BoxedType is not { } boxedType)
            {
                ValidateNull();
                return;
            }
            actual = boxedType;
            if (!ReferenceEquals(context.Compilation, compilation) &&
                !WpfValidationTargetTypes.TryMap(actual, context.Compilation, compilation, out actual))
                return;
        }
        else
        {
            var raw = parameter!.Value.Trim();
            if (raw.StartsWith("{", StringComparison.Ordinal) && !raw.StartsWith("{}", StringComparison.Ordinal))
            {
                var kind = Parser.TryParseMarkupExtension(raw, out var markup)
                    ? WpfMarkupExtensionSemantics.Classify(markup.Name, context)
                    : XamlMarkupExtensionKind.Unknown;
                if (kind == XamlMarkupExtensionKind.Null && markup.Arguments.IsEmpty)
                {
                    if (parameter.Value[0] == '{')
                    {
                        ValidateNull();
                        return;
                    }
                    // Stock WPF treats leading whitespace before x:Null as literal text.
                    actual = compilation.GetSpecialType(SpecialType.System_String);
                }
                else if (kind == XamlMarkupExtensionKind.Static && parameter.Value[0] == '{' &&
                    ResolveStaticConstantField(markup, parameter, context) is { } field)
                {
                    markupArgument = markup.Arguments[0].RawValue;
                    if (field.ConstantValue is null)
                    {
                        ValidateNull();
                        return;
                    }
                    actual = field.Type;
                    if (!ReferenceEquals(context.Compilation, compilation) &&
                        !WpfValidationTargetTypes.TryMap(actual, context.Compilation, compilation, out actual))
                        return;
                }
                else if (kind == XamlMarkupExtensionKind.Type && parameter.Value[0] == '{' &&
                    HasResolvedTypeArgument(markup, context) &&
                    compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly
                        .GetTypeByMetadataName("System.Type") is { } type)
                {
                    // TypeExtension supplies the reflection object, regardless of the named type.
                    actual = type;
                    markupArgument = markup.Arguments[0].RawValue;
                }
                else
                {
                    if (capture.ParameterValue is not { } parameterValue) return;
                    // Serial probes can resolve the command and parameter in different compilations.
                    if (!ReferenceEquals(compilation, parameterValue.Compilation) &&
                        !WpfValidationTargetTypes.TryMap(expected, compilation, parameterValue.Compilation, out expected))
                        return;
                    compilation = parameterValue.Compilation;
                    actual = parameterValue.Type;
                }
            }
            else
            {
                // The stock CommandParameter property is object-valued. An untyped XAML literal is a string.
                actual = compilation.GetSpecialType(SpecialType.System_String);
            }
        }

        if (!IsKnownType(actual) || CanPassBoxedValue(actual, expected, compilation, handling))
            return;
        Report("'" + actual.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "'");

        void ValidateNull()
        {
            if (RejectsNull(expected, handling))
                Report("null");
        }

        void Report(string parameterType)
        {
            var diagnostic = new DiagnosticInfo("TX0225",
                "CommandParameter of type " + parameterType + " cannot be passed to a command expecting '" +
                expected.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "'.",
                context.Document.FilePath, parameterLine, parameterColumn, true);
            context.Diagnostics.Add(diagnostic);
            if (parameter is not null && markupArgument is not null)
                recordMarkupArgument?.Invoke(diagnostic, parameter, markupArgument);
        }
    }

    private static bool HasResolvedTypeArgument(MarkupExtensionInfo markup, BindingContext context)
    {
        if (markup.Arguments.Length != 1 ||
            !XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var extension) ||
            extension is not ("Type" or "TypeExtension") || markup.Name != prefix + ":" + extension ||
            !context.XmlNamespaces.TryGetValue(prefix, out var extensionNamespace) ||
            extensionNamespace != WpfXmlNamespaces.Xaml)
            return false;

        var argument = markup.Arguments[0];
        var token = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
        if ((argument.IsNamed && argument.Name != "TypeName") ||
            !WpfNativeMarkupRewriter.TryResolveTypeQName(token, context, out var xmlNamespace, out var name, out var operand) ||
            operand is null || operand.TypeKind == TypeKind.Error || operand.Arity != 0 || operand.ContainingType is not null ||
            !context.Compilation.IsSymbolAccessibleWithin(operand, context.Compilation.Assembly))
            return false;

        if (!XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly))
            return true;

        // Known framework types can bypass the ordinary resolver's assembly filter.
        // Respect the CLR alias here, including facade assemblies that forward the type.
        return string.IsNullOrEmpty(assembly)
            ? SymbolEqualityComparer.Default.Equals(operand.ContainingAssembly, context.Compilation.Assembly)
            : SymbolEqualityComparer.Default.Equals(operand,
                TypeResolver.ResolveClrNamespaceType(clrNamespace, name, assembly, context.Compilation));
    }

    private static IFieldSymbol? ResolveStaticConstantField(MarkupExtensionInfo markup,
        XamlPropertyAssignment parameter, BindingContext context)
    {
        if (markup.Arguments.Length != 1) return null;
        var member = markup.Arguments[0];
        if ((member.IsNamed && member.Name != "Member") ||
            !WpfStaticMemberBinder.TryResolveReference(markup, QuietStaticLookup(context),
                parameter.Line, parameter.Column, out var owner, out var name))
            return null;

        return ProveStaticConstantField(XamlQuotedValueSemantics.TrimAndUnquote(member.Value), owner, name, context);
    }

    private static IFieldSymbol? ResolveStaticConstantField(XamlObjectNode value, BindingContext context)
    {
        if (!WpfNativeMarkupRewriter.IsBareLanguageObject(value, "Static") || value.PropertyAssignments.Length != 1)
            return null;

        var member = value.PropertyAssignments[0];
        if (!IsDirectAttribute(member) || member.PropertyName != "Member") return null;

        var scoped = context.WithXmlNamespaces(value.XmlNamespaces);
        return WpfStaticMemberBinder.TryResolveReference(value, QuietStaticLookup(scoped), out var owner, out var name)
            ? ProveStaticConstantField(member.Value.Trim(), owner, name, scoped)
            : null;
    }

    // A failed probe belongs to the usual x:Static/WPF validation.
    private static BindingContext QuietStaticLookup(BindingContext context) =>
        new(context.Document, context.Compilation, context.XmlnsMap, ImmutableArray.CreateBuilder<DiagnosticInfo>(),
            context.StrictMode, context.CSharpExpressionsEnabled, context.ImplicitCSharpExpressionsEnabled,
            xmlNamespaces: context.XmlNamespaces);

    private static IFieldSymbol? ProveStaticConstantField(string member, INamedTypeSymbol owner, string name, BindingContext context)
    {
        if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(member, '.', out var ownerToken, out _) ||
            !WpfNativeMarkupRewriter.TryResolveTypeQName(ownerToken, context, out var xmlNamespace, out _, out var selected) ||
            (ownerToken.IndexOf(':') < 0 && xmlNamespace != WpfXmlNamespaces.Presentation) ||
            !SymbolEqualityComparer.Default.Equals(owner, selected))
            return null;

        // Require the authored CLR assembly scope even if the static binder found a known WPF type.
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out _, out var assembly) &&
            (string.IsNullOrEmpty(assembly)
                ? !SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, context.Compilation.Assembly)
                : !string.Equals(owner.ContainingAssembly.Name, assembly, StringComparison.OrdinalIgnoreCase)))
            return null;

        var members = owner.GetMembers(name);
        return members.Length == 1 &&
            members[0] is IFieldSymbol { IsStatic: true, HasConstantValue: true, DeclaredAccessibility: Accessibility.Public } field &&
            (owner.TypeKind != TypeKind.Enum || SymbolEqualityComparer.Default.Equals(field.Type, owner)) &&
            context.Compilation.IsSymbolAccessibleWithin(field, context.Compilation.Assembly) ? field : null;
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
        if (value.PropertyAssignments.IsDefaultOrEmpty && WpfNativeMarkupRewriter.IsBareLanguageObject(value, "Null"))
            return new ElementParameter(element.Line, element.Column, null);
        if (ResolveStaticConstantField(value, context) is { } field)
            return new ElementParameter(element.Line, element.Column, field.ConstantValue is null ? null : field.Type);

        // Keep the check on simple stock CLR literals. A custom object, unresolved alias,
        // or markup extension may supply a different value at runtime.
        if (!value.PropertyAssignments.IsDefaultOrEmpty || value.XmlTypeName is not ("String" or "Int32" or "Boolean") ||
            !XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(value.XmlNamespace, out var clrNamespace, out var assembly) ||
            clrNamespace != "System" || assembly is not ("mscorlib" or "System.Runtime" or "System.Private.CoreLib") ||
            value.Condition is not null || value.Key is not null || value.Name is not null || value.FieldModifier is not null ||
            value.DataType is not null || value.CompileBindings is not null || value.FactoryMethod is not null ||
            value.ArrayItemType is not null || value.IsShared is not null || !value.TypeArguments.IsDefaultOrEmpty ||
            !value.ConstructorArguments.IsDefaultOrEmpty || !value.ChildObjects.IsDefaultOrEmpty ||
            !value.PropertyElements.IsDefaultOrEmpty || (value.RawTextContent ?? value.TextContent) is not { } text ||
            text.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;

        var boxedType = TypeResolver.ResolveTypeSymbol(value.XmlNamespace, value.XmlTypeName, value.TypeArguments,
            context.WithXmlNamespaces(value.XmlNamespaces));
        var isLiteral = boxedType?.SpecialType switch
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

    private static bool IsStockCommandSource(INamedTypeSymbol target, Compilation compilation)
    {
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Input", "RoutedCommand", compilation, out var routed) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls.Primitives", "ButtonBase", compilation, out var button) ||
            routed?.ContainingAssembly is not { } core || button?.ContainingAssembly is not { } framework ||
            core.GetTypeByMetadataName("System.Windows.Input.ICommandSource") is not { } commandSource)
            return false;

        // A custom control or input binding can coerce the parameter through
        // metadata registered elsewhere in the application.
        var assembly = target.ContainingAssembly;
        if (!SymbolEqualityComparer.Default.Equals(assembly, core) &&
            !SymbolEqualityComparer.Default.Equals(assembly, framework)) return false;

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

    private static bool RejectsNull(ITypeSymbol expected, ParameterHandling handling) =>
        handling != ParameterHandling.NullAsDefault && expected.IsValueType &&
        SymbolEqualityComparer.Default.Equals(UnwrapNullable(expected), expected);

    internal static void ValidateSubmit(XamlPropertyAssignment action, WpfCompiledBinding.BoundValueType command,
        BindingContext context)
    {
        if (command.Type is not INamedTypeSymbol commandType ||
            GetParameterContract(commandType, out var handling) is not { } expected ||
            !RejectsNull(expected, handling)) return;
        context.Diagnostics.Add(new DiagnosticInfo("TX0225",
            "TextBox.Submit passes null to a command expecting '" +
            expected.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) +
            "'. Use a parameterless command or a tx:Call with an explicit argument.",
            context.Document.FilePath, action.Line, action.Column, true));
    }

    internal static void ValidateRow(XamlPropertyAssignment action, WpfCompiledBinding.BoundValueType command,
        INamedTypeSymbol row, BindingContext context)
    {
        if (command.Type is not INamedTypeSymbol commandType ||
            GetParameterContract(commandType, out var handling) is not { } expected ||
            !WpfValidationTargetTypes.TryMap(row, context.Compilation, command.Compilation, out var actual) ||
            CanPassBoxedValue(actual, expected, command.Compilation, handling)) return;
        context.Diagnostics.Add(new DiagnosticInfo("TX0225",
            "The clicked item of type '" + row.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) +
            "' cannot be passed to a command expecting '" + expected.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) + "'.",
            context.Document.FilePath, action.Line, action.Column, true));
    }

    private static ITypeSymbol? GetParameterContract(INamedTypeSymbol commandType, out ParameterHandling handling)
    {
        handling = ParameterHandling.Standard;
        if (commandType.MetadataName == "ReactiveCommand`2" &&
            commandType.ContainingNamespace.ToDisplayString() == "ReactiveUI" &&
            commandType.ContainingAssembly.Name == "ReactiveUI")
        {
            // ReactiveCommand executes a null ICommand argument as default(TParam).
            handling = ParameterHandling.NullAsDefault;
            var reactiveParameter = commandType.TypeArguments[0];
            return IsKnownType(reactiveParameter) ? reactiveParameter : null;
        }

        if (commandType.MetadataName is ("DelegateCommand`1" or "AsyncDelegateCommand`1") &&
            commandType.ContainingNamespace.ToDisplayString() == "Prism.Commands" &&
            commandType.ContainingAssembly.Name == "Prism")
        {
            handling = ParameterHandling.DirectCast;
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

    private static bool CanPassBoxedValue(ITypeSymbol actual, ITypeSymbol expected, CSharpCompilation compilation,
        ParameterHandling handling)
    {
        // Prism casts its boxed argument directly. The CLR permits an enum and its exact underlying
        // integral type to unbox to each other, except when the destination is Nullable<T>.
        var source = UnwrapNullable(actual);
        if (handling == ParameterHandling.DirectCast && (source.TypeKind == TypeKind.Enum || expected.TypeKind == TypeKind.Enum))
        {
            var sourceStorage = (source as INamedTypeSymbol)?.EnumUnderlyingType ?? source;
            var targetStorage = (expected as INamedTypeSymbol)?.EnumUnderlyingType ?? expected;
            if (SymbolEqualityComparer.Default.Equals(sourceStorage, targetStorage)) return true;
        }

        var conversion = compilation.ClassifyConversion(source, UnwrapNullable(expected));
        // These commands receive the boxed WPF value. A numeric or user-defined conversion here
        // would require changing the object that WPF actually passes to Execute.
        return conversion.Exists && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsUnboxing);
    }
}
