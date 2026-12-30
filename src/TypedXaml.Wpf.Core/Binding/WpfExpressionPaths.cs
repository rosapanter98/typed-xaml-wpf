using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Compile-time resolved observation paths. Evaluation retains the original C# tree.</summary>
internal static class WpfExpressionPaths
{
    internal const string SelfSource = "RelativeSource = global::System.Windows.Data.RelativeSource.Self";
    internal const string ItemsOwnerSource = "RelativeSource = new global::System.Windows.Data.RelativeSource(" +
        "global::System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(global::System.Windows.Controls.ItemsControl), 1)";
    internal const string TemplateParentSource = "RelativeSource = global::System.Windows.Data.RelativeSource.TemplatedParent";

    internal sealed record ObservedPath(string Root, List<IPropertySymbol> Properties);

    // Called before rewriting for syntax that cannot produce reliable observation paths.
    internal static string? GetUnsupportedRead(SyntaxNode node) => node switch
    {
        ElementAccessExpressionSyntax or ElementBindingExpressionSyntax =>
            "Indexing is not supported in reactive expressions; expose an observable property or use native Binding.",
        ListPatternSyntax =>
            "List patterns are not supported in reactive expressions because they read collection contents.",
        RecursivePatternSyntax { PositionalPatternClause: not null } =>
            "Positional patterns are not supported in reactive expressions; use explicit property paths.",
        DeclarationPatternSyntax { Designation: not DiscardDesignationSyntax } or
            VarPatternSyntax { Designation: not DiscardDesignationSyntax } or
            RecursivePatternSyntax { Designation: not null and not DiscardDesignationSyntax } =>
            "Pattern variables are not supported in reactive expressions; use an explicit property path or null coalescing.",
        _ => null
    };

    internal static bool IsFormatArgument(ArgumentSyntax argument, SemanticModel model) =>
        GetExplicitFormatParameter(argument, model) is { Name: "format", Type.SpecialType: SpecialType.System_String };

    private static IParameterSymbol? GetExplicitFormatParameter(ArgumentSyntax argument, SemanticModel model) =>
        model.GetOperation(argument) is IArgumentOperation
            { ArgumentKind: ArgumentKind.Explicit, Parameter: { } parameter } && IsCompositeFormat(parameter.ContainingSymbol)
            ? parameter : null;

    private static bool IsNormalArrayFormat(InvocationExpressionSyntax invocation, SemanticModel model)
    {
        if (model.GetOperation(invocation) is not IInvocationOperation operation || !IsCompositeFormat(operation.TargetMethod))
            return false;

        var parameters = operation.TargetMethod.Parameters;
        var hasSupportedSignature = parameters.Length switch
        {
            2 => parameters[0].Name == "format",
            3 => parameters[0].Name == "provider" && parameters[1].Name == "format",
            _ => false
        };
        return hasSupportedSignature && operation.Arguments.Any(static argument => argument is
        {
            ArgumentKind: ArgumentKind.Explicit,
            Parameter: { Name: "args", IsParams: true,
                Type: IArrayTypeSymbol { IsSZArray: true, ElementType.SpecialType: SpecialType.System_Object } }
        });
    }

    private static bool IsCompositeFormat(ISymbol? symbol) =>
        symbol is IMethodSymbol { IsStatic: true, Name: "Format", ContainingType.SpecialType: SpecialType.System_String } method &&
        method.Parameters.Any(parameter => parameter.Name == "format" && parameter.Type.SpecialType == SpecialType.System_String);

    public static bool TryCollect(ExpressionSyntax expression, SemanticModel model,
        Func<MemberAccessExpressionSyntax, SemanticModel, bool> isLocalizedFormat,
        out List<ObservedPath> paths, out string? error, IReadOnlyCollection<string>? extraRoots = null)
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

        void AddPath(ObservedPath path)
        {
            if (!collected.Any(existing => existing.Root == path.Root &&
                existing.Properties.SequenceEqual(path.Properties, SymbolEqualityComparer.Default)))
                collected.Add(path);
        }

