using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.ExpressionSemantics;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>
/// Lower typed, one-way expressions over DataContext properties
/// to WPF MultiBinding. WPF owns notification subscriptions and DataContext changes.
/// </summary>
internal static class WpfExpressionBinding
{
    public static bool TryBind(XamlPropertyAssignment assignment, ITypeSymbol targetType, BindingContext context, out string expression)
    {
        expression = string.Empty;
        var options = WpfExpressionOptions.Parse(assignment.Value, context);
        string code;
        bool explicitExpression;
        if (options is not null)
        {
            var failure = context.Compilation.Language != LanguageNames.CSharp ||
                !context.Document.IsClassBacked && context.NativeTemplateFactoryOwner is null
                ? "Explicit expressions require a C# binding factory."
                : !context.CSharpExpressionsEnabled ? "Reactive expressions are disabled for this project." : options.Error;
            if (failure is not null)
            {
                Report(context, assignment, failure);
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            code = CSharpExpressionTextSemantics.NormalizeExpressionCode(options.Code);
            explicitExpression = true;
        }
        else if (!TryGetExpressionCode(assignment.Value, context, out code, out explicitExpression)) return false;
        if (context.NativeTemplateFactoryOwner is not null && !context.CompiledBindingsAllowed)
        {
            Report(context, assignment, "Classless expressions require an explicitly typed DataTemplate body or direct typed Style setter; use Binding in other deferred scopes.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        var parseOptions = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var syntax = SyntaxFactory.ParseExpression(code, options: parseOptions);
        if (context.DataType is null)
        {
            // Keep legacy untyped view expressions on their existing path. A new DataContext
            // or template scope must not silently reuse the parent model for reactive inputs.
            var hasModelReference = syntax.DescendantNodesAndSelf().Any(node => node is IdentifierNameSyntax);
            if (context.MissingTypeReason == MissingDataTypeReason.InvalidDeclaration)
            {
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            if (explicitExpression || context.MissingTypeReason == MissingDataTypeReason.ScopeBoundary && hasModelReference)
            {
                Report(context, assignment, "This scope requires an explicit x:DataType for reactive expressions; " +
                    "use a normal Binding for a dynamic DataContext or a qualified markup extension name.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            return false;
        }
        if (syntax.ContainsDiagnostics)
        {
            if (!explicitExpression && !CSharpExpressionTextSemantics.ContainsImplicitExpressionOperator(code)) return false;
            Report(context, assignment, syntax.GetDiagnostics().First().GetMessage());
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        INamedTypeSymbol? elementType = null;
        if (options?.ElementName is { } elementName)
        {
            elementType = WpfElementExpressionSource.Resolve(elementName, context, out var elementError);
            if (elementError is null && TypeMemberFinder.EnumerateInstanceMemberLookupTypes(context.DataType)
                    .Any(type => !type.GetMembers("Element").IsEmpty))
                elementError = "ElementName reserves the Element operand; the ViewModel already declares a member named Element.";
            if (elementError is not null)
            {
                Report(context, assignment, elementError);
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
        }
        var rewriter = new PropertyRewriter(context.DataType, targetType, context, elementType);
        var rewritten = rewriter.Visit(syntax)!;
        if (rewriter.Error is not null)
        {
            Report(context, assignment, rewriter.Error);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        if (!rewriter.HasModelProperty && !rewriter.HasElementReference)
        {
            if (options is null) return false;
            Report(context, assignment, "An explicit expression must read at least one ViewModel property.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (elementType is not null && !rewriter.HasElementReference)
        {
            Report(context, assignment, "ElementName requires an Element operand in the expression.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (options?.IsVisibility == true)
        {
            if (!SymbolEqualityComparer.Default.Equals(targetType, CanonicalVisibility(context.Compilation)))
            {
                Report(context, assignment, "Visible requires a canonical WPF Visibility target.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            rewritten = SyntaxFactory.ParseExpression("(" + rewritten + ") ? " +
                "global::System.Windows.Visibility.Visible : global::System.Windows.Visibility.Collapsed");
        }

        // Ask Roslyn to validate operators and operand types before emitting a binding.
        var modelName = context.DataType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var validationParameters = "object[] __values, " + modelName + " __context" +
            (elementType is null ? "" : ", " + elementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __element");
        var validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateExpression",
            validationParameters, "(object)(" + rewritten + ")");
        var validationTree = validation.Tree;
        var validationCompilation = validation.Compilation;
        var semanticModel = validation.Model;
        var error = validation.Diagnostics
            .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
        {
            Report(context, assignment, error.GetMessage());
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        var resultSyntax = ((CastExpressionSyntax)validationTree.GetRoot().DescendantNodes()
            .OfType<ArrowExpressionClauseSyntax>().Single().Expression).Expression;
        var resultType = semanticModel.GetTypeInfo(resultSyntax).Type;
        if (options?.IsVisibility == true)
        {
            var conditional = resultSyntax.DescendantNodesAndSelf().OfType<ConditionalExpressionSyntax>().First();
            if (semanticModel.GetTypeInfo(conditional.Condition).Type?.SpecialType != SpecialType.System_Boolean)
            {
                Report(context, assignment, "Visible requires a Boolean expression; coalesce nullable Boolean values explicitly.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            var canonical = CanonicalVisibility(validationCompilation);
            var whenTrue = semanticModel.GetSymbolInfo(conditional.WhenTrue).Symbol as IFieldSymbol;
            var whenFalse = semanticModel.GetSymbolInfo(conditional.WhenFalse).Symbol as IFieldSymbol;
            if (canonical is null || whenTrue?.Name != "Visible" || whenFalse?.Name != "Collapsed" ||
                !SymbolEqualityComparer.Default.Equals(whenTrue.ContainingType, canonical) ||
                !SymbolEqualityComparer.Default.Equals(whenFalse.ContainingType, canonical))
            {
                Report(context, assignment, "Cannot bind Visible to the canonical WPF Visibility values in its generated factory.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
        }
        var convertResult = false;
        if (targetType.SpecialType != SpecialType.System_String)
        {
            if (!WpfValidationTargetTypes.TryMap(targetType, context.Compilation, validationCompilation, out var validationTarget))
            {
                Report(context, assignment, "Cannot validate target type '" + targetType.Name + "' in the expression compilation without changing its identity or shape.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            // A target-typed conditional may have no intrinsic type in the object
            // probe. Validate it against the actual target instead of skipping it.
            convertResult = resultType is null;
            if (resultType is not null)
            {
                var conversion = ((CSharpCompilation)validationCompilation).ClassifyConversion(resultType, validationTarget);
                if (!conversion.IsImplicit)
                {
                    Report(context, assignment, "Result type '" + resultType.Name + "' cannot be assigned to '" + targetType.Name + "'.");
                    expression = "new global::System.Windows.Data.Binding()";
                    return true;
                }
                // MultiBinding does not apply C# value conversions after a converter
                // returns a boxed result. Preserve implicit assignment before boxing.
                convertResult = !conversion.IsIdentity && !conversion.IsReference && !conversion.IsBoxing;
            }
            if (convertResult)
            {
                var conversionSnapshot = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateExpressionResult",
                    validationParameters, rewritten.ToString(),
                    targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                var conversionTree = conversionSnapshot.Tree;
                var conversionCompilation = conversionSnapshot.Compilation;
                var conversionModel = conversionSnapshot.Model;
                var conversionError = conversionSnapshot.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
                var namedTarget = conversionModel.GetTypeInfo(conversionTree.GetRoot().DescendantNodes()
                    .OfType<MethodDeclarationSyntax>().Single().ReturnType).Type;
                if (conversionError is not null ||
                    !WpfValidationTargetTypes.TryMap(targetType, context.Compilation, conversionCompilation, out var convertedTarget) ||
                    !SymbolEqualityComparer.Default.Equals(namedTarget, convertedTarget))
                {
                    Report(context, assignment, conversionError?.GetMessage() ??
                        "Cannot name the expression target type in its generated binding factory without changing its identity.");
                    expression = "new global::System.Windows.Data.Binding()";
                    return true;
                }
            }
        }

        // A same-name enum could otherwise pass the ordinary enum-leaf rule
        // (especially for string targets). Prove each rewritten font access still
        // binds to the canonical property before collecting observation paths.
        if (rewriter.HasFontValues && resultSyntax.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
            .Any(member => member.Expression.ToString().StartsWith("global::", StringComparison.Ordinal) &&
                WpfExpressionFontValues.ProviderName(member.Expression.ToString()) is { } provider &&
                rewriter.UsesFontValueProvider(provider) &&
                !WpfExpressionFontValues.IsValue(semanticModel.GetSymbolInfo(member).Symbol, validationCompilation)))
        {
            Report(context, assignment, "Cannot bind font values to their predefined WPF members; a provider is shadowed or unavailable through global qualification.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (!rewriter.ValidateEnumConstants(resultSyntax, validation))
        {
            Report(context, assignment, "Cannot name an enum constant in its generated binding factory without changing its identity.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (!WpfExpressionPaths.TryCollect(resultSyntax, semanticModel, out var observedPaths, out var pathError))
        {
            Report(context, assignment, pathError!);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        var evaluated = WpfExpressionPaths.RewriteNullableReads(resultSyntax, semanticModel).ToString();
        var evaluate = "__values[0] is " + modelName + " __context ? (object)(" + evaluated +
            ") : global::System.Windows.DependencyProperty.UnsetValue";
        if (convertResult)
            evaluate = "{ if (__values[0] is " + modelName + " __context) { " +
                targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __result = " + evaluated +
                "; return (object)__result; } return global::System.Windows.DependencyProperty.UnsetValue; }";
        var roots = "new global::System.Windows.Data.Binding(\".\")";
        if (elementType is not null)
        {
            var rootBindings = new List<string>();
            var guards = new List<string>();
            if (rewriter.HasModelProperty)
            {
                guards.Add("__values[0] is " + modelName + " __context");
                rootBindings.Add(roots);
            }
            guards.Add("__values[" + rootBindings.Count + "] is " +
                elementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __element");
            rootBindings.Add("new global::System.Windows.Data.Binding { ElementName = " +
                XamlToCSharpGenerator.WPF.Emission.CodeGenUtilities.EscapeStringLiteral(options!.ElementName!) + " }");
            var condition = string.Join(" && ", guards);
            evaluate = condition + " ? (object)(" + evaluated + ") : global::System.Windows.DependencyProperty.UnsetValue";
            if (convertResult)
                evaluate = "{ if (" + condition + ") { " + targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                    " __result = " + evaluated + "; return (object)__result; } return global::System.Windows.DependencyProperty.UnsetValue; }";
            roots = string.Join(", ", rootBindings);
        }
        var observers = string.Join(", ", observedPaths.Select(path => WpfExpressionPaths.EmitBinding(path, options?.ElementName)));
        expression = "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            (options?.FallbackExpression is { } fallback ? "FallbackValue = " + fallback + ", " : string.Empty) +
            (options?.StringFormatExpression is { } format ? "StringFormat = " + format + ", " : string.Empty) +
            "Converter = new __WXSG_ExpressionConverter(__values => " + evaluate + ", true" +
            (options?.HasNonEmptyStringFormat == true ? ", true" : "") + "), " +
            "Bindings = { " + roots + (observers.Length == 0 ? "" : ", " + observers) + " } }";
        return true;
    }

    private static ITypeSymbol? CanonicalVisibility(Compilation compilation) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", compilation, out var owner) && owner is not null
            ? owner.GetMembers("Visibility").OfType<IPropertySymbol>().SingleOrDefault()?.Type
            : null;

    private static void Report(BindingContext context, XamlPropertyAssignment assignment, string message)
        => Report(context, assignment.Line, assignment.Column, message);

    internal static void Report(BindingContext context, int line, int column, string message)
        => context.Diagnostics.Add(new DiagnosticInfo("WXSG0201", "Reactive expression: " + message,
            context.Document.FilePath, line, column, true));

    internal static bool IsCandidate(XamlPropertyAssignment assignment, BindingContext context) =>
        WpfExpressionOptions.IsMarker(assignment.Value, context) ||
        TryGetExpressionCode(assignment.Value, context, out _, out _);

    private static bool TryGetExpressionCode(string value, BindingContext context, out string code, out bool explicitExpression)
    {
        code = string.Empty;
        explicitExpression = false;
        var raw = value.Trim();
        if (!context.CSharpExpressionsEnabled ||
            !raw.StartsWith("{", StringComparison.Ordinal) || !raw.EndsWith("}", StringComparison.Ordinal) ||
            raw.StartsWith("{}", StringComparison.Ordinal) || raw.StartsWith("{cs:", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("{csharp:", StringComparison.OrdinalIgnoreCase))
            return false;

        code = raw.Substring(1, raw.Length - 2).Trim();
        explicitExpression = code.StartsWith("=", StringComparison.Ordinal);
        var markupParser = new MarkupExpressionParser();
        if (!explicitExpression && markupParser.TryParseMarkupExtension(raw, out var markup))
        {
            if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Unknown ||
                WpfMarkupExtensionSemantics.IsQualifiedName(markup.Name) || WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context).Found)
                return false;
        }
        if (explicitExpression) code = code.Substring(1).Trim();
        else if (!context.ImplicitCSharpExpressionsEnabled) return false;
        code = CSharpExpressionTextSemantics.NormalizeExpressionCode(code);
        return true;
    }

    private sealed class PropertyRewriter : CSharpSyntaxRewriter
    {
        private readonly INamedTypeSymbol dataType;
        private readonly ITypeSymbol targetType;
        private readonly BindingContext context;
        private readonly Compilation compilation;
        private readonly INamedTypeSymbol? elementType;
        private HashSet<string>? fontValueProviders;
        private Dictionary<string, IFieldSymbol>? enumConstants;
        public PropertyRewriter(INamedTypeSymbol dataType, ITypeSymbol targetType, BindingContext context, INamedTypeSymbol? elementType)
        {
            this.dataType = dataType;
            this.targetType = targetType;
            this.context = context;
            compilation = context.Compilation;
            this.elementType = elementType;
        }
        public bool HasModelProperty { get; private set; }
        public bool HasElementReference { get; private set; }
        public bool HasFontValues => fontValueProviders is not null;
        public bool UsesFontValueProvider(string provider) => fontValueProviders?.Contains(provider) == true;
        public string? Error { get; private set; }

        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            if (node is not null && WpfExpressionPaths.GetUnsupportedRead(node) is { } unsupportedRead)
            {
                Error ??= unsupportedRead;
                return node;
            }

            // The keyword denotes the built-in type even when a model member is
            // named @string. Empty is the same constant as an empty string literal.
            if (node is MemberAccessExpressionSyntax
                { Expression: PredefinedTypeSyntax type, Name: IdentifierNameSyntax name } empty &&
                type.Keyword.IsKind(SyntaxKind.StringKeyword) && name.Identifier.ValueText == "Empty")
                return SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression,
                    SyntaxFactory.Literal(string.Empty)).WithTriviaFrom(empty);
            if (node is MemberAccessExpressionSyntax member &&
                (TryRewriteTargetEnum(member, out var constant) || TryRewriteFontValue(member, out constant) ||
                 TryRewriteEnum(member, out constant)))
                return constant;
            if (node is InvocationExpressionSyntax or
                AssignmentExpressionSyntax or AnonymousFunctionExpressionSyntax or AwaitExpressionSyntax or
                ObjectCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax or ThisExpressionSyntax or
                PostfixUnaryExpressionSyntax || node is PrefixUnaryExpressionSyntax prefix &&
                (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression)))
            {
                Error ??= "Expressions support one-way operators, enum constants, predefined font values, interpolation and readable property chains; " +
                    "calls, object creation, mutations, and two-way expressions are not supported.";
                return node;
            }
            return base.Visit(node);
        }

        private bool TryRewriteTargetEnum(MemberAccessExpressionSyntax member, out ExpressionSyntax constant)
        {
            constant = member;
            if (targetType.TypeKind != TypeKind.Enum || member.Name is not IdentifierNameSyntax ||
                member.Expression is PredefinedTypeSyntax || IsModelRoot(member.Expression)) return false;
            var qualifier = member.Expression.ToString();
            var fullTypeName = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var simpleTypeName = targetType.Name;
            if (qualifier != simpleTypeName && qualifier != targetType.ToDisplayString() && qualifier != fullTypeName)
                return false;
            var name = member.Name.Identifier.ValueText;
            var field = targetType.GetMembers(name).OfType<IFieldSymbol>()
                .FirstOrDefault(candidate => candidate.IsConst && candidate.HasConstantValue);
            if (field is null)
            {
                Error ??= "'" + name + "' is not an enum member of " + targetType.Name + ".";
                return true;
            }
            constant = EnumConstant(field, member);
            return true;
        }

        private bool TryRewriteEnum(MemberAccessExpressionSyntax member, out ExpressionSyntax constant)
        {
            constant = member;
            if (member.Name is not IdentifierNameSyntax || member.Expression is PredefinedTypeSyntax ||
                IsModelRoot(member.Expression)) return false;

            // Resolve in the actual factory owner. The model's namespace and its
            // file-local usings are not implicit imports into generated code.
            var probe = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateEnumConstant",
                "", "(object)(" + member + ")");
            if (probe.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) return false;
            var candidate = probe.Tree.GetRoot().DescendantNodes().OfType<ArrowExpressionClauseSyntax>().Single().Expression;
            var access = ((ParenthesizedExpressionSyntax)((CastExpressionSyntax)candidate).Expression).Expression;
            if (probe.Model.GetSymbolInfo(access).Symbol is not IFieldSymbol
                { IsConst: true, HasConstantValue: true, ContainingType.TypeKind: TypeKind.Enum } field ||
                !WpfValidationTargetTypes.TryMap(field.ContainingType, probe.Compilation, compilation, out var originalType))
                return false;
            var originalField = originalType.GetMembers(field.Name).OfType<IFieldSymbol>()
                .SingleOrDefault(value => value.IsConst && value.HasConstantValue);
            if (originalField is null) return false;
            constant = EnumConstant(originalField, member);
            return true;
        }

        private ExpressionSyntax EnumConstant(IFieldSymbol field, MemberAccessExpressionSyntax member)
        {
            var name = field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".@" + field.Name;
            enumConstants ??= new Dictionary<string, IFieldSymbol>(StringComparer.Ordinal);
            if (enumConstants.TryGetValue(name, out var previous) &&
                !SymbolEqualityComparer.Default.Equals(previous, field))
                Error ??= "Enum constants with different identities cannot share a generated qualified name.";
            enumConstants[name] = field;
            return SyntaxFactory.ParseExpression(name).WithTriviaFrom(member);
        }

        public bool ValidateEnumConstants(SyntaxNode expression, WpfBindingValidationContext.Snapshot validation)
        {
            if (enumConstants is null) return true;
            var accesses = expression.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().ToArray();
            foreach (var entry in enumConstants)
            {
                if (!WpfValidationTargetTypes.TryMap(entry.Value.ContainingType, compilation, validation.Compilation, out var type))
                    return false;
                var matches = accesses.Where(access => access.ToString() == entry.Key).ToArray();
                if (matches.Length == 0 || matches.Any(access =>
                    validation.Model.GetSymbolInfo(access).Symbol is not IFieldSymbol
                        { IsConst: true, HasConstantValue: true } field ||
                    field.Name != entry.Value.Name || !SymbolEqualityComparer.Default.Equals(field.ContainingType, type)))
                    return false;
            }
            return true;
        }

        private bool IsModelRoot(ExpressionSyntax expression)
        {
            while (expression is MemberAccessExpressionSyntax member) expression = member.Expression;
            var root = expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                AliasQualifiedNameSyntax alias when alias.Alias.Identifier.ValueText != "global" => alias.Alias.Identifier.ValueText,
                _ => null
            };
            return root is not null && (elementType is not null && root == "Element" ||
                TypeMemberFinder.EnumerateInstanceMemberLookupTypes(dataType)
                    .Any(type => !type.GetMembers(root).IsDefaultOrEmpty));
        }

        private bool TryRewriteFontValue(MemberAccessExpressionSyntax member, out ExpressionSyntax value)
        {
            value = member;
            if (member.Name is not IdentifierNameSyntax || IsModelRoot(member.Expression)) return false;
            var qualifier = member.Expression.ToString();
            var provider = WpfExpressionFontValues.ProviderName(qualifier);
            if (provider is null) return false;
            var name = member.Name.Identifier.ValueText;
            var property = WpfExpressionFontValues.ResolveMember(compilation, provider, name);
            if (property is null)
            {
                Error ??= "'" + name + "' is not a predefined WPF " + provider + " value.";
                return true;
            }
            (fontValueProviders ??= new HashSet<string>(StringComparer.Ordinal)).Add(provider);
            value = SyntaxFactory.ParseExpression(property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                ".@" + property.Name).WithTriviaFrom(member);
            return true;
        }

        // Roslyn visits a tuple argument's label and its value separately.
        // Only the value can read the model or contribute dependencies.
        public override SyntaxNode VisitNameColon(NameColonSyntax node) => node;

        public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (node.Parent is MemberAccessExpressionSyntax member && member.Name == node ||
                node.Parent is MemberBindingExpressionSyntax) return node;
            if (elementType is not null && node.Identifier.ValueText == "Element")
            {
                HasElementReference = true;
                return SyntaxFactory.IdentifierName("__element").WithTriviaFrom(node);
            }
            var property = TypeMemberFinder.FindProperty(dataType, node.Identifier.ValueText);
            if (property is null || property.IsStatic || property.IsIndexer ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public)
            {
                Error ??= "'" + node.Identifier.ValueText + "' is not a public readable property on " + dataType.Name + ".";
                return node;
            }
            HasModelProperty = true;
            return SyntaxFactory.ParseExpression("__context.@" + property.Name).WithTriviaFrom(node);
        }
    }
}
