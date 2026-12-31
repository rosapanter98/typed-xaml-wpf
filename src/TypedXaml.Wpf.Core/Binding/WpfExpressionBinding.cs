using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.ExpressionSemantics;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>
/// Lower typed, one-way expressions over DataContext properties
/// to WPF MultiBinding. WPF owns notification subscriptions and DataContext changes.
/// </summary>
internal static class WpfExpressionBinding
{
    internal static bool TryBindTemplateParent(XamlPropertyAssignment assignment, ITypeSymbol targetType, BindingContext context,
        INamedTypeSymbol templateParentType, out string expression, INamedTypeSymbol? targetOwner = null, string? targetProperty = null) =>
        TryBind(assignment, targetType, context, out expression, targetOwner, targetProperty, templateParentType: templateParentType);

    internal static bool TryReadCondition(string value, out string code, bool requireShorthand = false)
    {
        code = value.Trim();
        if (code.StartsWith("{", StringComparison.Ordinal))
        {
            if (!MarkupExpressionEnvelopeSemantics.TryExtractInnerContent(code, out var inner) ||
                !inner.StartsWith("=", StringComparison.Ordinal)) return false;
            code = inner.Substring(1).Trim();
        }
        else if (requireShorthand) return false;
        return code.Length != 0;
    }

    internal static bool TryBindDeclarativeTrigger(XamlPropertyAssignment assignment, BindingContext context,
        string code, out string expression) =>
        TryBind(assignment, context.Compilation.GetSpecialType(SpecialType.System_Boolean), context.WithoutElementNames(),
            out expression, declarativeTriggerCode: code);

    internal sealed class CommandGuard(INamedTypeSymbol? parent, string? dataContextSource)
    {
        internal INamedTypeSymbol? Parent { get; } = parent;
        internal string? DataContextSource { get; } = dataContextSource;
        internal IReadOnlyList<string>? Observers { get; set; }
    }

    internal static bool TryBindCommandGuard(XamlPropertyAssignment assignment, BindingContext context,
        string code, INamedTypeSymbol? parent, string? dataContextSource, out IReadOnlyList<string> observers)
    {
        var guard = new CommandGuard(parent, dataContextSource);
        TryBind(assignment, context.Compilation.GetSpecialType(SpecialType.System_Boolean), context.WithoutElementNames(),
            out _, declarativeTriggerCode: code, commandGuard: guard);
        observers = guard.Observers ?? Array.Empty<string>();
        return guard.Observers is not null;
    }

    internal sealed class DirectExpressionCapture
    {
        internal bool ActiveBranches { get; init; }
        internal bool ProfileBranches { get; init; }
        internal string? ProfilePredicate { get; set; }
        internal WpfDirectExpressionBranches? Branches { get; set; }
        internal WpfDirectExpressionBranches? MeasuredBranches { get; set; }
        internal WpfDirectExpressionBranches? PreservedBranches { get; set; }
        internal string? ExpressionCode { get; set; }
        internal ITypeSymbol? ResultType { get; set; }
        internal ImmutableArray<string> ObservedRootProperties { get; set; } = ImmutableArray<string>.Empty;
        internal List<WpfExpressionPaths.ObservedPath>? NotificationPaths { get; set; }
        internal bool UsesCulture { get; set; }
        internal bool FollowsLanguage { get; set; }
        internal string? FallbackReason { get; private set; }

        internal bool UseWpf(string reason)
        {
            FallbackReason = reason;
            return false;
        }
    }

    internal static bool TryAnalyzeForDirectBinding(XamlPropertyAssignment assignment, ITypeSymbol targetType,
        BindingContext context, bool activeBranches, bool profileBranches, out DirectExpressionCapture capture,
        string? conditionCode = null)
    {
        var savedDiagnostics = context.Diagnostics.Count;
        capture = new DirectExpressionCapture { ActiveBranches = activeBranches, ProfileBranches = profileBranches };
        TryBind(assignment, targetType, context, out _, directCapture: capture, declarativeTriggerCode: conditionCode);
        if (context.Diagnostics.Count > savedDiagnostics)
        {
            while (context.Diagnostics.Count > savedDiagnostics)
                context.Diagnostics.RemoveAt(context.Diagnostics.Count - 1);
            return false;
        }
        return capture.ExpressionCode is not null && !capture.ObservedRootProperties.IsDefaultOrEmpty;
    }