        void ObservePattern(ExpressionSyntax input, IPatternOperation? pattern)
        {
            if (pattern is null)
            {
                failure ??= "Cannot resolve the properties read by this reactive pattern.";
                return;
            }
            var prefix = TryPath(input, null, out var properties, out var root)
                ? new ObservedPath(root, properties) : null;
            ObserveMembers(pattern, prefix, model.GetTypeInfo(input).Type);
        }

        void ObserveMembers(IPatternOperation pattern, ObservedPath? prefix, ITypeSymbol? receiver)
        {
            switch (pattern)
            {
                case IBinaryPatternOperation binary:
                    ObserveMembers(binary.LeftPattern, prefix, receiver);
                    ObserveMembers(binary.RightPattern, prefix, receiver);
                    break;
                case INegatedPatternOperation negated:
                    ObserveMembers(negated.Pattern, prefix, receiver);
                    break;
                case IRecursivePatternOperation recursive:
                    foreach (var subpattern in recursive.PropertySubpatterns)
                    {
                        if (prefix is null || receiver is null)
                        {
                            failure ??= "A reactive property pattern requires an observable input property chain.";
                            return;
                        }
                        if (subpattern.Member is not IPropertyReferenceOperation reference ||
                            !IsObservableProperty(reference.Property))
                        {
                            failure ??= "Reactive property patterns require public readable instance properties.";
                            return;
                        }

                        var property = reference.Property;
                        var conversion = model.Compilation.ClassifyCommonConversion(UnwrapNullable(receiver), property.ContainingType);
                        if (!conversion.IsImplicit || conversion.IsUserDefined)
                        {
                            failure ??= "Reactive property patterns cannot observe properties that require narrowing the input type.";
                            return;
                        }

                        var path = new ObservedPath(prefix.Root, new List<IPropertySymbol>(prefix.Properties) { property });
                        AddPath(path);
                        ObserveMembers(subpattern.Pattern, path, property.Type);
                    }
                    break;
            }
        }

        void Walk(SyntaxNode node)
        {
            if (node is ExpressionSyntax candidate && TryPath(candidate, null, out var path, out var root) && path.Count != 0)
            {
                AddPath(new ObservedPath(root, path));
                return;
            }
            if (node is IsPatternExpressionSyntax test && ReadsPatternProperties(test.Pattern))
                ObservePattern(test.Expression, (model.GetOperation(test) as IIsPatternOperation)?.Pattern);
            if (node is SwitchExpressionArmSyntax arm && ReadsPatternProperties(arm.Pattern) &&
                arm.Parent is SwitchExpressionSyntax selection)
                ObservePattern(selection.GoverningExpression, (model.GetOperation(arm) as ISwitchExpressionArmOperation)?.Pattern);
            if (node is SubpatternSyntax subpattern)
            {
                Walk(subpattern.Pattern);
                return;
            }
            if (node is InvocationExpressionSyntax invocation)
            {
                if (!IsCompositeFormat(model.GetSymbolInfo(invocation).Symbol))
                {
                    failure ??= "Reactive formatting requires a string.Format overload with a string format.";
                    return;
                }
                foreach (var argument in invocation.ArgumentList.Arguments) Walk(argument.Expression);
                return;
            }
            // Static value leaves are evaluated, never observed as model paths.
            if (node is MemberAccessExpressionSyntax member && isLocalizedFormat(member, model)) return;
            if (node is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax)
            {
                var symbol = model.GetSymbolInfo(node).Symbol;
                // A type test reads nothing.
                if (symbol is INamedTypeSymbol && node.Parent is PatternSyntax) return;
                if (symbol is IFieldSymbol { IsConst: true, ContainingType.TypeKind: TypeKind.Enum } ||
                    WpfExpressionKnownValues.IsValue(symbol, model.Compilation)) return;
                failure ??= symbol is IPropertySymbol { IsStatic: true, Type.SpecialType: SpecialType.System_String }
                    ? "A XAML-qualified static string can only be used as string.Format's format argument."
                    : "Only public readable instance-property chains rooted in x:DataType and predefined WPF values are supported.";
                return;
            }
            foreach (var child in node.ChildNodes()) Walk(child);
        }

        bool TryPath(ExpressionSyntax node, ObservedPath? prefix, out List<IPropertySymbol> path, out string root)
        {
            path = new List<IPropertySymbol>();
            root = prefix?.Root ?? string.Empty;
            if (node is ParenthesizedExpressionSyntax parentheses) return TryPath(parentheses.Expression, prefix, out path, out root);
            if (node is IdentifierNameSyntax identifier &&
                (identifier.Identifier.ValueText == "__context" || extraRoots?.Contains(identifier.Identifier.ValueText) == true))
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
            if (model.GetSymbolInfo(node).Symbol is not IPropertySymbol property || !IsObservableProperty(property))
                return false;
            // Nullable values box as their underlying value. Observe the nullable receiver;
            // keep Value/HasValue in the C# evaluation, never in the native path.
            if (property.ContainingType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                (property.Name == "Value" || property.Name == "HasValue")) return true;
            path.Add(property);
            return true;
        }
    }

    private static bool ReadsPatternProperties(PatternSyntax pattern) =>
        pattern.DescendantNodesAndSelf().Any(node => node is PropertyPatternClauseSyntax { Subpatterns.Count: > 0 });

    internal static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : type;

    internal static bool IsObservableProperty(IPropertySymbol property) =>
        !property.IsStatic && !property.IsIndexer && property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
        !property.Type.IsRefLikeType && property.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer);

    private static bool IsRelative(ExpressionSyntax expression)
        => expression switch
        {
            MemberBindingExpressionSyntax => true,
            MemberAccessExpressionSyntax member => IsRelative(member.Expression),
            ConditionalAccessExpressionSyntax conditional => IsRelative(conditional.Expression),
            ParenthesizedExpressionSyntax parentheses => IsRelative(parentheses.Expression),
            _ => false
        };

    private static SwitchExpressionArmSyntax SwitchFallback(string prefix) => SyntaxFactory.SwitchExpressionArm(
        SyntaxFactory.VarPattern(SyntaxFactory.DiscardDesignation()),
        SyntaxFactory.ThrowExpression(SyntaxFactory.ObjectCreationExpression(
            SyntaxFactory.ParseTypeName(prefix + ExpressionBindingEmitter.UnmatchedSwitchExceptionName))
            .WithArgumentList(SyntaxFactory.ArgumentList()))).NormalizeWhitespace();

    public static ExpressionSyntax RewriteReads(ExpressionSyntax expression, SemanticModel model, bool useSwitchFallback,
        string helperPrefix) =>
        expression.ReplaceNodes(expression.DescendantNodesAndSelf().Where(node => node switch
        {
            SwitchExpressionSyntax selection => useSwitchFallback &&
                model.GetOperation(selection) is ISwitchExpressionOperation { IsExhaustive: false },
            InvocationExpressionSyntax invocation => IsNormalArrayFormat(invocation, model),
            ArgumentSyntax argument => IsFormatArgument(argument, model) &&
                argument.Parent?.Parent is InvocationExpressionSyntax format && !IsNormalArrayFormat(format, model),
            MemberAccessExpressionSyntax member => model.GetSymbolInfo(member).Symbol is IPropertySymbol
                { Name: "Value", ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T },
            _ => false
        }), (_, rewritten) => rewritten switch
        {
            SwitchExpressionSyntax selection => selection.WithArms(selection.Arms.Add(SwitchFallback(helperPrefix))),
            // Keep argument syntax and order, including reordered named arguments.
            InvocationExpressionSyntax invocation => invocation.WithExpression(SyntaxFactory.ParseExpression(
                helperPrefix + "__WXSG_ExpressionConverter.FormatArray").WithTriviaFrom(invocation.Expression)),
            ArgumentSyntax argument => argument.WithExpression(SyntaxFactory.ParseExpression(
                helperPrefix + "__WXSG_ExpressionConverter.RequireFormat(" + argument.Expression + ")").WithTriviaFrom(argument.Expression)),
            MemberAccessExpressionSyntax member => SyntaxFactory.ParseExpression(
                helperPrefix + "__WXSG_RequireValue(" + member.Expression + ")").WithTriviaFrom(member),
            _ => rewritten
        });

    private static bool IsDependencyObject(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == "System.Windows.DependencyObject") return true;
        return false;
    }

    public static string EmitBinding(ObservedPath observed, string? elementName, WpfAuthoredLocation location,
        BindingContext context, bool templateParent = false, string? dataContextSource = null) =>
        EmitBinding(observed.Properties.Select(property => EmitProperty(property, location, context)), elementName, templateParent, dataContextSource);

    internal static string EmitDataContextBinding(string source) =>
        EmitBinding(Array.Empty<string>(), null, templateParent: false, source);

    public static string? EmitCollectionCountBinding(ObservedPath observed, ITypeSymbol rootType,
        string? elementName, WpfAuthoredLocation location, BindingContext context, bool templateParent = false,
        string? dataContextSource = null)
    {
        var path = observed.Properties;
        var count = path[path.Count - 1];
        if (count.Name != "Count" || count.Type.SpecialType != SpecialType.System_Int32)
            return null;

        var receiver = UnwrapNullable(path.Count == 1 ? rootType : path[path.Count - 2].Type);
        var notifying = context.Compilation.GetTypeByMetadataName("System.Collections.Specialized.INotifyCollectionChanged");
        if (receiver is not INamedTypeSymbol type || !IsCollection(type) && !type.AllInterfaces.Any(IsCollection))
            return null;

        var signal = CollectionCountSignalEmitter.HelperName;
        var parameters = path.Take(path.Count - 1).Select(property => EmitProperty(property, location, context)).Concat(new[]
        {
            PropertyDescriptorEmitter.EmitAccessor("object", signal, "\"__WXSG_CollectionCountSignal\"", signal + ".For",
                shared: context.SharedDescriptors),
            PropertyDescriptorEmitter.EmitAccessor(signal, "long", "nameof(" + signal + ".Version)", "__source => __source.Version",
                shared: context.SharedDescriptors)
        });
        return EmitBinding(parameters, elementName, templateParent, dataContextSource);

        bool IsCollection(INamedTypeSymbol candidate) =>
            candidate.SpecialType == SpecialType.System_Collections_IEnumerable ||
            SymbolEqualityComparer.Default.Equals(candidate, notifying);
    }

    internal static IFieldSymbol? FindDependencyProperty(IPropertySymbol property)
    {
        var dependencyProperty = property.ContainingType.GetMembers(property.Name + "Property").OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.IsStatic && field.DeclaredAccessibility == Accessibility.Public &&
                field.Type.ToDisplayString() == "System.Windows.DependencyProperty");
        return dependencyProperty is not null && IsDependencyObject(property.ContainingType) ? dependencyProperty : null;
    }

    private static string EmitProperty(IPropertySymbol property, WpfAuthoredLocation location, BindingContext context)
    {
        if (FindDependencyProperty(property) is { } dependencyProperty)
            return dependencyProperty.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".@" + dependencyProperty.Name;
        var changed = TypeMemberFinder.FindEvent(property.ContainingType, property.Name + "Changed");
        var changeEvent = changed is { IsStatic: false, DeclaredAccessibility: Accessibility.Public } &&
            changed.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() == "System.EventHandler" &&
            changed.AddMethod?.DeclaredAccessibility == Accessibility.Public && changed.RemoveMethod?.DeclaredAccessibility == Accessibility.Public
            ? changed : null;
        return PropertyDescriptorEmitter.EmitAccessor(property.ContainingType, property.Type,
            CodeGenUtilities.EscapeStringLiteral(property.Name), "__source => __source.@" + property.Name,
            location: location, changeEvent: changeEvent, shared: context.SharedDescriptors);
    }

    private static string EmitBinding(IEnumerable<string> parameters, string? elementName, bool templateParent, string? dataContextSource)
    {
        if (dataContextSource is not null)
            parameters = new[] { "global::System.Windows.FrameworkElement.DataContextProperty" }.Concat(parameters);
        var descriptors = parameters.ToArray();
        var format = string.Join(".", descriptors.Select((_, index) => "(" + index + ")"));
        var source = dataContextSource is not null ? dataContextSource + ", " : templateParent ? TemplateParentSource + ", " :
            elementName is not null ? "ElementName = " + CodeGenUtilities.EscapeStringLiteral(elementName) + ", " : "";
        return "new global::System.Windows.Data.Binding { " + source +
            "Path = new global::System.Windows.PropertyPath(" +
            CodeGenUtilities.EscapeStringLiteral(format) + ", " + string.Join(", ", descriptors) + ") }";
    }
}