    public static bool TryBind(XamlPropertyAssignment assignment, ITypeSymbol targetType, BindingContext context, out string expression,
        INamedTypeSymbol? targetOwner = null, string? targetProperty = null, ITypeSymbol? provenTargetType = null,
        Action<WpfCompiledBinding.BoundValueType>? captureBoxedResult = null, XamlPropertyAssignment? eventGuard = null,
        INamedTypeSymbol? templateParentType = null, string? declarativeTriggerCode = null,
        CommandGuard? commandGuard = null, DirectExpressionCapture? directCapture = null)
    {
        var commandParent = commandGuard?.Parent;
        expression = string.Empty;
        var templateParent = templateParentType is not null;
        var declarativeTrigger = declarativeTriggerCode is not null;
        var guard = eventGuard is not null || declarativeTrigger;
        var options = declarativeTrigger ? null : templateParent
            ? WpfExpressionOptions.ParseTemplateParent(assignment.Value, context)
            : WpfExpressionOptions.Parse(assignment.Value, context);
        if (templateParentType is not null)
        {
            if (options is null) return false;
            context = context.WithDataType(templateParentType).WithoutElementNames();
        }
        ITypeSymbol? literalTargetType = null;
        string code;
        bool explicitExpression;
        if (declarativeTrigger || options is not null)
        {
            var failure = context.Compilation.Language != LanguageNames.CSharp ||
                !context.Document.IsClassBacked && context.NativeTemplateFactoryOwner is null
                ? "Explicit expressions require a C# binding factory."
                : !context.CSharpExpressionsEnabled ? "Reactive expressions are disabled for this project." : options?.Error;
            if (failure is null && options is not null &&
                (options.Fallback is not null || options.TargetNullValue is not null))
            {
                literalTargetType = provenTargetType ?? (targetOwner is not null && targetProperty is not null
                    ? WpfBindingLiteral.ResolveTargetType(targetOwner, targetProperty, context) : null);
                failure = options.Fallback?.Validate("FallbackValue", literalTargetType, context.Compilation) ??
                    options.TargetNullValue?.Validate("TargetNullValue", literalTargetType, context.Compilation);
            }
            if (failure is not null)
            {
                Report(context, assignment, failure);
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            code = WpfExpressionText.Normalize(declarativeTriggerCode ?? options!.Code, context);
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
        // These two path helpers return before ordinary expression completion.
        if (options is { ObservesTask: true } or { ReadsValidationError: true } &&
            context.NativePathQuery?.ProbeMember is { } pathProbe && context.DataType is not null &&
            WpfCompiledBinding.TryParsePath(code, out var pathMembers) &&
            (options.ObservesTask || pathMembers.Length == 1) && pathMembers[pathMembers.Length - 1] == pathProbe)
        {
            WpfBindingMemberCompletion.CollectExpressionMembers(SyntaxFactory.ParseExpression(code, options: parseOptions), context);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        if (options is { ObservesTask: true })
        {
            if (directCapture is not null)
                return directCapture.UseWpf("WPF tracks changes to the task status and result.");
            var failure = WpfAsyncBinding.Bind(options, targetType, context, assignment, out expression, captureBoxedResult);
            if (failure is not null) Report(context, assignment, failure);
            return true;
        }

        var syntax = SyntaxFactory.ParseExpression(code, options: parseOptions);
        if (options is not null && (options.ReadsValidationError ||
            (options.VisibilityWhenFalse is not null || options.NegatesBoolean) &&
            syntax is InvocationExpressionSyntax { Expression: IdentifierNameSyntax name } &&
            name.Identifier.ValueText == "HasError"))
        {
            if (directCapture is not null)
                return directCapture.UseWpf("WPF observes validation errors for this expression.");
            var failure = BindValidationError(options, targetType, context, assignment, syntax, out expression);
            if (failure is not null) Report(context, assignment, failure);
            return true;
        }

        var classBackedNative = context.Document.IsClassBacked && context.NativeBindingArguments is not null;
        if (options is { AncestorType: not null } or { AncestorDataType: not null })
        {
            if (directCapture is not null)
                return directCapture.UseWpf("WPF locates the ancestor and tracks its data context.");
            var failure = BindAncestorVisibility(options, targetType, context, assignment, classBackedNative, out expression);
            if (failure is not null) Report(context, assignment, failure);
            return true;
        }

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
                Report(context, assignment, declarativeTrigger
                    ? "A condition requires a declared DataContext type."
                    : "This scope requires an explicit x:DataType for reactive expressions; " +
                      "use a normal Binding for a dynamic DataContext or a qualified markup extension name.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            return false;
        }
        // Conditions on a template or deferred host read the same model properties as
        // a display expression. Commands and event guards can bind a different source.
        if (context.NativePathQuery?.ProbeMember is { } probe && explicitExpression &&
            options?.ElementName is null && eventGuard is null && commandGuard is null && code.IndexOf(probe, StringComparison.Ordinal) >= 0)
        {
            WpfBindingMemberCompletion.CollectExpressionMembers(syntax, context);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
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
            elementType = WpfElementSource.Resolve(elementName, context, out var elementError);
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
        var rewriter = new PropertyRewriter(context.DataType, targetType, context,
            elementType is null ? null : new ElementInput(options!.ElementName!, elementType, "__element"),
            explicitExpression && context.NativeElementNamesAllowed, parentCall: commandParent is not null);
        // Track authored identifiers only for editor/rename queries. Rewriting qualifies model
        // properties and can replace other names (enum constants, element inputs) entirely.
        var recordProperty = context.NativePathQuery?.RecordExpressionProperty;
        var identifiers = recordProperty is null ? null :
            syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().ToArray();
        var rewritten = rewriter.Rewrite(identifiers is null ? syntax : syntax.TrackNodes(identifiers));
        var sourceExpression = rewritten;
        if (rewriter.Error is not null)
        {
            var diagnostic = Report(context, assignment.Line, assignment.Column, rewriter.Error);
            if (context.RecordAttributeValueSpan is { } record && rewriter.MissingModelMember is { } member &&
                FindMemberInMarkup(assignment.Value, code, member, context, templateParent, declarativeTrigger) is { } span)
                record(diagnostic, assignment, span);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        if (!guard && !rewriter.HasModelProperty && rewriter.Elements.Count == 0)
        {
            if (options is null) return false;
            Report(context, assignment, templateParent
                ? "A TemplateBind expression must read at least one templated-parent property."
                : "An explicit expression must read at least one ViewModel property.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (elementType is not null && !rewriter.UsesExplicitElement)
        {
            Report(context, assignment, "ElementName requires an Element operand in the expression.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        var visibilityWhenFalse = options?.VisibilityWhenFalse;
        if (visibilityWhenFalse is not null)
        {
            if (!SymbolEqualityComparer.Default.Equals(targetType, WpfVisibilityBinding.ResolveType(context.Compilation)))
            {
                Report(context, assignment, "Visible requires a canonical WPF Visibility target.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            rewritten = SyntaxFactory.ParseExpression("(" + rewritten + ") ? " +
                "global::System.Windows.Visibility.Visible : global::System.Windows.Visibility." + visibilityWhenFalse);
        }
        else if (options?.NegatesBoolean == true)
            rewritten = SyntaxFactory.PrefixUnaryExpression(SyntaxKind.LogicalNotExpression,
                SyntaxFactory.ParenthesizedExpression((ExpressionSyntax)rewritten));

        // Ask Roslyn to validate operators and operand types before emitting a binding.
        var modelName = context.DataType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var validationParameters = "object[] __values, " + modelName + " __context" +
            (commandParent is null ? "" : ", " + commandParent.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __parent") +
            string.Concat(rewriter.Elements.Select(element =>
                ", " + element.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " " + element.Variable));
        var validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateExpression",
            validationParameters, "(object)(" + rewritten + ")");
        var validationTree = validation.Tree;
        var validationCompilation = validation.Compilation;
        var semanticModel = validation.Model;
        var useSwitchFallback = options?.Fallback is not null;
        var error = validation.Diagnostics.FirstOrDefault(IsEvaluationError);
        if (error is not null)
        {
            Report(context, assignment, error.GetMessage());
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        var resultSyntax = ((CastExpressionSyntax)validationTree.GetRoot().DescendantNodes()
            .OfType<ArrowExpressionClauseSyntax>().Single().Expression).Expression;
        var resultType = semanticModel.GetTypeInfo(resultSyntax).Type;
        if (declarativeTrigger && resultType?.SpecialType != SpecialType.System_Boolean)
        {
            Report(context, assignment, "A condition must evaluate to Boolean.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        if (visibilityWhenFalse is not null)
        {
            var conditional = resultSyntax.DescendantNodesAndSelf().OfType<ConditionalExpressionSyntax>().First();
            if (semanticModel.GetTypeInfo(conditional.Condition).Type?.SpecialType != SpecialType.System_Boolean)
            {
                Report(context, assignment, "Visible requires a Boolean expression; coalesce nullable Boolean values explicitly.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
            var canonical = WpfVisibilityBinding.ResolveType(validationCompilation);
            var whenTrue = semanticModel.GetSymbolInfo(conditional.WhenTrue).Symbol as IFieldSymbol;
            var whenFalse = semanticModel.GetSymbolInfo(conditional.WhenFalse).Symbol as IFieldSymbol;
            if (canonical is null || whenTrue?.Name != "Visible" || whenFalse?.Name != visibilityWhenFalse ||
                !SymbolEqualityComparer.Default.Equals(whenTrue.ContainingType, canonical) ||
                !SymbolEqualityComparer.Default.Equals(whenFalse.ContainingType, canonical))
            {
                Report(context, assignment, "Cannot bind Visible to the canonical WPF Visibility values in its generated factory.");
                expression = "new global::System.Windows.Data.Binding()";
                return true;
            }
        }
        else if (options?.NegatesBoolean == true)
        {
            var negation = resultSyntax.DescendantNodesAndSelf().OfType<PrefixUnaryExpressionSyntax>().First();
            if (semanticModel.GetTypeInfo(negation.Operand).Type?.SpecialType != SpecialType.System_Boolean)
            {
                Report(context, assignment, "Not requires a Boolean expression; coalesce nullable Boolean values explicitly.");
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
                // Nullable<T> boxes as T or null. WPF applies TargetNullValue before
                // checking the boxed result against the dependency property's type.
                var preservesNullableResult = options?.TargetNullValue is WpfBindingLiteral { Value: not null } &&
                    SymbolEqualityComparer.Default.Equals(literalTargetType, targetType) &&
                    resultType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                    SymbolEqualityComparer.Default.Equals(nullable.TypeArguments[0], validationTarget);
                if (!conversion.IsImplicit && !preservesNullableResult)
                {
                    Report(context, assignment, "Result type '" + resultType.Name + "' cannot be assigned to '" + targetType.Name + "'.");
                    expression = "new global::System.Windows.Data.Binding()";
                    return true;
                }
                // MultiBinding does not apply C# value conversions after a converter
                // returns a boxed result. Preserve implicit assignment before boxing.
                convertResult = !preservesNullableResult && !conversion.IsIdentity && !conversion.IsReference && !conversion.IsBoxing;
            }
            if (convertResult)
            {
                var conversionSnapshot = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateExpressionResult",
                    validationParameters, rewritten.ToString(),
                    targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                var conversionTree = conversionSnapshot.Tree;
                var conversionCompilation = conversionSnapshot.Compilation;
                var conversionModel = conversionSnapshot.Model;
                var conversionError = conversionSnapshot.Diagnostics.FirstOrDefault(IsEvaluationError);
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
        // (especially for string targets). Prove each rewritten static value still
        // binds to the canonical property before collecting observation paths.
        if (rewriter.HasKnownValues && resultSyntax.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
            .Any(member => member.Expression.ToString().StartsWith("global::", StringComparison.Ordinal) &&
                WpfExpressionKnownValues.ProviderName(member.Expression.ToString()) is { } provider &&
                rewriter.UsesKnownValueProvider(provider) &&
                !WpfExpressionKnownValues.IsValue(semanticModel.GetSymbolInfo(member).Symbol, validationCompilation)))
        {
            Report(context, assignment, "Cannot resolve a predefined WPF value; a provider is shadowed or unavailable through global qualification.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        if (!rewriter.ValidateEnumConstants(resultSyntax, validation))
        {
            Report(context, assignment, "Cannot name an enum constant in its generated binding factory without changing its identity.");
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }

        var extraRoots = commandParent is not null ? new[] { "__parent" } :
            rewriter.Elements.Count == 0 ? null : rewriter.Elements.Select(element => element.Variable).ToArray();
        if (!WpfExpressionPaths.TryCollect(resultSyntax, semanticModel, rewriter.IsLocalizedFormat,
                out var observedPaths, out var pathError, extraRoots))
        {
            Report(context, assignment, pathError!);
            expression = "new global::System.Windows.Data.Binding()";
            return true;
        }
        if (recordProperty is not null && identifiers is not null && assignment.Condition is null)
        {
            var callGuard = (eventGuard is not null || commandGuard is not null) &&
                context.NativePathQuery?.RecordMissingNotification is not null;
            var authoredSource = callGuard ? eventGuard ?? assignment : assignment;
            foreach (var (member, property) in BoundSourceProperties(identifiers, sourceExpression, resultSyntax, semanticModel, options))
            {
                if (FindMemberInMarkup(authoredSource.Value, code, member, context, templateParent, declarativeTrigger,
                        searchLaterOccurrences: true, callGuard: callGuard) is { } span)
                    recordProperty(authoredSource, span, property);
            }
        }

        if (directCapture is not null)
        {
            if (options?.ElementName is not null || rewriter.Elements.Count > 0)
                return directCapture.UseWpf("WPF resolves the named element used by this expression.");
            if (options?.Fallback is not null)
                return directCapture.UseWpf("WPF applies FallbackValue when this expression cannot produce a value.");
            if (options?.TargetNullValue is not null)
                return directCapture.UseWpf("WPF applies TargetNullValue when this expression returns null.");
            if (options?.StringFormatExpression is not null)
                return directCapture.UseWpf("WPF applies StringFormat to the result of this expression.");
            if (commandParent is not null || observedPaths.Count == 0)
                return directCapture.UseWpf("Direct expressions require a property on the current data context.");
            var inpcSymbol = context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
            var notifies = inpcSymbol is not null && (
                SymbolEqualityComparer.Default.Equals(context.DataType, inpcSymbol) ||
                context.DataType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inpcSymbol)));
            var trackBranches = directCapture.ActiveBranches || directCapture.ProfileBranches;
            foreach (var node in resultSyntax.DescendantNodesAndSelf())
            {
                // A Boolean temporary or tracking call loses C#'s non-null proof
                // for casts in an arm or around the whole decision (CS8629, CS8605).
                // Keep those expressions direct and observe all of their inputs.
                if (trackBranches && node is CastExpressionSyntax cast &&
                    semanticModel.GetTypeInfo(cast.Expression).Type is { IsReferenceType: true } or
                        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
                    trackBranches = false;
                if (node is MemberAccessExpressionSyntax ma &&
                    semanticModel.GetSymbolInfo(ma).Symbol is IPropertySymbol { Name: "Value", ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
                    return directCapture.UseWpf("WPF handles a missing nullable value when the expression reads Nullable<T>.Value.");
                if (node is InvocationExpressionSyntax inv &&
                    semanticModel.GetSymbolInfo(inv).Symbol is IMethodSymbol { Name: "Format", ContainingType.SpecialType: SpecialType.System_String })
                    return directCapture.UseWpf("The WPF expression converter preserves the culture and arguments passed to string.Format.");
            }
            var rootProps = ImmutableArray.CreateBuilder<string>(observedPaths.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in observedPaths)
            {
                if (path.Root != "__context" || path.Properties.Count != 1)
                    return directCapture.UseWpf("WPF tracks nested properties. Direct expressions read properties on the current data context.");
                // A dependency property signals through WPF even when the model
                // also implements INPC for its ordinary CLR properties.
                if (WpfExpressionPaths.FindDependencyProperty(path.Properties[0]) is not null ||
                    !notifies && WpfCompiledBinding.HasNativeSignal(context.DataType, path.Properties[0], context.Compilation))
                    return directCapture.UseWpf("WPF tracks a dependency property or a property-specific change event in this expression.");
                if (WpfExpressionPaths.EmitCollectionCountBinding(path, context.DataType, null,
                        new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column),
                        context, templateParent, null) is not null)
                    return directCapture.UseWpf("WPF tracks changes to the collection count used by this expression.");
                if (seen.Add(path.Properties[0].Name))
                    rootProps.Add(path.Properties[0].Name);
            }
            if (rootProps.Count == 0)
                return false;
            var coreExpression = resultSyntax is ParenthesizedExpressionSyntax paren ? paren.Expression : resultSyntax;
            var interpolationRewriter = new DirectInterpolationRewriter(
                semanticModel,
                SupportsZeroBoxingInterpolatedStringCreate(context.Compilation),
                parseOptions);
            var directExpression = (ExpressionSyntax)interpolationRewriter.Visit(coreExpression)!;
            if (trackBranches)
            {
                var original = directExpression;
                var branches = WpfDirectExpressionBranches.ExtractNested(coreExpression, semanticModel, ref directExpression,
                    directCapture.ProfileBranches);
                branches ??= WpfDirectExpressionBranches.Extract(coreExpression, semanticModel, ref directExpression,
                    directCapture.ProfileBranches);
                if (branches is not null)
                {
                    // Observing a predicate must never change which notifications
                    // are delivered. Only the separate active-branches opt-in filters.
                    if (branches.HasRoutes)
                    {
                        if (WpfNotificationAnalysis.NeedsAllInputs(context, observedPaths, branches))
                        {
                            if (directCapture.ActiveBranches) directCapture.PreservedBranches = branches;
                        }
                        else if (directCapture.ActiveBranches) directCapture.Branches = branches;
                        else directCapture.MeasuredBranches = branches;
                    }
                    if (directCapture.Branches is null && directCapture.MeasuredBranches is null)
                    {
                        // Keep the profiler decision without emitting nested
                        // state when pruning would lose a notification.
                        if (!directCapture.ProfileBranches) directExpression = original;
                        else if (!branches.Nested) directCapture.ProfilePredicate = branches.Predicate;
                        else
                        {
                            directExpression = original;
                            directCapture.ProfilePredicate = WpfDirectExpressionBranches.Extract(
                                coreExpression, semanticModel, ref directExpression, profile: true)?.Predicate;
                        }
                    }
                }
            }
            directCapture.ExpressionCode = directExpression.ToString();
            directCapture.ResultType = resultType;
            directCapture.ObservedRootProperties = rootProps.ToImmutable();
            if (context.Notifications is not null) directCapture.NotificationPaths = observedPaths;
            directCapture.UsesCulture = interpolationRewriter.UsesCulture;
            directCapture.FollowsLanguage = interpolationRewriter.FollowsLanguage;
            return true;
        }

        context.Notifications?.ObserveExpression(eventGuard ?? assignment, context.DataType, observedPaths);
        var authored = new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column);
        if (classBackedNative &&
            options is { VisibilityWhenFalse: "Collapsed", ElementName: null, StringFormatExpression: null } &&
            syntax is IdentifierNameSyntax &&
            observedPaths.Count == 1 && observedPaths[0] is { Root: "__context", Properties.Count: 1 } observedPath &&
            CanUseSingleVisibilityBinding(context.DataType, context.Compilation))
        {
            var descriptor = WpfCompiledBinding.EmitObservedProperty(context.DataType, observedPath.Properties[0],
                writable: false, authored, context);
            expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
                "Path = new global::System.Windows.PropertyPath(\"(0)\", " + descriptor + "), " +
                WpfVisibilityBinding.ConverterInitializer +
                VisibilityFallback(options) + " }";
            return true;
        }

        var observerBindings = new List<string>();
        foreach (var path in observedPaths)
        {
            var element = rewriter.Elements.FirstOrDefault(candidate => candidate.Variable == path.Root);
            var owner = path.Root == "__parent";
            var source = owner ? WpfExpressionPaths.ItemsOwnerSource : commandGuard?.DataContextSource;
            observerBindings.Add(WpfExpressionPaths.EmitBinding(path, element?.Name, authored, context, templateParent, source));
            var rootType = owner ? commandParent! : element?.Type ?? context.DataType;
            if (WpfExpressionPaths.EmitCollectionCountBinding(path, rootType,
                    element?.Name, authored, context, templateParent, source) is { } collectionBinding)
                observerBindings.Add(collectionBinding);
        }
        if (commandGuard is not null)
        {
            commandGuard.Observers = observerBindings;
            return true;
        }
        var helperPrefix = context.SharedDescriptors?.UseExpressionHelpers() ?? "";
        var evaluate = new StringBuilder().AppendLine("{");
        var rootBindings = new List<string>();
        if (rewriter.HasModelProperty || guard)
        {
            var source = templateParent ? " { " + WpfExpressionPaths.TemplateParentSource + " }" : "";
            AddRoot("new global::System.Windows.Data.Binding(\".\")" + source, modelName, "__context",
                templateParent ? "TemplatedParent" : "DataContext");
        }
        foreach (var element in rewriter.Elements)
            AddRoot("new global::System.Windows.Data.Binding { ElementName = " +
                CodeGenUtilities.EscapeStringLiteral(element.Name) + " }",
                element.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), element.Variable,
                "ElementName '" + element.Name + "'");

        var evaluated = WpfExpressionPaths.RewriteReads(resultSyntax, semanticModel, useSwitchFallback, helperPrefix).ToString();
        evaluate.AppendLine(authored.LineDirective);
        if (convertResult)
            evaluate.Append(targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Append(" __result = ").Append(evaluated).AppendLine("; return (object)__result;");
        else
            evaluate.Append("return (object)(").Append(evaluated).AppendLine(");");
        evaluate.AppendLine("#line default").Append('}');
        var observers = string.Join(", ", observerBindings);
        expression = "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            (guard ? "FallbackValue = false, " :
                options?.Fallback is { } fallback ? "FallbackValue = " + fallback.Expression + ", " : string.Empty) +
            (options?.TargetNullValue is { } targetNull ? "TargetNullValue = " + targetNull.Expression + ", " : string.Empty) +
            (options?.StringFormatExpression is { } format ? "StringFormat = " + format + ", " : string.Empty) +
            "Converter = new " + helperPrefix + "__WXSG_ExpressionConverter(__values => " + evaluate + ", " + authored.TraceLiteral +
            ", " + rootBindings.Count.ToString(CultureInfo.InvariantCulture) +
            (options?.HasNonEmptyStringFormat == true ? ", preserveResult: true" : "") +
            (options?.TargetNullValue is not null ? ", preserveNull: true" : "") + "), " +
            "Bindings = { " + string.Join(", ", rootBindings) + (observers.Length == 0 ? "" : ", " + observers) + " } }";
        // An object target receives the evaluated value directly when no replacement or format intervenes.
        if (captureBoxedResult is not null && targetType.SpecialType == SpecialType.System_Object && !convertResult &&
            resultType is { TypeKind: not (TypeKind.Dynamic or TypeKind.TypeParameter or TypeKind.Error) } &&
            options?.Fallback is null && options?.TargetNullValue is null && options?.StringFormatExpression is null)
            captureBoxedResult(new WpfCompiledBinding.BoundValueType(resultType, (CSharpCompilation)validationCompilation));
        return true;

        // The explicit fallback supplies the missing branch in generated code.
        // A project may promote Roslyn's coverage warnings to errors in the probe.
        bool IsEvaluationError(Diagnostic diagnostic) => diagnostic.Severity == DiagnosticSeverity.Error &&
            !(useSwitchFallback && diagnostic.IsWarningAsError &&
              diagnostic.Id is "CS8509" or "CS8524" or "CS8655" or "CS8846" or "CS8847");

        void AddRoot(string binding, string type, string variable, string sourceName)
        {
            var value = "__values[" + rootBindings.Count.ToString(CultureInfo.InvariantCulture) + "]";
            rootBindings.Add(binding);
            evaluate.Append("if (!(").Append(value).Append(" is ").Append(type).Append(' ').Append(variable)
                .Append(")) return ").Append(helperPrefix).Append("__WXSG_ExpressionConverter.InvalidSource(").Append(value)
                .Append(", ").Append(CodeGenUtilities.EscapeStringLiteral(sourceName))
                .Append(", ").Append(CodeGenUtilities.EscapeStringLiteral(type))
                .Append(", ").Append(authored.TraceLiteral).AppendLine(");");
        }
    }

    private static bool SupportsZeroBoxingInterpolatedStringCreate(Compilation compilation)
    {
        if (compilation.SyntaxTrees.FirstOrDefault()?.Options is CSharpParseOptions { LanguageVersion: var version } &&
            version != LanguageVersion.Default && version < LanguageVersion.CSharp10)
            return false;
        var handlerType = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.DefaultInterpolatedStringHandler");
        var formatProviderType = compilation.GetTypeByMetadataName("System.IFormatProvider");
        if (handlerType is null || formatProviderType is null) return false;
        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        return stringType.GetMembers("Create").OfType<IMethodSymbol>().Any(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.Parameters.Length == 2 &&
            m.Parameters[1].RefKind == RefKind.Ref &&
            SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, formatProviderType) &&
            SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, handlerType));
    }

    private sealed class DirectInterpolationRewriter(
        SemanticModel semanticModel,
        bool useStringCreate,
        CSharpParseOptions? parseOptions) : CSharpSyntaxRewriter
    {
        public bool UsesCulture { get; private set; }
        public bool FollowsLanguage { get; private set; }

        public override SyntaxNode VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node)
        {
            var converted = semanticModel.GetTypeInfo(node).ConvertedType;
            // Preserve conversions that request a FormattableString, IFormattable, or handler;
            // all other target types (string, object, dynamic, IConvertible, etc.) produce a string.
            var convertedName = converted?.ToDisplayString();
            var formatsString = converted is null ||
                (convertedName is not ("System.FormattableString" or "System.IFormattable") &&
                 !converted.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InterpolatedStringHandlerAttribute"));
            var nodeUsesCulture = false;
            var nodeFollowsLanguage = false;
            var hasDynamicHole = false;
            if (formatsString)
            {
                foreach (var interpolation in node.Contents.OfType<InterpolationSyntax>())
                {
                    var type = semanticModel.GetTypeInfo(interpolation.Expression).Type;
                    var unwrapped = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                        ? nullable.TypeArguments[0]
                        : type;
                    if (unwrapped?.TypeKind == TypeKind.Dynamic)
                        hasDynamicHole = true;
                    var hasFormat = interpolation.FormatClause is not null;
                    if (hasFormat && unwrapped?.SpecialType != SpecialType.System_String)
                    {
                        nodeUsesCulture = true;
                        nodeFollowsLanguage = true;
                    }
                    else if (IsLanguageSensitiveType(unwrapped))
                    {
                        nodeUsesCulture = true;
                        nodeFollowsLanguage = true;
                    }
                    else if (unwrapped is null ||
                        unwrapped.SpecialType is not (SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean or
                            SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64) &&
                        unwrapped.TypeKind != TypeKind.Enum)
                    {
                        nodeUsesCulture = true;
                    }
                }
            }

            var visited = (InterpolatedStringExpressionSyntax)base.VisitInterpolatedStringExpression(node)!;
            if (!nodeUsesCulture)
                return visited;

            UsesCulture = true;
            if (nodeFollowsLanguage)
                FollowsLanguage = true;

            var core = visited.WithoutTrivia().ToFullString();
            var wrapped = useStringCreate && !hasDynamicHole
                ? "string.Create(__culture, " + core + ")"
                : "((global::System.FormattableString)" + core + ").ToString(__culture)";
            return SyntaxFactory.ParseExpression(wrapped, options: parseOptions).WithTriviaFrom(node);
        }
    }

    // An interface can hold a boxed decimal even if the interface itself does
    // not inherit IFormattable. Signed integers also use the culture's minus sign.
    internal static bool IsLanguageSensitiveType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind is TypeKind.Dynamic or TypeKind.TypeParameter or TypeKind.Interface) return true;
        if (type.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single or
            SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64 or
            SpecialType.System_DateTime or SpecialType.System_Object)
            return true;
        if (type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
            Name: "DateTimeOffset" or "DateOnly" or "TimeOnly" or "TimeSpan" })
            return true;
        if (type.SpecialType is SpecialType.System_Byte or SpecialType.System_UInt16 or
            SpecialType.System_UInt32 or SpecialType.System_UInt64 or
            SpecialType.System_Boolean or SpecialType.System_String or SpecialType.System_Char ||
            type.TypeKind == TypeKind.Enum)
            return false;
        return type.AllInterfaces.Any(candidate => candidate is
            { Name: "IFormattable" or "IConvertible", Arity: 0, ContainingType: null,
                ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } });
    }

    private static bool CanUseSingleVisibilityBinding(INamedTypeSymbol source, Compilation compilation) =>
        source is { IsSealed: true, TypeKind: TypeKind.Class } &&
        WpfCompiledBinding.IsReadSource(source, requiresNotifications: true, explicitSource: false) &&
        !source.AllInterfaces.Any(type => type.ToDisplayString() == "System.ComponentModel.INotifyDataErrorInfo") &&
        WpfVisibilityBinding.HasConverter(compilation);

    private static string? BindValidationError(WpfExpressionOptions options, ITypeSymbol targetType,
        BindingContext context, XamlPropertyAssignment assignment, ExpressionSyntax syntax, out string expression)
    {
        expression = "new global::System.Windows.Data.Binding()";
        if (options.AncestorType is not null || options.AncestorDataType is not null || options.StringFormatExpression is not null)
            return "Validation expressions cannot use ancestor options or StringFormat.";
        if (options.VisibilityWhenFalse is not null &&
            !SymbolEqualityComparer.Default.Equals(targetType, WpfVisibilityBinding.ResolveType(context.Compilation)))
            return "Visible requires a canonical WPF Visibility target.";
        if (options.NegatesBoolean && targetType.SpecialType != SpecialType.System_Boolean)
            return "Not HasError requires a Boolean target.";
        if (options.ReadsValidationError && targetType.SpecialType is not (SpecialType.System_String or SpecialType.System_Object))
            return "Error requires a text or object target.";

        IdentifierNameSyntax? propertyName;
        if (options.ReadsValidationError)
            propertyName = syntax as IdentifierNameSyntax;
        else if (syntax is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation &&
                 invocation.ArgumentList.Arguments[0] is { NameColon: null } argument &&
                 argument.RefKindKeyword.IsKind(SyntaxKind.None))
            propertyName = argument.Expression as IdentifierNameSyntax;
        else
            propertyName = null;
        if (syntax.ContainsDiagnostics || propertyName is null)
            return options.ReadsValidationError ? "Error requires one property name on the current DataContext." :
                "HasError requires one property name or named WPF element.";

        var name = propertyName.Identifier.ValueText;
        var authored = new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column);
        if (!options.ReadsValidationError)
        {
            // Match ordinary expressions: model members win over implicit element names.
            if (options.ElementName is not null && name != "Element")
                return "Use HasError(Element) with ElementName to select a named WPF element.";
            var modelMember = context.DataType is { } dataType &&
                TypeMemberFinder.EnumerateInstanceMemberLookupTypes(dataType).Any(type => !type.GetMembers(name).IsEmpty);
            if (options.ElementName is not null || !modelMember)
            {
                var field = options.ElementName ?? name;
                var element = WpfElementSource.Resolve(field, context, out var error);
                if (element is null)
                    return options.ElementName is null ? "HasError could not resolve '" + name +
                        "' as a model property or named WPF element. " + error : error;
                if (!WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", context.Compilation, out var dependencyObject) ||
                    dependencyObject is null || !TypeMemberFinder.IsSameOrDerivedFrom(element, dependencyObject))
                    return "HasError requires a WPF DependencyObject.";
                if (IsFormContainer(element, context.Compilation))
                {
                    var missing = options.NegatesBoolean ? "false" : "global::System.Windows.DependencyProperty.UnsetValue";
                    expression = FormValidationBindingEmitter.HelperName + ".Create(" + CodeGenUtilities.EscapeStringLiteral(field) +
                        ", " + (options.NegatesBoolean ? "true" : "false") + ", " + (options.VisibilityWhenFalse == "Hidden" ? "true" : "false") +
                        ", " + (options.Fallback?.Expression ?? missing) + ")";
                    return null;
                }
                // WPF owns conversion and validation errors, including failed edits which never reached the model.
                var binding = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
                    "ElementName = " + CodeGenUtilities.EscapeStringLiteral(field) + ", " +
                    "Path = new global::System.Windows.PropertyPath(global::System.Windows.Controls.Validation.HasErrorProperty)";
                expression = ProjectBoolean(binding, options, context, authored);
                return null;
            }
        }

        if (context.DataType is not { } model)
            return context.MissingTypeReason == MissingDataTypeReason.InvalidDeclaration
                ? null : "Validation expressions require a declared x:DataType for the current DataContext.";
        if (ResolveValidationContract(context.Compilation) is not { } contract)
            return "Validation expressions require the canonical WPF INotifyDataErrorInfo contract.";
        if (!model.IsReferenceType || (!SymbolEqualityComparer.Default.Equals(model, contract) &&
            !model.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, contract))))
            return "The DataContext type '" + model.ToDisplayString() + "' must implement INotifyDataErrorInfo.";
        if (TypeMemberFinder.FindProperty(model, name) is not
            { IsStatic: false, IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public } property)
            return "'" + name + "' is not a public readable instance property on '" + model.ToDisplayString() + "'.";

        if (assignment.Condition is null && context.NativePathQuery?.RecordExpressionProperty is { } recordProperty &&
            FindMemberInMarkup(assignment.Value, syntax.ToFullString(), propertyName.Identifier, context,
                templateParent: false, declarativeTrigger: false, searchLaterOccurrences: true) is { } span)
            recordProperty(assignment, span, property);

        var resultType = options.ReadsValidationError ? "string" : options.NegatesBoolean ? "bool" : "global::System.Windows.Visibility";
        var fallback = options.Fallback?.Expression ?? "global::System.Windows.DependencyProperty.UnsetValue";
        expression = "__WXSG_ValidationBinding.Create<" + model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
            ">(" + CodeGenUtilities.EscapeStringLiteral(name) + ", typeof(" + resultType + "), " +
            (options.VisibilityWhenFalse == "Hidden" ? "true" : "false") + ", " + fallback + ", " + authored.TraceLiteral + ")";
        return null;
    }

    internal static bool IsFormContainer(INamedTypeSymbol element, Compilation compilation)
    {
        return Is("Panel") || Is("Border") || Is("GroupBox");

        bool Is(string typeName) =>
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", typeName, compilation, out var container) &&
            container is not null && TypeMemberFinder.IsSameOrDerivedFrom(element, container);
    }

    private static ITypeSymbol? ResolveValidationContract(Compilation compilation)
    {
        const string managerName = "System.ComponentModel.ErrorsChangedEventManager";
        const string contractName = "System.ComponentModel.INotifyDataErrorInfo";
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", compilation, out var dependencyObject) ||
            dependencyObject?.ContainingAssembly.GetTypeByMetadataName(managerName) is not { } manager ||
            !SymbolEqualityComparer.Default.Equals(manager, compilation.GetTypeByMetadataName(managerName)))
            return null;
        var contract = manager.GetMembers("AddHandler").OfType<IMethodSymbol>()
            .FirstOrDefault(method => method.IsStatic && method.Parameters.Length == 2)?.Parameters[0].Type;
        return SymbolEqualityComparer.Default.Equals(contract, compilation.GetTypeByMetadataName(contractName)) ? contract : null;
    }

    private static string? BindAncestorVisibility(WpfExpressionOptions options, ITypeSymbol targetType,
        BindingContext context, XamlPropertyAssignment assignment, bool classBackedNative, out string expression)
    {
        expression = "new global::System.Windows.Data.Binding()";
        if (!classBackedNative)
            return "Ancestor visibility requires a class-backed Native XAML view.";
        if (!SymbolEqualityComparer.Default.Equals(targetType, WpfVisibilityBinding.ResolveType(context.Compilation)))
            return "AncestorType and an ancestor context type require tx:Visible on a canonical WPF Visibility target.";
        if (options.AncestorType is not { } ancestorToken || options.AncestorDataType is not { } dataTypeToken)
            return "Ancestor visibility requires both AncestorType and the ancestor context type (DataType or x:DataType).";
        if (options.ElementName is not null || options.StringFormatExpression is not null)
            return "Ancestor visibility cannot use ElementName or StringFormat.";
        if (TypeResolver.ResolveTypeToken(ancestorToken, context) is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsGenericType: false } ancestor ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var frameworkElement) ||
            frameworkElement is null || !TypeMemberFinder.IsSameOrDerivedFrom(ancestor, frameworkElement) ||
            !SymbolEqualityComparer.Default.Equals(ancestor, context.Compilation.GetTypeByMetadataName(ancestor.ToDisplayString())))
            return "AncestorType '" + ancestorToken + "' must name an unambiguous WPF FrameworkElement type.";
        if (TypeResolver.ResolveTypeToken(dataTypeToken, context) is not INamedTypeSymbol { TypeKind: not TypeKind.Error } dataType)
            return "Cannot resolve the ancestor context type '" + dataTypeToken + "'.";
        if (!WpfBindingPathValidator.TryParseSimplePath(options.Code, out var segments))
            return "Ancestor visibility requires a simple Boolean property path on the ancestor's DataContext.";

        ITypeSymbol source = dataType;
        foreach (var segment in segments)
        {
            var property = TypeMemberFinder.FindProperty(source as INamedTypeSymbol, segment.MemberName);
            if (property is not { IsStatic: false, IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public })
                return "'" + segment.MemberName + "' is not a public readable instance property on '" + source.ToDisplayString() + "'.";
            source = property.Type;
        }

        if (source.SpecialType != SpecialType.System_Boolean)
            return "Ancestor visibility requires a non-nullable Boolean property.";

        // Keep source lookup, property-change subscriptions and source replacement in WPF.
        var path = CodeGenUtilities.EscapeStringLiteral("DataContext." + string.Join(".", segments.Select(segment => segment.MemberName)));
        var ancestorName = ancestor.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var binding = "new global::System.Windows.Data.Binding(" + path + ") { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            "RelativeSource = new global::System.Windows.Data.RelativeSource(global::System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(" +
            ancestorName + "), 1)";
        expression = ProjectBoolean(binding, options, context,
            new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column));
        return null;
    }

    private static string ProjectBoolean(string binding, WpfExpressionOptions options,
        BindingContext context, WpfAuthoredLocation authored)
    {
        if (options.VisibilityWhenFalse == "Collapsed" && WpfVisibilityBinding.HasConverter(context.Compilation))
            return binding + ", " + WpfVisibilityBinding.ConverterInitializer + VisibilityFallback(options) + " }";

        var helperPrefix = context.SharedDescriptors?.UseExpressionHelpers() ?? "";
        var result = options.NegatesBoolean ? "!__flag" :
            "__flag ? global::System.Windows.Visibility.Visible : global::System.Windows.Visibility." + options.VisibilityWhenFalse;
        var fallback = options.NegatesBoolean && options.Fallback is null ? ", FallbackValue = false" : VisibilityFallback(options);
        return "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay" +
            fallback + ", Converter = new " + helperPrefix + "__WXSG_ExpressionConverter(__values => __values[0] is bool __flag ? " +
            "(object)(" + result + ") : global::System.Windows.DependencyProperty.UnsetValue, " + authored.TraceLiteral +
            ", 1), Bindings = { " + binding + " } } }";
    }

    private static string VisibilityFallback(WpfExpressionOptions options) =>
        options.Fallback is { } fallback ? ", FallbackValue = " + fallback.Expression : "";

    private static void Report(BindingContext context, XamlPropertyAssignment assignment, string message)
        => Report(context, assignment.Line, assignment.Column, message);

    internal static DiagnosticInfo Report(BindingContext context, int line, int column, string message)
    {
        var diagnostic = new DiagnosticInfo("TX0201", "Reactive expression: " + message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        return diagnostic;
    }

    private static IEnumerable<(SyntaxToken, IPropertySymbol)> BoundSourceProperties(IdentifierNameSyntax[] identifiers,
        SyntaxNode sourceExpression, ExpressionSyntax result, SemanticModel model, WpfExpressionOptions? options)
    {
        // The validation tree reparses the rewritten text inside (object)(...). Remove the
        // compiler's optional Visible/Not wrapper before translating relative token offsets.
        if (result is not ParenthesizedExpressionSyntax validated) yield break;
        var operand = validated.Expression;
        if (options?.VisibilityWhenFalse is not null && operand is ConditionalExpressionSyntax { Condition: ParenthesizedExpressionSyntax condition })
            operand = condition.Expression;
        else if (options?.NegatesBoolean == true && operand is PrefixUnaryExpressionSyntax { Operand: ParenthesizedExpressionSyntax negated })
            operand = negated.Expression;
        if (operand.ToString() != sourceExpression.ToString()) yield break;

        foreach (var identifier in identifiers)
        {
            if (sourceExpression.GetCurrentNode(identifier) is not { } rewrittenName) continue;
            var position = operand.SpanStart + rewrittenName.SpanStart - sourceExpression.SpanStart;
            if (operand.FindToken(position).Parent is IdentifierNameSyntax boundName &&
                boundName.Identifier.ValueText == identifier.Identifier.ValueText &&
                model.GetSymbolInfo(boundName).Symbol is IPropertySymbol { IsStatic: false } property)
                yield return (identifier.Identifier, property);
        }
    }

    private static TextSpan? FindMemberInMarkup(string value, string code, SyntaxToken member, BindingContext context,
        bool templateParent, bool declarativeTrigger, bool searchLaterOccurrences = false, bool callGuard = false)
    {
        // Mark the same occurrence in the markup and parse it again to prove the exact
        // token position after quote removal, escape decoding and expression normalization.
        var token = member.Text;
        var rawIndex = value.IndexOf(token, StringComparison.Ordinal);
        for (var index = code.IndexOf(token, StringComparison.Ordinal);
             rawIndex >= 0 && index >= 0 && index < member.SpanStart;
             index = code.IndexOf(token, index + token.Length, StringComparison.Ordinal))
            rawIndex = value.IndexOf(token, rawIndex + token.Length, StringComparison.Ordinal);
        const string marker = "/**/";
        var expected = code.Insert(member.Span.End, marker);
        for (; rawIndex >= 0; rawIndex = value.IndexOf(token, rawIndex + 1, StringComparison.Ordinal))
        {
            var marked = value.Insert(rawIndex + token.Length, marker);
            if (callGuard)
            {
                if (WpfNativeEventCalls.TryReadOptions(marked, context, out _, out var guard) && guard == expected)
                    return new TextSpan(rawIndex, token.Length);
                continue;
            }
            string markedCode;
            var markedOptions = templateParent ? WpfExpressionOptions.ParseTemplateParent(marked, context) :
                WpfExpressionOptions.Parse(marked, context);
            if (markedOptions is { Error: null } options)
                markedCode = WpfExpressionText.Normalize(options.Code, context);
            else if (!TryGetExpressionCode(marked, context, out markedCode, out _))
                markedCode = declarativeTrigger ? WpfExpressionText.Normalize(marked, context) : "";

            if (markedCode == expected) return new TextSpan(rawIndex, token.Length);
            // A preceding option or markup head may contain the property name too.
            if (!searchLaterOccurrences) break;
        }
        return null;
    }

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
        code = WpfExpressionText.Normalize(code, context);
        return true;
    }

    internal static ExpressionSyntax? RewriteCallExpression(ExpressionSyntax expression, BindingContext context,
        bool eventOperands, out string? error, bool parentCall = false, bool rowCall = false,
        IReadOnlyList<INamedTypeSymbol>? candidateEnumTypes = null)
    {
        var rewriter = new PropertyRewriter(context.DataType!, context.Compilation.GetSpecialType(SpecialType.System_Object),
            context, explicitElement: null, allowDirectElements: false, eventOperands, parentCall, rowCall, candidateEnumTypes);
        var rewritten = rewriter.Rewrite(expression);
        error = rewriter.Error;
        return error is null ? rewritten : null;
    }

    private sealed record ElementInput(string Name, INamedTypeSymbol Type, string Variable);

    private sealed class PropertyRewriter : CSharpSyntaxRewriter
    {
        private readonly INamedTypeSymbol dataType;
        private readonly ITypeSymbol targetType;
        private readonly BindingContext context;
        private readonly Compilation compilation;
        private readonly ElementInput? explicitElement;
        private readonly bool allowDirectElements;
        private readonly bool eventOperands;
        private readonly bool parentCall;
        private readonly bool rowCall;
        private readonly IReadOnlyList<INamedTypeSymbol>? candidateEnumTypes;
        private List<ElementInput>? elements;
        private HashSet<string>? knownValueProviders;
        private Dictionary<string, IFieldSymbol>? enumConstants;
        private Dictionary<string, IPropertySymbol>? localizedFormats;
        public PropertyRewriter(INamedTypeSymbol dataType, ITypeSymbol targetType, BindingContext context,
            ElementInput? explicitElement, bool allowDirectElements, bool eventOperands = false, bool parentCall = false, bool rowCall = false,
            IReadOnlyList<INamedTypeSymbol>? candidateEnumTypes = null)
        {
            this.dataType = dataType;
            this.targetType = targetType;
            this.context = context;
            compilation = context.Compilation;
            this.explicitElement = explicitElement;
            this.allowDirectElements = allowDirectElements;
            this.eventOperands = eventOperands;
            this.parentCall = parentCall;
            this.rowCall = rowCall;
            this.candidateEnumTypes = candidateEnumTypes;
        }
        public bool HasModelProperty { get; private set; }
        public bool UsesExplicitElement { get; private set; }
        public IReadOnlyList<ElementInput> Elements => elements is null ? Array.Empty<ElementInput>() : elements;
        public bool HasKnownValues => knownValueProviders is not null;
        public bool UsesKnownValueProvider(string provider) => knownValueProviders?.Contains(provider) == true;
        public string? Error { get; private set; }
        public SyntaxToken? MissingModelMember { get; private set; }

        public ExpressionSyntax Rewrite(ExpressionSyntax expression)
        {
            try { return (ExpressionSyntax)Visit(expression)!; }
            catch (InvalidCastException)
            {
                // Roslyn casts rewritten children to the kind each slot requires.
                Error ??= "This C# syntax is not supported in a binding expression.";
                return expression;
            }
        }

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
                (TryRewriteColorColorEnum(member, out var constant) || TryRewriteTargetEnum(member, out constant) ||
                 TryRewriteKnownValue(member, out constant) || TryRewriteEnum(member, out constant)))
                return constant;
            if (node is InvocationExpressionSyntax invocation && IsFormatCall(invocation))
                return invocation.WithArgumentList((ArgumentListSyntax)Visit(invocation.ArgumentList)!);

            if (node is InvocationExpressionSyntax or
                AssignmentExpressionSyntax or AnonymousFunctionExpressionSyntax or AwaitExpressionSyntax or
                ObjectCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax or ThisExpressionSyntax or
                PostfixUnaryExpressionSyntax || node is PrefixUnaryExpressionSyntax prefix &&
                (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression)))
            {
                Error ??= "Expressions support one-way operators, enum constants, predefined WPF values, interpolation, string.Format and readable property chains; " +
                    "other calls, object creation, mutations, and two-way expressions are not supported.";
                return node;
            }
            return base.Visit(node);
        }

        public override SyntaxNode VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            if (node.IsKind(SyntaxKind.EqualsExpression) || node.IsKind(SyntaxKind.NotEqualsExpression))
            {
                if (InferEnumConstant(node.Left, node.Right) is { } right)
                    return node.WithLeft((ExpressionSyntax)Visit(node.Left)!).WithRight(right);
                if (InferEnumConstant(node.Right, node.Left) is { } left)
                    return node.WithLeft(left).WithRight((ExpressionSyntax)Visit(node.Right)!);
            }

            if (node.IsKind(SyntaxKind.IsExpression) && node.Right is TypeSyntax type)
            {
                var operand = (ExpressionSyntax)Visit(node.Left)!;
                // C# parses "Kind is Kind.A" as a type test. Bind a constant before treating it as a type.
                if (type is QualifiedNameSyntax or AliasQualifiedNameSyntax &&
                    SyntaxFactory.ParseExpression(type.ToString()) is MemberAccessExpressionSyntax access &&
                    (TryRewriteColorColorEnum(access, out var constant) || TryRewriteEnum(access, out constant)))
                    // Parentheses keep the reparsed operand a constant pattern.
                    return SyntaxFactory.IsPatternExpression(operand, node.OperatorToken,
                        SyntaxFactory.ConstantPattern(SyntaxFactory.ParenthesizedExpression(constant.WithoutTrivia())
                            .WithTriviaFrom(type)));
                return node.WithLeft(operand).WithRight(ResolveType(type));
            }

            // Adding a one-character literal means text here, never its UTF-16 code.
            if (node.IsKind(SyntaxKind.AddExpression))
                node = node.WithLeft(CharacterText(node.Left)).WithRight(CharacterText(node.Right));

            return base.VisitBinaryExpression(node)!;
        }

        private static ExpressionSyntax CharacterText(ExpressionSyntax operand) => operand switch
        {
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.CharacterLiteralExpression) =>
                SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression,
                    SyntaxFactory.Literal(literal.Token.ValueText)).WithTriviaFrom(literal),
            ParenthesizedExpressionSyntax group => group.WithExpression(CharacterText(group.Expression)),
            ConditionalExpressionSyntax choice when IsText(choice.WhenTrue) && IsText(choice.WhenFalse) =>
                choice.WithWhenTrue(CharacterText(choice.WhenTrue)).WithWhenFalse(CharacterText(choice.WhenFalse)),
            _ => operand
        };

        // Converting one branch only would leave the two branches without a common type.
        private static bool IsText(ExpressionSyntax value) => value switch
        {
            ParenthesizedExpressionSyntax group => IsText(group.Expression),
            ConditionalExpressionSyntax choice => IsText(choice.WhenTrue) && IsText(choice.WhenFalse),
            _ => value.IsKind(SyntaxKind.CharacterLiteralExpression) || value.IsKind(SyntaxKind.StringLiteralExpression)
        };

        public override SyntaxNode VisitCastExpression(CastExpressionSyntax node) =>
            node.WithType(ResolveType(node.Type)).WithExpression((ExpressionSyntax)Visit(node.Expression)!);

        // C# parses a type after "not", "or" or in a switch arm as a constant. A model property is never one.
        public override SyntaxNode? VisitConstantPattern(ConstantPatternSyntax node) =>
            node.Expression is IdentifierNameSyntax name
                ? SyntaxFactory.TypePattern(ResolveType(name)).WithTriviaFrom(node)
                : base.VisitConstantPattern(node);

        public override SyntaxNode VisitTypePattern(TypePatternSyntax node) => node.WithType(ResolveType(node.Type));

        public override SyntaxNode VisitDeclarationPattern(DeclarationPatternSyntax node) => node.WithType(ResolveType(node.Type));

        /// <summary>Type positions never read a model property, even one with the same name.</summary>
        private TypeSyntax ResolveType(TypeSyntax type)
        {
            var name = type is NullableTypeSyntax optional ? optional.ElementType : type;
            if (name is not IdentifierNameSyntax identifier ||
                FindReadableModelProperty(identifier.Identifier.ValueText) is not { Type: var propertyType }) return type;
            if (propertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                propertyType = nullable.TypeArguments[0];
            return propertyType.TypeKind == TypeKind.Enum && propertyType.Name == identifier.Identifier.ValueText
                ? SyntaxFactory.ParseTypeName(propertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                    (type is NullableTypeSyntax ? "?" : "")).WithTriviaFrom(type)
                : type;
        }

        private bool TryRewriteColorColorEnum(MemberAccessExpressionSyntax member, out ExpressionSyntax constant)
        {
            constant = member;
            if (member is not { Expression: IdentifierNameSyntax root, Name: IdentifierNameSyntax name } ||
                FindReadableModelProperty(root.Identifier.ValueText) is not { } property ||
                WpfExpressionText.ColorColorEnum(property, name.Identifier.ValueText) is not { } field) return false;
            constant = EnumConstant(field, member);
            return true;
        }

        private ExpressionSyntax? InferEnumConstant(ExpressionSyntax operand, ExpressionSyntax candidate)
        {
            if (candidate is not IdentifierNameSyntax name || IsModelRoot(name))
                return null;

            while (operand is ParenthesizedExpressionSyntax enclosing) operand = enclosing.Expression;
            if (operand is not IdentifierNameSyntax source ||
                FindReadableModelProperty(source.Identifier.ValueText) is not { Type: var type })
                return null;

            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                type = nullable.TypeArguments[0];
            if (type.TypeKind != TypeKind.Enum)
                return null;

            var members = type.GetMembers(name.Identifier.ValueText);
            return members.Length == 1 && members[0] is IFieldSymbol { IsConst: true, HasConstantValue: true } field
                ? EnumConstant(field, name)
                : null;
        }

        private static bool IsFormatCall(InvocationExpressionSyntax invocation) =>
            invocation.Expression is MemberAccessExpressionSyntax
                { Expression: PredefinedTypeSyntax type, Name: IdentifierNameSyntax name } &&
            type.Keyword.IsKind(SyntaxKind.StringKeyword) && name.Identifier.ValueText == "Format";

        public override SyntaxNode VisitArgument(ArgumentSyntax node)
        {
            if (node.NameColon is not { Name.Identifier.ValueText: var prefix } ||
                prefix is "format" or "provider" or "args" or "arg0" or "arg1" or "arg2" ||
                !context.XmlNamespaces.ContainsKey(prefix) ||
                node.Parent?.Parent is not InvocationExpressionSyntax invocation || !IsFormatCall(invocation) ||
                node.Expression is not MemberAccessExpressionSyntax
                    { Expression: IdentifierNameSyntax owner, Name: IdentifierNameSyntax member } access)
                return base.VisitArgument(node)!;

            var reference = prefix + ":" + owner.Identifier.ValueText;
            if (TypeResolver.ResolveTypeToken(reference, context) is not INamedTypeSymbol type ||
                TypeMemberFinder.FindProperty(type, member.Identifier.ValueText) is not
                    { IsStatic: true, IsIndexer: false, IsAbstract: false, GetMethod: { } getter,
                      Type.SpecialType: SpecialType.System_String } property ||
                !compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly))
            {
                Error ??= "'" + reference + "." + member.Identifier.ValueText +
                    "' must be an accessible static string property for the format string.";
                return node;
            }

            var qualified = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                ".@" + property.Name;
            localizedFormats ??= new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
            if (localizedFormats.TryGetValue(qualified, out var previous) &&
                !SymbolEqualityComparer.Default.Equals(previous, property))
            {
                Error ??= "Localized format properties with different identities cannot share a generated qualified name.";
                return node;
            }
            localizedFormats[qualified] = property;
            return node.WithNameColon(null).WithExpression(SyntaxFactory.ParseExpression(qualified).WithTriviaFrom(access));
        }

        public bool IsLocalizedFormat(MemberAccessExpressionSyntax access, SemanticModel model)
        {
            if (localizedFormats is null || !localizedFormats.TryGetValue(access.ToString(), out var original) ||
                access.Parent is not ArgumentSyntax argument ||
                !WpfExpressionPaths.IsFormatArgument(argument, model) ||
                model.GetSymbolInfo(access).Symbol is not IPropertySymbol actual ||
                !WpfValidationTargetTypes.TryMap(original.ContainingType, compilation, model.Compilation, out var owner))
                return false;

            return actual.IsStatic && actual.Type.SpecialType == SpecialType.System_String &&
                actual.Name == original.Name && SymbolEqualityComparer.Default.Equals(actual.ContainingType, owner);
        }

        private bool TryRewriteTargetEnum(MemberAccessExpressionSyntax member, out ExpressionSyntax constant)
        {
            constant = member;
            if (member.Name is not IdentifierNameSyntax ||
                member.Expression is PredefinedTypeSyntax || IsModelRoot(member.Expression)) return false;

            var qualifier = member.Expression.ToString();
            var name = member.Name.Identifier.ValueText;
            var unwrappedTarget = targetType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : targetType;
            if (unwrappedTarget.TypeKind == TypeKind.Enum && MatchesEnumQualifier(unwrappedTarget, qualifier))
            {
                var field = unwrappedTarget.GetMembers(name).OfType<IFieldSymbol>()
                    .FirstOrDefault(candidate => candidate.IsConst && candidate.HasConstantValue);
                if (field is null)
                {
                    if (IsDirectElementQualifier(member.Expression)) return false;
                    Error ??= "'" + name + "' is not an enum member of " + unwrappedTarget.Name + ".";
                    return true;
                }
                constant = EnumConstant(field, member);
                return true;
            }

            if (candidateEnumTypes is not { Count: > 0 }) return false;
            List<INamedTypeSymbol>? matches = null;
            foreach (var enumType in candidateEnumTypes)
            {
                if (!MatchesEnumQualifier(enumType, qualifier)) continue;
                matches ??= new List<INamedTypeSymbol>();
                matches.Add(enumType);
            }
            if (matches is null) return false;

            IFieldSymbol? resolvedField = null;
            foreach (var enumType in matches)
            {
                var candidate = enumType.GetMembers(name).OfType<IFieldSymbol>()
                    .FirstOrDefault(item => item.IsConst && item.HasConstantValue);
                if (candidate is null) continue;
                if (resolvedField is not null)
                {
                    Error ??= "Enum reference '" + member + "' is ambiguous between candidate parameter types; qualify the enum type name.";
                    return true;
                }
                resolvedField = candidate;
            }

            if (resolvedField is null)
            {
                if (IsDirectElementQualifier(member.Expression)) return false;
                Error ??= "'" + name + "' is not an enum member of " + (matches.Count == 1 ? matches[0].Name : qualifier) + ".";
                return true;
            }

            constant = EnumConstant(resolvedField, member);
            return true;

            bool MatchesEnumQualifier(ITypeSymbol enumType, string value)
            {
                if (member.Expression is IdentifierNameSyntax shortName && shortName.Identifier.ValueText == enumType.Name ||
                    value == enumType.ToDisplayString() ||
                    value == enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    return true;
                return enumType.ContainingType is { } containing &&
                    member.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax owner, Name: IdentifierNameSyntax nested } &&
                    owner.Identifier.ValueText == containing.Name && nested.Identifier.ValueText == enumType.Name;
            }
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

        private ExpressionSyntax EnumConstant(IFieldSymbol field, ExpressionSyntax member)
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
            return root is not null && (explicitElement is not null && root == "Element" ||
                eventOperands && root is ("sender" or "args") ||
                parentCall && root is ("Parent" or "Item") || rowCall && root == "Item" ||
                TypeMemberFinder.EnumerateInstanceMemberLookupTypes(dataType)
                    .Any(type => type.GetMembers(root).Any(member =>
                        !(member is INamedTypeSymbol nestedType &&
                          candidateEnumTypes is { Count: > 0 } &&
                          candidateEnumTypes.Any(candidate =>
                              SymbolEqualityComparer.Default.Equals(candidate, nestedType) ||
                              SymbolEqualityComparer.Default.Equals(candidate.ContainingType, nestedType))))));
        }

        private bool IsDirectElementQualifier(ExpressionSyntax expression) =>
            allowDirectElements && expression is IdentifierNameSyntax identifier &&
            WpfElementSource.TryResolveDirect(identifier.Identifier.ValueText, context, out _, out _);

        private bool TryRewriteKnownValue(MemberAccessExpressionSyntax member, out ExpressionSyntax value)
        {
            value = member;
            if (member.Name is not IdentifierNameSyntax || IsModelRoot(member.Expression)) return false;
            var qualifier = member.Expression.ToString();
            var provider = WpfExpressionKnownValues.ProviderName(qualifier);
            if (provider is null) return false;
            // The new Brush shorthand must preserve valid application enum operands.
            if (qualifier == "Brushes" && TryRewriteEnum(member, out value)) return true;
            var name = member.Name.Identifier.ValueText;
            var property = WpfExpressionKnownValues.ResolveMember(compilation, provider, name);
            if (property is null)
            {
                if (IsDirectElementQualifier(member.Expression)) return false;
                Error ??= "'" + name + "' is not a predefined WPF " + provider + " value.";
                return true;
            }
            (knownValueProviders ??= new HashSet<string>(StringComparer.Ordinal)).Add(provider);
            value = SyntaxFactory.ParseExpression(property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                ".@" + property.Name).WithTriviaFrom(member);
            return true;
        }

        // Labels and explicit pattern types are resolved by Roslyn within the pattern scope.
        public override SyntaxNode VisitNameColon(NameColonSyntax node) => node;

        public override SyntaxNode VisitSubpattern(SubpatternSyntax node) =>
            node.WithPattern((PatternSyntax)Visit(node.Pattern)!);

        public override SyntaxNode VisitRecursivePattern(RecursivePatternSyntax node) =>
            node.WithType(node.Type is { } type ? ResolveType(type) : null)
                .WithPropertyPatternClause((PropertyPatternClauseSyntax?)Visit(node.PropertyPatternClause));

        private IPropertySymbol? FindReadableModelProperty(string name) =>
            TypeMemberFinder.FindProperty(dataType, name) is
                { IsStatic: false, IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public } property
                ? property : null;

        private string? SuggestReadableProperty(string name)
        {
            if (compilation.SyntaxTrees.FirstOrDefault() is not { } tree) return null;
            var spelling = new WpfPropertySpelling(name);
            var model = compilation.GetSemanticModel(tree);
            foreach (var candidate in model.LookupSymbols(0, dataType).OfType<IPropertySymbol>())
            {
                if (candidate.CanBeReferencedByName && WpfCompiledBinding.IsSupportedPathProperty(candidate, allowSetterOnly: false))
                    spelling.Consider(candidate.Name);
            }
            if (spelling.IsAmbiguous || spelling.Best is not { } best) return null;
            return SyntaxFacts.GetKeywordKind(best) == SyntaxKind.None ? best : "@" + best;
        }

        private SyntaxNode ReadElement(IdentifierNameSyntax node, ElementInput input)
        {
            elements ??= new List<ElementInput>();
            var existing = elements.FirstOrDefault(element => element.Name == input.Name);
            if (existing is null) elements.Add(input);
            return SyntaxFactory.IdentifierName((existing ?? input).Variable).WithTriviaFrom(node);
        }

        public override SyntaxNode VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (node.Parent is MemberAccessExpressionSyntax member && member.Name == node ||
                node.Parent is MemberBindingExpressionSyntax) return node;
            var name = node.Identifier.ValueText;
            if (rowCall && name == "Item") return SyntaxFactory.IdentifierName("__item").WithTriviaFrom(node);
            if (parentCall && name is ("Parent" or "Item"))
                return SyntaxFactory.IdentifierName(name == "Parent" ? "__parent" : "__context").WithTriviaFrom(node);
            if (eventOperands && name is ("sender" or "args"))
                return SyntaxFactory.IdentifierName("__" + name).WithTriviaFrom(node);
            if (explicitElement is not null && name == "Element")
            {
                UsesExplicitElement = true;
                return ReadElement(node, explicitElement);
            }
            if (FindReadableModelProperty(name) is { } property)
            {
                HasModelProperty = true;
                var access = (MemberAccessExpressionSyntax)SyntaxFactory.ParseExpression("__context.@" + property.Name);
                if (context.NativePathQuery?.RecordExpressionProperty is not null)
                    access = access.WithName(node.CopyAnnotationsTo(access.Name));
                return access.WithTriviaFrom(node);
            }
            if (allowDirectElements && !IsModelRoot(node) &&
                WpfElementSource.TryResolveDirect(name, context, out var type, out var error))
            {
                if (type is not null)
                    return ReadElement(node, new ElementInput(name, type,
                        "__element" + Elements.Count.ToString(CultureInfo.InvariantCulture)));
                Error ??= error;
                return node;
            }
            if (Error is null)
            {
                Error = "'" + name + "' is not a public readable property on " + dataType.Name + ".";
                if (context.RecordAttributeValueSpan is not null)
                {
                    MissingModelMember = node.Identifier;
                    if (SuggestReadableProperty(name) is { } suggestion)
                        Error += " Did you mean '" + suggestion + "'?";
                }
            }
            return node;
        }
    }
}
