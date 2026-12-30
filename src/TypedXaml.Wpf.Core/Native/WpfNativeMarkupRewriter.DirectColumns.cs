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
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal bool DirectBindings { get; set; }
    internal WpfBindingProfileEmitter? Profiler { get; set; }

    private sealed record ObservedPrefix(
        int ParentPrefixIndex,
        int OwnerSlot,
        string PropertyName,
        string TypeName,
        bool ParentIsNullableValue,
        bool IsReferenceType,
        bool IsNullableValue,
        bool RequireNonNull);

    // A summary evaluates the same row expression as a display cell, including
    // when WPF owns the display binding or the row is outside the viewport.
    private sealed record ColumnExpression(
        string Code,
        ITypeSymbol ResultType,
        ImmutableArray<ImmutableArray<WpfNativeDirectBindingPlanner.DirectStep>> Paths,
        ImmutableArray<ObservedPrefix> Prefixes,
        int OwnerCount,
        bool UsesCulture,
        bool HasValidation,
        bool CanSummarize);

    private sealed record DirectColumn(
        int Slot,
        int BindLine,
        int BindColumn,
        string RowType,
        string Path,
        ImmutableArray<WpfNativeDirectBindingPlanner.DirectStep> Steps,
        ITypeSymbol PropertyType,
        string? Format,
        bool CultureSensitive,
        bool UseEnumName,
        string? CachedNumberType,
        bool UseFormatCache,
        ColumnExpression? Expression = null)
    {
        internal bool IsExpression => Expression is not null;
    }

    private XName? directColumnOwner;
    private Dictionary<XElement, DirectColumn>? directColumns;
    private bool? supportsNumberCache;
    private bool? supportsSpanFormat;
    private INamedTypeSymbol? spanFormattableType;

    internal int DirectColumnCount => directColumns?.Count ?? 0;

    internal bool TryGetDirectColumn(int line, int column, out string propertyName, out string? format)
    {
        if (directColumns is not null)
        {
            foreach (var entry in directColumns.Values)
            {
                if (entry.BindLine == line && entry.BindColumn == column)
                {
                    propertyName = entry.Path;
                    format = entry.Format;
                    return true;
                }
            }
        }
        propertyName = string.Empty;
        format = null;
        return false;
    }

    private XName DirectColumnOwner(BindingContext context)
    {
        if (directColumnOwner is not null) return directColumnOwner;
        var ns = context.Document.ClassNamespace.Length == 0
            ? "clr-namespace:;assembly=" + context.Compilation.AssemblyName
            : "clr-namespace:" + context.Document.ClassNamespace;
        return directColumnOwner = XName.Get("__WXSG_DirectColumn_" + WpfNativeBindingCompiler.Identity(context.Document), ns);
    }

    private static bool IsDirectColumnTemporal(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_DateTime ||
        type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }, Name: "DateTimeOffset" or "DateOnly" or "TimeOnly" };

    private static bool IsDirectColumnFormattable(ITypeSymbol type) =>
        type.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double || IsDirectColumnTemporal(type);

    private static bool HasCustomTypeConverter(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute"))
                return true;
        return false;
    }

    private static bool CanReadEnumName(ITypeSymbol type)
    {
        // GetName<T> avoids boxing on modern runtimes. Leave the formatter
        // in charge of flag combinations and choosing between aliases.
        if (type.BaseType?.GetMembers("GetName").OfType<IMethodSymbol>().Any(m => m.Arity == 1) != true ||
            type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
            return false;
        var values = new HashSet<object>();
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
            if (field.ConstantValue is { } value && !values.Add(value)) return false;
        return true;
    }

    private static bool CanCompareNumberBits(Compilation compilation)
    {
        // The desktop framework and its System.Memory package lack the
        // span factory. Check the consumer's references, not the compiler host.
        var marshal = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal");
        return marshal is not null && !SymbolEqualityComparer.Default.Equals(marshal.ContainingAssembly, compilation.Assembly) &&
            marshal.GetMembers("CreateReadOnlySpan").OfType<IMethodSymbol>().Any(method =>
                method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Arity == 1 &&
                method.Parameters.Length == 2 && method.Parameters[0].RefKind != RefKind.None &&
                method.Parameters[1].Type.SpecialType == SpecialType.System_Int32);
    }

    private static bool IsReadOnlySpanType(ITypeSymbol type) =>
        type is INamedTypeSymbol
        {
            OriginalDefinition:
            {
                ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true },
                Name: "ReadOnlySpan"
            }
        };

    private static bool CanFormatSpan(Compilation compilation)
    {
        if (compilation.SyntaxTrees.FirstOrDefault()?.Options is CSharpParseOptions { LanguageVersion: < LanguageVersion.CSharp7_2 })
            return false;

        // ISpanFormattable and string(ReadOnlySpan<char>) exist on modern .NET
        // only. Check the consumer's references, not the compiler host.
        var spanFormattable = compilation.GetTypeByMetadataName("System.ISpanFormattable");
        if (spanFormattable is null ||
            spanFormattable.DeclaredAccessibility != Accessibility.Public ||
            SymbolEqualityComparer.Default.Equals(spanFormattable.ContainingAssembly, compilation.Assembly))
            return false;

        var memoryExtensions = compilation.GetTypeByMetadataName("System.MemoryExtensions");
        if (memoryExtensions is null ||
            memoryExtensions.DeclaredAccessibility != Accessibility.Public ||
            SymbolEqualityComparer.Default.Equals(memoryExtensions.ContainingAssembly, compilation.Assembly))
            return false;

        var hasAsSpan = memoryExtensions.GetMembers("AsSpan").OfType<IMethodSymbol>().Any(method =>
            method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Arity == 0 &&
            method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_String);
        if (!hasAsSpan)
            return false;

        var hasSequenceEqual = memoryExtensions.GetMembers("SequenceEqual").OfType<IMethodSymbol>().Any(method =>
            method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Arity == 1 &&
            method.Parameters.Length == 2 &&
            IsReadOnlySpanType(method.Parameters[0].Type) &&
            IsReadOnlySpanType(method.Parameters[1].Type));
        if (!hasSequenceEqual)
            return false;

        var stringType = compilation.GetSpecialType(SpecialType.System_String);
        return stringType.InstanceConstructors.Any(ctor =>
            ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 1 &&
            ctor.Parameters[0].Type is INamedTypeSymbol spanType &&
            IsReadOnlySpanType(spanType) &&
            spanType.TypeArguments.Length == 1 &&
            spanType.TypeArguments[0].SpecialType == SpecialType.System_Char);
    }

    private bool SupportsSpanFormat(Compilation compilation, ITypeSymbol unwrapped)
    {
        if (!unwrapped.IsValueType ||
            !(supportsNumberCache ??= CanCompareNumberBits(compilation)) ||
            !(supportsSpanFormat ??= CanFormatSpan(compilation)))
            return false;
        spanFormattableType ??= compilation.GetTypeByMetadataName("System.ISpanFormattable");
        return spanFormattableType is not null &&
            unwrapped.AllInterfaces.Contains(spanFormattableType, SymbolEqualityComparer.Default);
    }

    private bool TryPrepareDirectColumn(XElement element, XamlPropertyAssignment bind, INamedTypeSymbol rowType, string path, ITypeSymbol type,
        string? format, BindingContext context)
    {
        if (!DirectBindings || IsDesignerPreview) return false;
        // Use the same CLR member and signal checks as direct bindings. A DP or
        // PropertyNameChanged event in the middle of a path needs WPF observation.
        if (!WpfNativeDirectBindingPlanner.TryResolveSteps(rowType, path, context.Compilation, out var steps))
            return false;
        var leafOwner = steps.Length == 1 ? rowType : steps[steps.Length - 2].PropertyType;
        if (context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo") is { } errors &&
            (SymbolEqualityComparer.Default.Equals(leafOwner, errors) ||
             leafOwner.AllInterfaces.Contains(errors, SymbolEqualityComparer.Default)))
            return false;

        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);
        bool cultureSensitive;
        if (format is null)
        {
            if (unwrapped.SpecialType is SpecialType.System_String or SpecialType.System_Boolean)
                cultureSensitive = false;
            else if (unwrapped.TypeKind == TypeKind.Enum)
            {
                if (HasCustomTypeConverter(unwrapped)) return false;
                cultureSensitive = false;
            }
            else if (unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double)
                cultureSensitive = unwrapped.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64
                    or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;
            else
                return false;
        }
        else
        {
            if (format.Length == 0 || format.IndexOf('{') >= 0 || format.IndexOf('}') >= 0 || format.IndexOf('\\') >= 0)
                return false;
            if (!IsDirectColumnFormattable(unwrapped))
                return false;
            cultureSensitive = true;
        }

        // Plain integers can already reuse the runtime's cached strings.
        var cacheNumber = unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double &&
            (format is not null || unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single) &&
            (supportsNumberCache ??= CanCompareNumberBits(context.Compilation));
        var useFormatCache = IsDirectColumnFormattable(unwrapped) &&
            (format is not null || unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single ||
             IsDirectColumnTemporal(unwrapped)) &&
            SupportsSpanFormat(context.Compilation, unwrapped);
        DirectColumnOwner(context);
        directColumns ??= new();
        directColumns.Add(element, new DirectColumn(
            directColumns.Count,
            bind.Line,
            bind.Column,
            rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            path,
            steps,
            type,
            format,
            cultureSensitive,
            unwrapped.TypeKind == TypeKind.Enum && CanReadEnumName(unwrapped),
            cacheNumber ? unwrapped.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null,
            useFormatCache));
        return true;
    }

    private static bool TryPlanColumnExpression(
        XamlPropertyAssignment bind,
        XamlPropertyAssignment exprAssignment,
        INamedTypeSymbol rowType,
        BindingContext context,
        out ColumnExpression? plan)
    {
        plan = null;
        if (context.Compilation.Language != LanguageNames.CSharp) return false;

        string code;
        var options = WpfExpressionOptions.Parse(exprAssignment.Value, context);
        if (options is not null)
        {
            if (options.Error is not null ||
                options.ElementName is not null ||
                options.AncestorType is not null ||
                options.AncestorDataType is not null ||
                options.Fallback is not null ||
                options.TargetNullValue is not null ||
                options.StringFormatExpression is not null ||
                options.ReadsValidationError ||
                options.ObservesTask ||
                options.VisibilityWhenFalse is not null ||
                options.NegatesBoolean)
                return false;
            code = WpfExpressionText.Normalize(options.Code, context);
        }
        else
        {
            var raw = exprAssignment.Value.Trim();
            if (raw.Length < 3 || raw[0] != '{' || raw[raw.Length - 1] != '}')
                return false;
            var inner = raw.Substring(1, raw.Length - 2).Trim();
            if (!inner.StartsWith("=", StringComparison.Ordinal))
                return false;
            code = WpfExpressionText.Normalize(inner.Substring(1).Trim(), context);
        }
        if (string.IsNullOrWhiteSpace(code))
            return false;

        var parseOptions = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var syntax = SyntaxFactory.ParseExpression(code, options: parseOptions);
        if (syntax.ContainsDiagnostics)
            return false;

        var rewritten = WpfExpressionBinding.RewriteCallExpression(syntax, context, eventOperands: false, out var rewriteError);
        if (rewritten is null || rewriteError is not null)
            return false;

        var modelName = rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var validation = WpfBindingValidationContext.GetSnapshot(
            context,
            "__WXSG_ValidateExpression",
            "object[] __values, " + modelName + " __context",
            "(object)(" + rewritten + ")");
        if (validation.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return false;

        var resultSyntax = ((CastExpressionSyntax)validation.Tree.GetRoot().DescendantNodes()
            .OfType<ArrowExpressionClauseSyntax>().Single().Expression).Expression;
        var semanticModel = validation.Model;
        var rawResultType = semanticModel.GetTypeInfo(resultSyntax).Type;
        if (rawResultType is null || rawResultType.IsRefLikeType ||
            rawResultType.TypeKind is TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter or TypeKind.Pointer or TypeKind.FunctionPointer)
            return false;

        var canSummarize = IsNumericSummaryType(rawResultType);
        foreach (var node in resultSyntax.DescendantNodesAndSelf())
        {
            if (node is InvocationExpressionSyntax)
                return false;
            // Both Nullable.Value and an explicit unwrap throw InvalidOperationException
            // on null. A summary cannot distinguish that from a failing model getter.
            if (canSummarize && (node is InterpolatedStringExpressionSyntax ||
                node is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value" } member &&
                semanticModel.GetSymbolInfo(member).Symbol is IPropertySymbol
                    { ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } ||
                node is CastExpressionSyntax cast &&
                semanticModel.GetTypeInfo(cast.Expression).Type?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                semanticModel.GetTypeInfo(cast).Type is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T }))
                canSummarize = false;
        }

        if (!WpfExpressionPaths.TryCollect(resultSyntax, semanticModel, static (_, _) => false, out var observedPaths, out _) ||
            observedPaths.Count == 0)
            return false;

        var errors = context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo");
        var hasValidation = false;
        var authored = new WpfAuthoredLocation(context.Document.FilePath, bind.Line, bind.Column);
        var resolvedPaths = ImmutableArray.CreateBuilder<ImmutableArray<WpfNativeDirectBindingPlanner.DirectStep>>(observedPaths.Count);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var observed in observedPaths)
        {
            if (observed.Root != "__context" || observed.Properties.Count == 0)
                return false;
            if (WpfExpressionPaths.EmitCollectionCountBinding(observed, rowType, null, authored, context) is not null)
                return false;
            var dotted = string.Join(".", observed.Properties.Select(p => p.Name));
            if (!seenPaths.Add(dotted))
                continue;
            if (!WpfNativeDirectBindingPlanner.TryResolveSteps(rowType, dotted, context.Compilation, out var steps))
                return false;
            var leafOwner = steps.Length == 1 ? rowType : steps[steps.Length - 2].PropertyType;
            if (errors is not null &&
                (SymbolEqualityComparer.Default.Equals(leafOwner, errors) ||
                 leafOwner.AllInterfaces.Contains(errors, SymbolEqualityComparer.Default)))
                hasValidation = true;
            resolvedPaths.Add(steps);
        }
        if (resolvedPaths.Count == 0)
            return false;

        var resultType = ReferenceEquals(validation.Compilation, context.Compilation)
            ? rawResultType
            : WpfValidationTargetTypes.TryMap(rawResultType, validation.Compilation, context.Compilation, out var mappedResult)
                ? mappedResult
                : rawResultType;

        var coreExpression = resultSyntax is ParenthesizedExpressionSyntax paren ? paren.Expression : resultSyntax;
        var interpolationRewriter = new ColumnInterpolationRewriter(semanticModel, parseOptions);
        var directExpression = (ExpressionSyntax)interpolationRewriter.Visit(coreExpression)!;
        if (interpolationRewriter.HasDynamicHole)
            return false;

        var expressionPaths = resolvedPaths.ToImmutable();
        var prefixBuilder = ImmutableArray.CreateBuilder<ObservedPrefix>();
        var prefixIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var nextOwnerSlot = 0;
        foreach (var steps in expressionPaths)
        {
            if (steps.Length <= 1) continue;
            var keyBuilder = new StringBuilder();
            var parentPrefixIndex = -1;
            for (var i = 0; i < steps.Length - 1; i++)
            {
                if (i > 0) keyBuilder.Append('.');
                keyBuilder.Append(steps[i].PropertyName);
                var key = keyBuilder.ToString();
                if (!prefixIndexByKey.TryGetValue(key, out var existingIndex))
                {
                    var parentType = i == 0 ? (ITypeSymbol)rowType : steps[i - 1].PropertyType;
                    var parentIsNullableValue = parentType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
                    var stepType = steps[i].PropertyType;
                    var isReferenceType = !stepType.IsValueType;
                    var isNullableValue = stepType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
                    var ownerSlot = isReferenceType ? nextOwnerSlot++ : -1;
                    var requireNonNull = isReferenceType && IsUnconditionallyDereferenced(coreExpression, key);
                    existingIndex = prefixBuilder.Count;
                    prefixBuilder.Add(new ObservedPrefix(
                        parentPrefixIndex,
                        ownerSlot,
                        steps[i].PropertyName,
                        stepType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        parentIsNullableValue,
                        isReferenceType,
                        isNullableValue,
                        requireNonNull));
                    prefixIndexByKey.Add(key, existingIndex);
                }
                parentPrefixIndex = existingIndex;
            }
        }

        plan = new ColumnExpression(directExpression.ToString(), resultType, expressionPaths,
            prefixBuilder.ToImmutable(), nextOwnerSlot, interpolationRewriter.UsesCulture, hasValidation, canSummarize);
        return true;
    }

    private bool TryPrepareDirectExpressionColumn(XElement element, XamlPropertyAssignment bind, INamedTypeSymbol rowType,
        string? format, BindingContext context, ColumnExpression plan)
    {
        if (!DirectBindings || IsDesignerPreview || plan.HasValidation) return false;
        var unwrapped = WpfExpressionPaths.UnwrapNullable(plan.ResultType);
        bool cultureSensitive;
        if (format is null)
        {
            if (unwrapped.SpecialType is SpecialType.System_String or SpecialType.System_Boolean)
                cultureSensitive = plan.UsesCulture;
            else if (unwrapped.TypeKind == TypeKind.Enum)
            {
                if (HasCustomTypeConverter(unwrapped)) return false;
                cultureSensitive = plan.UsesCulture;
            }
            else if (unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double)
                cultureSensitive = plan.UsesCulture ||
                    unwrapped.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64
                        or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;
            else
                return false;
        }
        else
        {
            if (format.Length == 0 || format.IndexOf('{') >= 0 || format.IndexOf('}') >= 0 || format.IndexOf('\\') >= 0)
                return false;
            if (!IsDirectColumnFormattable(unwrapped))
                return false;
            cultureSensitive = true;
        }

        var cacheNumber = unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double &&
            (format is not null || unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single) &&
            (supportsNumberCache ??= CanCompareNumberBits(context.Compilation));
        var useFormatCache = IsDirectColumnFormattable(unwrapped) &&
            (format is not null || unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single ||
             IsDirectColumnTemporal(unwrapped)) &&
            SupportsSpanFormat(context.Compilation, unwrapped);

        DirectColumnOwner(context);
        directColumns ??= new();
        directColumns.Add(element, new DirectColumn(
            directColumns.Count,
            bind.Line,
            bind.Column,
            rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            bind.Value.Trim(),
            ImmutableArray<WpfNativeDirectBindingPlanner.DirectStep>.Empty,
            plan.ResultType,
            format,
            cultureSensitive,
            unwrapped.TypeKind == TypeKind.Enum && CanReadEnumName(unwrapped),
            cacheNumber ? unwrapped.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null,
            useFormatCache,
            plan));
        return true;
    }

    private sealed class ColumnInterpolationRewriter(
        SemanticModel semanticModel,
        CSharpParseOptions? parseOptions) : CSharpSyntaxRewriter
    {
        public bool UsesCulture { get; private set; }
        public bool HasDynamicHole { get; private set; }

        public override SyntaxNode VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node)
        {
            var converted = semanticModel.GetTypeInfo(node).ConvertedType;
            var convertedName = converted?.ToDisplayString();
            var formatsString = converted is null ||
                (convertedName is not ("System.FormattableString" or "System.IFormattable") &&
                 !converted.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InterpolatedStringHandlerAttribute"));
            var nodeUsesCulture = false;
            if (formatsString)
            {
                foreach (var interpolation in node.Contents.OfType<InterpolationSyntax>())
                {
                    var type = semanticModel.GetTypeInfo(interpolation.Expression).Type;
                    var unwrapped = type is not null ? WpfExpressionPaths.UnwrapNullable(type) : null;
                    if (unwrapped?.TypeKind == TypeKind.Dynamic)
                        HasDynamicHole = true;
                    var hasFormat = interpolation.FormatClause is not null;
                    if (hasFormat && unwrapped?.SpecialType != SpecialType.System_String)
                    {
                        nodeUsesCulture = true;
                    }
                    else if (WpfExpressionBinding.IsLanguageSensitiveType(unwrapped))
                    {
                        nodeUsesCulture = true;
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
            var wrapped = "((global::System.FormattableString)" + visited.WithoutTrivia().ToFullString() + ").ToString(culture)";
            return SyntaxFactory.ParseExpression(wrapped, options: parseOptions).WithTriviaFrom(node);
        }
    }

    private static bool IsUnconditionallyDereferenced(SyntaxNode node, string prefixKey)
    {
        switch (node)
        {
            case ParenthesizedExpressionSyntax paren:
                return IsUnconditionallyDereferenced(paren.Expression, prefixKey);
            case ConditionalExpressionSyntax conditional:
                return IsUnconditionallyDereferenced(conditional.Condition, prefixKey);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) ||
                                                   binary.IsKind(SyntaxKind.LogicalOrExpression) ||
                                                   binary.IsKind(SyntaxKind.CoalesceExpression):
                return IsUnconditionallyDereferenced(binary.Left, prefixKey);
            case ConditionalAccessExpressionSyntax conditionalAccess:
                return IsUnconditionallyDereferenced(conditionalAccess.Expression, prefixKey);
            case SwitchExpressionSyntax switchExpression:
                return IsUnconditionallyDereferenced(switchExpression.GoverningExpression, prefixKey);
            case IsPatternExpressionSyntax isPattern:
                return IsUnconditionallyDereferenced(isPattern.Expression, prefixKey);
            case MemberAccessExpressionSyntax member:
                if (TryReadContextPath(member.Expression, out var receiverPath) &&
                    string.Equals(receiverPath, prefixKey, StringComparison.Ordinal))
                    return true;
                return IsUnconditionallyDereferenced(member.Expression, prefixKey);
            default:
                foreach (var child in node.ChildNodes())
                    if (IsUnconditionallyDereferenced(child, prefixKey))
                        return true;
                return false;
        }
    }

    private static bool TryReadContextPath(ExpressionSyntax expression, out string path)
    {
        var segments = new List<string>();
        var current = expression;
        while (true)
        {
            while (current is ParenthesizedExpressionSyntax paren)
                current = paren.Expression;
            if (current is IdentifierNameSyntax id && id.Identifier.ValueText == "__context")
            {
                if (segments.Count == 0)
                {
                    path = string.Empty;
                    return false;
                }
                segments.Reverse();
                path = string.Join(".", segments);
                return true;
            }
            if (current is MemberAccessExpressionSyntax member)
            {
                segments.Add(member.Name.Identifier.ValueText);
                current = member.Expression;
                continue;
            }
            path = string.Empty;
            return false;
        }
    }

    private bool ApplyDirectColumn(XElement column)
    {
        if (IsDesignerPreview || directColumns is null || !directColumns.TryGetValue(column, out var entry))
            return false;

        var owner = directColumnOwner!;
        Qualify(owner.NamespaceName);
        column.Name = owner;
        column.SetAttributeValue("DirectSlot", entry.Slot.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private string EmitDirectColumns(string? cellQueue)
    {
        var owner = directColumnOwner!.LocalName;
        var ordered = directColumns!.Values.OrderBy(c => c.Slot).ToArray();
        var profiling = Profiler is not null;
        // Slots are contiguous and shared by every recycled cell in a column.
        // Never retain a row, owner or expression text in the profile.
        var profileSlots = Profiler is not { } profiler ? "" :
            "\n    private static readonly global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Site[] Profile = new[] { " +
            string.Join(", ", ordered.Select(c => profiler.Add(c.BindLine, c.BindColumn,
                c.IsExpression ? "expression" : string.Join(".", c.Steps.Select(s => s.PropertyName)),
                "DataGridTextColumn.Text", "direct-grid"))) + " };";
        var notifyMethod = profiling ? "Notify" : "Refresh";
        var hasExpressions = ordered.Any(c => c.IsExpression);
        var hasExpressionOwners = ordered.Any(c => c.Expression is { OwnerCount: > 0 });
        var numberUsesSpanFormat = ordered.Any(c => c.CachedNumberType is not null) &&
            ordered.Where(c => c.CachedNumberType is not null).All(c => c.UseFormatCache);
        var formatCacheSlots = new int[ordered.Length];
        var formatCacheCount = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            var col = ordered[i];
            formatCacheSlots[i] = col.UseFormatCache && (col.CachedNumberType is null || numberUsesSpanFormat || col.IsExpression)
                ? formatCacheCount++
                : -1;
        }
        var hasFormatCache = formatCacheCount > 0;
        var readCases = new StringBuilder();
        var matchCases = new StringBuilder();
        var depthCases = new StringBuilder();
        var cultureCases = new StringBuilder();
        var numberCases = new StringBuilder();
        var fastNumberCases = new StringBuilder();
        var expressionSlotCases = new StringBuilder();
        for (var colIndex = 0; colIndex < ordered.Length; colIndex++)
        {
            var col = ordered[colIndex];
            var cacheSlot = formatCacheSlots[colIndex];
            var slot = col.Slot.ToString(CultureInfo.InvariantCulture);
            var depth = col.Expression?.OwnerCount ?? col.Steps.Length - 1;
            if (depth > 0)
                depthCases.Append("                    case ").Append(slot).Append(": return ")
                    .Append(depth.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            if (col.CultureSensitive)
                cultureCases.Append("                    case ").Append(slot).AppendLine(": return true;");
            if (col.CachedNumberType is { } number)
            {
                numberCases.Append("            case ").Append(slot).Append(": return new NumberCell<")
                    .Append(number).Append(">(slot, oneTime");
                if (numberUsesSpanFormat)
                    numberCases.Append(", ").Append(cacheSlot.ToString(CultureInfo.InvariantCulture));
                numberCases.AppendLine(");");

                fastNumberCases.Append("            case ").Append(slot).Append(": return new FastNumberCell<")
                    .Append(number).Append(">(slot, oneTime, column");
                if (numberUsesSpanFormat)
                    fastNumberCases.Append(", ").Append(cacheSlot.ToString(CultureInfo.InvariantCulture));
                fastNumberCases.AppendLine(");");
            }
            if (col.IsExpression)
                expressionSlotCases.Append("                    case ").Append(slot).AppendLine(": return true;");

            readCases.Append("                    case ").Append(slot).AppendLine(":");
            readCases.AppendLine("                    {");
            matchCases.Append("                    case ").Append(slot).AppendLine(":");
            if (col.IsExpression)
            {
                EmitExpressionColumnCase(readCases, matchCases, col);
            }
            else
            {
                readCases.Append("                        if (!(item is ").Append(col.RowType).AppendLine(" row)) return string.Empty;");
                var receiver = "row";
                for (var i = 0; i <= depth; i++)
                {
                    var property = col.Steps[i].PropertyName;
                    var index = i.ToString(CultureInfo.InvariantCulture);
                    var result = i == depth ? "v" : "o" + index;
                    var observed = i == 0 ? "source" :
                        "global::System.Threading.Volatile.Read(ref owners[" + (i - 1).ToString(CultureInfo.InvariantCulture) + "])";
                    matchCases.Append("                        if (IsMatch(").Append(observed).Append(", sender, name, ")
                        .Append(CodeGenUtilities.EscapeStringLiteral(property)).Append(")) return ").Append(index).AppendLine(";");
                    readCases.Append("                        var ").Append(result).Append(" = ");
                    if (i < depth)
                    {
                        var type = col.Steps[i].PropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        readCases.Append("firstChange > ").Append(index).Append(" ? (").Append(type)
                            .Append(")cell.GetOwner(").Append(index).Append(") : ");
                    }
                    readCases.Append(receiver).Append('.').Append(CodeGenUtilities.EscapeIdentifier(property)).AppendLine(";");
                    if (i < depth)
                    {
                        readCases.Append("                        if (!cell.Observe(resolved, ").Append(result).AppendLine(")) return string.Empty;");
                        readCases.AppendLine("                        resolved++;");
                    }
                    receiver = result;
                }
            }
            matchCases.AppendLine("                        break;");
            EmitDirectColumnFormat(readCases, col, cacheSlot);
            readCases.AppendLine("                    }");
        }

        var expressionSlotHelper = !hasExpressions ? "" : $$"""

                private static bool IsExpressionSlot(int slot)
                {
                    switch (slot)
                    {
            {{expressionSlotCases}}                    default: return false;
                    }
                }
            """;

        var detachInCatch = hasExpressions ? "cell?.DetachPath(resolved);" : "cell.DetachPath(resolved);";
        var initialMultiField = hasExpressions ? "\n                private InitialMultiBinding initialMulti;" : "";
        var onBindingChangedBody = !hasExpressions
            ? """
                    if (oldBinding == null && newBinding is global::System.Windows.Data.Binding binding)
                        initial = new InitialBinding(binding);
                    else
                    {
                        initial = null;
                        DirectSlot = -1;
                    }
            """
            : """
                    if (oldBinding == null && newBinding is global::System.Windows.Data.Binding binding)
                        initial = new InitialBinding(binding);
                    else if (oldBinding == null && newBinding is global::System.Windows.Data.MultiBinding multi)
                        initialMulti = new InitialMultiBinding(multi);
                    else
                    {
                        initial = null;
                        initialMulti = null;
                        DirectSlot = -1;
                    }
            """;

        var initialMultiClass = !hasExpressions ? "" : """

                private sealed class InitialMultiBinding
                {
                    private readonly string format;
                    private readonly object nullValue;
                    private readonly global::System.Windows.Data.IMultiValueConverter converter;
                    private readonly object parameter;
                    private readonly global::System.Windows.Data.BindingMode mode;
                    private readonly int bindingCount;

                    internal InitialMultiBinding(global::System.Windows.Data.MultiBinding binding)
                    {
                        format = binding.StringFormat;
                        nullValue = binding.TargetNullValue;
                        converter = binding.Converter;
                        parameter = binding.ConverterParameter;
                        mode = binding.Mode;
                        bindingCount = binding.Bindings.Count;
                    }

                    internal bool Matches(global::System.Windows.Data.MultiBinding binding) =>
                        binding.Mode == mode &&
                        binding.StringFormat == format && global::System.Object.ReferenceEquals(binding.TargetNullValue, nullValue) &&
                        binding.Converter == converter && global::System.Object.ReferenceEquals(binding.ConverterParameter, parameter) &&
                        binding.ConverterCulture == null &&
                        !binding.NotifyOnTargetUpdated && !binding.ShouldSerializeFallbackValue() &&
                        !binding.ValidatesOnDataErrors && !binding.ShouldSerializeValidationRules() &&
                        binding.Bindings.Count == bindingCount;
                }
            """;

        var clipboardOverride = !hasExpressions ? "" : $$"""

                // Let WPF raise CopyingCellClipboardContent and honor replacements made
                // by application handlers. Only supply the default expression text.
                private global::System.Windows.Data.Binding expressionClipboard;

                public override global::System.Windows.Data.BindingBase ClipboardContentBinding
                {
                    get
                    {
                        var binding = base.ClipboardContentBinding;
                        if (DirectSlot < 0 || !IsExpressionSlot(DirectSlot) ||
                            !global::System.Object.ReferenceEquals(binding, Binding))
                            return binding;
                        // WPF's temporary clipboard target for an unrealized row does
                        // not inherit the grid's language. Recreate the sealed binding
                        // when the grid's specific culture changes.
                        var culture = UsesCulture(DirectSlot)
                            ? DataGridOwner?.Language?.GetSpecificCulture() ?? global::System.Globalization.CultureInfo.InvariantCulture
                            : null;
                        if (expressionClipboard == null ||
                            !global::System.Object.ReferenceEquals(expressionClipboard.ConverterCulture, culture))
                            expressionClipboard = new global::System.Windows.Data.Binding(".")
                            {
                                Mode = global::System.Windows.Data.BindingMode.OneWay,
                                ConverterCulture = culture,
                                Converter = new ExpressionClipboardConverter(DirectSlot)
                            };
                        return expressionClipboard;
                    }
                    set { base.ClipboardContentBinding = value; }
                }

                private sealed class ExpressionClipboardConverter : global::System.Windows.Data.IValueConverter
                {
                    private readonly int slot;
                    internal ExpressionClipboardConverter(int slot) { this.slot = slot; }
                    public object Convert(object value, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture) => ReadText(null, slot, value, culture, 0{{(profiling ? ", out _" : "")}});
                    public object ConvertBack(object value, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture) => global::System.Windows.Data.Binding.DoNothing;
                }
            """;

        var createCellName = numberCases.Length == 0 ? "new CellText" : "CreateCell";
        var createFastCellName = numberCases.Length == 0 ? "new FastCell" : "CreateFastCell";
        var generateElementBody = !hasExpressions
            ? $$"""
                    if (DirectSlot < 0 || !(Binding is global::System.Windows.Data.Binding binding))
                        return base.GenerateElement(cell, dataItem);
                    if (initial != null)
                    {
                        var matches = initial.Matches(binding);
                        initial = null;
                        if (!matches)
                        {
                            DirectSlot = -1;
                            return base.GenerateElement(cell, dataItem);
                        }
                    }
                    var oneTime = binding.Mode == global::System.Windows.Data.BindingMode.OneTime;
                    var style = ElementStyle;
                    if (style == null && UsesImplicitStyle(cell))
                        return base.GenerateElement(cell, dataItem);
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                    if (CanUseFastCell(style))
                        return {{createFastCellName}}(DirectSlot, oneTime, this);
            #endif
                    var text = {{createCellName}}(DirectSlot, oneTime);
                    ApplyInitialFont(this, text);
                    if (style != null) text.Style = style;
                    return text;
            """
            : $$"""
                    if (DirectSlot < 0)
                        return base.GenerateElement(cell, dataItem);
                    bool oneTime;
                    if (IsExpressionSlot(DirectSlot))
                    {
                        if (!(Binding is global::System.Windows.Data.MultiBinding multi))
                            return base.GenerateElement(cell, dataItem);
                        if (initialMulti != null)
                        {
                            var matches = initialMulti.Matches(multi);
                            initialMulti = null;
                            if (!matches)
                            {
                                DirectSlot = -1;
                                return base.GenerateElement(cell, dataItem);
                            }
                        }
                        oneTime = multi.Mode == global::System.Windows.Data.BindingMode.OneTime;
                    }
                    else
                    {
                        if (!(Binding is global::System.Windows.Data.Binding binding))
                            return base.GenerateElement(cell, dataItem);
                        if (initial != null)
                        {
                            var matches = initial.Matches(binding);
                            initial = null;
                            if (!matches)
                            {
                                DirectSlot = -1;
                                return base.GenerateElement(cell, dataItem);
                            }
                        }
                        oneTime = binding.Mode == global::System.Windows.Data.BindingMode.OneTime;
                    }
                    var style = ElementStyle;
                    if (style == null && UsesImplicitStyle(cell))
                        return base.GenerateElement(cell, dataItem);
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                    if (CanUseFastCell(style))
                        return {{createFastCellName}}(DirectSlot, oneTime, this);
            #endif
                    var text = {{createCellName}}(DirectSlot, oneTime);
                    ApplyInitialFont(this, text);
                    if (style != null) text.Style = style;
                    return text;
            """;

        var observeSlotMethod = !hasExpressionOwners ? "" : """

                    public bool ObserveSlot(int index, object owner)
                    {
                        if (suspended || dirty) return false;
                        if (oneTime || global::System.Object.ReferenceEquals(owners[index], owner)) return true;
                        DetachPath(index);
                        if (suspended || dirty) return false;
                        global::System.Threading.Volatile.Write(ref owners[index], owner);
                        if (owner is global::System.ComponentModel.INotifyPropertyChanged notifier && !ObservedEarlier(index, owner))
                        {
                            if (pathLinks == null) pathLinks = new PropertyLink[owners.Length];
                            if (pathLinks[index] == null) pathLinks[index] = CreateLink();
                            pathLinks[index].Attach(notifier);
                        }
                        return true;
                    }
            """;

        var queueGuard = "#if " + WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol + " && !" + WpfNativeDirectBindingEmitter.TemporarySymbol;
        const string dispatchProfile = WpfNativeDirectBindingEmitter.DispatchProfiler;
        var arrival = profiling ? ", arrival" : "";
        var stamp = profiling ? ", long arrival" : "";
        var batchInterface = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                    , {{cellQueue}}.IUiBatchTarget
            #endif
            """;
        var batchSupport = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                    // UI scopes and worker callbacks have independent lifetimes. A recycled
                    // cell can take a new reservation before the old scope has drained.
                    private int batchToken;
                    private int batchStep;

                    private void QueueBatch(int step)
                    {
                        if (batchToken != 0)
                        {
                            if (step < batchStep) batchStep = step;
                            return;
                        }
                        batchStep = step;
                        batchToken = global::System.Threading.Interlocked.Increment(ref pendingId);
                        if (batchToken == 0) batchToken = global::System.Threading.Interlocked.Increment(ref pendingId);
                        {{cellQueue}}.SharedQueue.EnqueueUiTarget(this, batchToken);
                    }

                    public void CompleteBatch(int token, bool deliver)
                    {
                        if (batchToken != token) return;
                        batchToken = 0;
                        if (deliver) {{notifyMethod}}(batchStep);
                    }
            #endif
            """;
        var batchNotify = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                            if ({{cellQueue}}.SharedQueue.IsBatchActive)
                            {
                                QueueBatch(step);
                                return;
                            }
            #endif
            """;
        var retireBatch = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                        // Rebinding, changing language or delivering a queued worker refresh
                        // reads the whole path, superseding any partial update in this scope.
                        if (batchToken != 0) { batchToken = 0; firstChange = 0; }
            #endif
            """;
        var cellDispatch = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                    private CellDispatch dispatch;

                    private sealed class CellDispatch : {{cellQueue}}.QueueTarget
                    {
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                        private readonly global::System.WeakReference<ICellHost> weak;
                        internal CellDispatch(CellText cell) : base(cell.Dispatcher) => weak = cell.weakSelf;

                        internal override void Complete(int token, bool deliver{{stamp}})
                        {
                            if (weak.TryGetTarget(out var host) && host is CellText cell &&
                                global::System.Threading.Interlocked.CompareExchange(ref cell.pending, 0, token) == token && deliver)
                            {
                                {{(profiling ? dispatchProfile + ".Finish(arrival, true);" : "")}}
                                cell.{{notifyMethod}}();
                            }
                            {{(profiling ? "else " + dispatchProfile + ".Finish(arrival, false);" : "")}}
                        }
            #else
                        private readonly global::System.WeakReference<CellText> weak;
                        internal CellDispatch(CellText cell) : base(cell.Dispatcher) => weak = cell.weakSelf;

                        internal override void Complete(int token, bool deliver{{stamp}})
                        {
                            if (weak.TryGetTarget(out var cell) &&
                                global::System.Threading.Interlocked.CompareExchange(ref cell.pending, 0, token) == token && deliver)
                            {
                                {{(profiling ? dispatchProfile + ".Finish(arrival, true);" : "")}}
                                cell.{{notifyMethod}}();
                            }
                            {{(profiling ? "else " + dispatchProfile + ".Finish(arrival, false);" : "")}}
                        }
            #endif
                    }
            #endif
            """;
        var fastCellDispatch = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                    private FastCellDispatch dispatch;

                    private sealed class FastCellDispatch : {{cellQueue}}.QueueTarget
                    {
                        private readonly global::System.WeakReference<ICellHost> weak;
                        internal FastCellDispatch(FastCell cell) : base(cell.Dispatcher) => weak = cell.weakSelf;

                        internal override void Complete(int token, bool deliver{{stamp}})
                        {
                            if (weak.TryGetTarget(out var host) && host is FastCell cell &&
                                global::System.Threading.Interlocked.CompareExchange(ref cell.pending, 0, token) == token && deliver)
                            {
                                {{(profiling ? dispatchProfile + ".Finish(arrival, true);" : "")}}
                                cell.{{notifyMethod}}();
                            }
                            {{(profiling ? "else " + dispatchProfile + ".Finish(arrival, false);" : "")}}
                        }
                    }
            #endif
            """;
        var queuePost = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                        try
                        {
                            if (dispatch == null) dispatch = new CellDispatch(this);
                            dispatch.Post(Dispatcher, token{{arrival}});
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                            throw;
                        }
            #else
            """;
        var fastQueuePost = cellQueue is null ? "" : $$"""
            {{queueGuard}}
                        try
                        {
                            if (dispatch == null) dispatch = new FastCellDispatch(this);
                            dispatch.Post(Dispatcher, token{{arrival}});
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                            throw;
                        }
            #else
            """;
        var fastWriteBlock = profiling
            ? """
                                var sample = currentRow == null ? Profile[slot].Begin() : Profile[slot].Begin(this, global::System.Windows.Controls.TextBlock.TextProperty);
                                try
                                {
                                    var next = ReadText(this, slot, currentRow, cachedCulture, firstChange, out sample.Failed);
                                    firstChange = 0; // A reentrant change may affect a different owner.
                                    if (!suspended && !dirty && SetText(next)) sample.Wrote = true;
                                }
                                catch { sample.Failed = true; throw; }
                                finally { sample.End(); }
            """
            : """
                                var next = ReadText(this, slot, currentRow, cachedCulture, firstChange);
                                firstChange = 0; // A reentrant change may affect a different owner.
                                if (!suspended && !dirty) SetText(next);
            """;
        var postRefresh = profiling ? $$"""
                        {{dispatchProfile}}.Schedule(Dispatcher, deliver =>
                        {
                            var active = global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token) == token && deliver;
                            {{dispatchProfile}}.Finish(arrival, active);
                            if (active) Notify();
                        });
            """ : $$"""
                        global::System.Action cb = () =>
                        {
                            if (global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token) == token) {{notifyMethod}}();
                        };
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, cb);
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                            throw;
                        }
                        op.Aborted += (_, __) => global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
            """;

        return $$"""
            public sealed class {{owner}} : global::System.Windows.Controls.DataGridTextColumn
            {
                public int DirectSlot { get; set; } = -1;{{profileSlots}}

                private static bool IsMatch(object owner, object sender, string name, string property)
                {
                    return global::System.Object.ReferenceEquals(owner, sender) &&
                        (string.IsNullOrEmpty(name) || string.Equals(name, property, global::System.StringComparison.OrdinalIgnoreCase));
                }

                private static int ChangedStep(int slot, object source, object[] owners, object sender, string name)
                {
                    switch (slot)
                    {
            {{matchCases}}                    }
                    return -1;
                }

                private static int PathDepth(int slot)
                {
                    switch (slot)
                    {
            {{depthCases}}                    default: return 0;
                    }
                }

                private static bool UsesCulture(int slot)
                {
                    switch (slot)
                    {
            {{cultureCases}}                    default: return false;
                    }
                }{{expressionSlotHelper}}

                private static bool CanRecover(global::System.Exception error) =>
                    !(error is global::System.OutOfMemoryException || error is global::System.StackOverflowException ||
                        error is global::System.AccessViolationException || error is global::System.OperationCanceledException);

            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                private interface ICellHost
                {
                    object GetOwner(int index);
                    bool Observe(int index, object owner);{{(hasExpressionOwners ? "\n        bool ObserveSlot(int index, object owner);" : "")}}
                    void DetachPath(int index);
                    void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args);
                }

                private static string ReadText(ICellHost cell, int slot, object item, global::System.Globalization.CultureInfo culture, int firstChange{{(profiling ? ", out bool failed" : "")}})
            #else
                private static string ReadText(CellText cell, int slot, object item, global::System.Globalization.CultureInfo culture, int firstChange{{(profiling ? ", out bool failed" : "")}})
            #endif
                {{{(profiling ? " failed = false;" : "")}}
                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder))
                        return string.Empty;
                    var resolved = 0;
                    try
                    {
                        switch (slot)
                        {
            {{readCases}}                        default: return string.Empty;
                        }
                    }
                    catch (global::System.Exception error) when (CanRecover(error))
                    {
                        // Retain the owner whose getter failed so a later change
                        // can recover, but drop the now-unreachable descendants.
                        {{(profiling ? "failed = true; " : "")}}{{detachInCatch}}
                        return string.Empty;
                    }
                }

                private static void ApplyInitialFont(global::System.Windows.Controls.DataGridTextColumn column, global::System.Windows.Controls.TextBlock text)
                {
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontFamilyProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontFamily = column.FontFamily;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontSizeProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontSize = column.FontSize;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontStyleProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontStyle = column.FontStyle;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontWeightProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontWeight = column.FontWeight;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, ForegroundProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.Foreground = column.Foreground;
                }

                private InitialBinding initial;{{initialMultiField}}

                protected override void OnBindingChanged(global::System.Windows.Data.BindingBase oldBinding,
                    global::System.Windows.Data.BindingBase newBinding)
                {
                    // The generated reader and receiver guard describe only the
                    // original XAML binding. Let WPF rebuild cells for a replacement.
            {{onBindingChangedBody}}
                    base.OnBindingChanged(oldBinding, newBinding);
                }

                // Application code can customize the binding in place before
                // the first display. Check once per column.
                private sealed class InitialBinding
                {
                    private readonly global::System.Windows.PropertyPath path;
                    private readonly string pathText;
                    private readonly object[] pathParameters;
                    private readonly string format;
                    private readonly object nullValue;
                    private readonly global::System.Windows.Data.IValueConverter converter;
                    private readonly object parameter;
                    private readonly global::System.Windows.Data.BindingMode mode;

                    internal InitialBinding(global::System.Windows.Data.Binding binding)
                    {
                        path = binding.Path;
                        pathText = path?.Path;
                        if (path != null)
                        {
                            pathParameters = new object[path.PathParameters.Count];
                            path.PathParameters.CopyTo(pathParameters, 0);
                        }
                        format = binding.StringFormat;
                        nullValue = binding.TargetNullValue;
                        converter = binding.Converter;
                        parameter = binding.ConverterParameter;
                        mode = binding.Mode;
                    }

                    private bool MatchesPath(global::System.Windows.PropertyPath current)
                    {
                        if (path == null || path != current || path.Path != pathText ||
                            path.PathParameters.Count != pathParameters.Length) return false;
                        for (var i = 0; i < pathParameters.Length; i++)
                            if (!global::System.Object.ReferenceEquals(path.PathParameters[i], pathParameters[i])) return false;
                        return true;
                    }

                    internal bool Matches(global::System.Windows.Data.Binding binding) =>
                        MatchesPath(binding.Path) && binding.Mode == mode &&
                        binding.StringFormat == format && global::System.Object.ReferenceEquals(binding.TargetNullValue, nullValue) &&
                        binding.Converter == converter && global::System.Object.ReferenceEquals(binding.ConverterParameter, parameter) &&
                        binding.ConverterCulture == null && binding.Source == null &&
                        binding.ElementName == null && binding.RelativeSource == null && binding.XPath == null &&
                        !binding.IsAsync && !binding.NotifyOnTargetUpdated && !binding.ShouldSerializeFallbackValue() &&
                        !binding.ValidatesOnDataErrors && !binding.ShouldSerializeValidationRules() &&
                        UsesDataContext(binding);

                    private static bool UsesDataContext(global::System.Windows.Data.Binding binding)
                    {
                        // Binding.Source returns null for both an explicit null
                        // and an unset source. Seal once on a disconnected target
                        // so WPF resolves the difference without reading a row.
                        var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                        var probe = new global::System.Windows.FrameworkContentElement { DataContext = disconnected };
                        var tag = global::System.Windows.FrameworkContentElement.TagProperty;
                        var expression = probe.SetBinding(tag, binding) as global::System.Windows.Data.BindingExpression;
                        var usesContext = global::System.Object.ReferenceEquals(expression?.DataItem, disconnected);
                        global::System.Windows.Data.BindingOperations.ClearBinding(probe, tag);
                        return usesContext;
                    }
                }{{initialMultiClass}}{{clipboardOverride}}

                protected override global::System.Windows.FrameworkElement GenerateElement(
                    global::System.Windows.Controls.DataGridCell cell, object dataItem)
                {
            {{generateElementBody}}
                }

                private static bool UsesImplicitStyle(global::System.Windows.Controls.DataGridCell cell)
                {
                    // Explicit ElementStyle=null permits implicit TextBlock styles. A
                    // derived cell would not pick those up, so let WPF create its TextBlock.
                    // TryFindResource also exposes the theme's plain NoWrap/None defaults.
                    if (!(cell?.TryFindResource(typeof(global::System.Windows.Controls.TextBlock)) is global::System.Windows.Style style))
                        return false;
                    if (style.BasedOn != null || style.Triggers.Count != 0 || style.Resources.Count != 0)
                        return true;
                    foreach (var item in style.Setters)
                    {
                        if (!(item is global::System.Windows.Setter setter)) return true;
                        if (setter.Property == global::System.Windows.Controls.TextBlock.TextWrappingProperty &&
                            global::System.Object.Equals(setter.Value, global::System.Windows.TextWrapping.NoWrap)) continue;
                        if (setter.Property == global::System.Windows.Controls.TextBlock.TextTrimmingProperty &&
                            global::System.Object.Equals(setter.Value, global::System.Windows.TextTrimming.None)) continue;
                        return true;
                    }
                    return false;
                }

            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                private bool CanUseFastCell(global::System.Windows.Style style)
                {
                    // A price tick must still remeasure the column when its width follows the text.
                    if (!IsReadOnly || Width.IsAuto || Width.IsSizeToCells) return false;
                    if (style == null || global::System.Object.ReferenceEquals(style, DefaultElementStyle))
                        return true;
                    // Compact <Column> elements attach a default vertical-centering style based on DefaultElementStyle.
                    if (global::System.Object.ReferenceEquals(style.BasedOn, DefaultElementStyle) &&
                        style.Triggers.Count == 0 &&
                        style.Resources.Count == 0 &&
                        style.Setters.Count == 1 &&
                        style.Setters[0] is global::System.Windows.Setter setter &&
                        setter.TargetName == null &&
                        setter.Property == global::System.Windows.FrameworkElement.VerticalAlignmentProperty &&
                        setter.Value is global::System.Windows.VerticalAlignment alignment &&
                        alignment == global::System.Windows.VerticalAlignment.Center)
                        return true;
                    return false;
                }

                protected override void RefreshCellContent(global::System.Windows.FrameworkElement element, string propertyName)
                {
                    if (element is global::System.Windows.Controls.DataGridCell cell && cell.Content is FastCell fastCell)
                    {
                        if (propertyName == "FontFamily" || propertyName == "FontSize" ||
                            propertyName == "FontStyle" || propertyName == "FontWeight" ||
                            propertyName == "Foreground")
                        {
                            fastCell.SyncFont(this, propertyName);
                            return;
                        }
                        if (propertyName == "ElementStyle")
                        {
                            if (!CanUseFastCell(ElementStyle) || (ElementStyle == null && UsesImplicitStyle(cell)))
                                cell.Content = GenerateElement(cell, cell.DataContext);
                            else
                                fastCell.SyncMargin(ElementStyle);
                            return;
                        }
                        if (propertyName == "Binding" || propertyName == "IsReadOnly")
                        {
                            cell.Content = GenerateElement(cell, cell.DataContext);
                            return;
                        }
                    }
                    base.RefreshCellContent(element, propertyName);
                }

            {{WpfPropertyLinkEmitter.Emit("    ", "ICellHost")}}
            #else
            {{WpfPropertyLinkEmitter.Emit("    ", "CellText")}}
            #endif

            {{(numberCases.Length == 0 ? "" : EmitNumberCell(numberCases, numberUsesSpanFormat))}}{{(hasFormatCache ? EmitFormatCache(formatCacheCount) : "")}}
                private {{(numberCases.Length == 0 ? "sealed " : "")}}class CellText : global::System.Windows.Controls.TextBlock
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                    , ICellHost
            #endif
            {{batchInterface}}
                {
                    private readonly int slot;
                    private readonly bool usesCulture;
                    private readonly bool oneTime;
                    private readonly object[] owners;
                    private volatile global::System.ComponentModel.INotifyPropertyChanged source;
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                    private global::System.WeakReference<ICellHost> weakSelf;
            #else
                    private global::System.WeakReference<CellText> weakSelf;
            #endif
                    private PropertyLink rowLink;
                    private PropertyLink[] pathLinks;
                    private object currentRow;
                    private global::System.Globalization.CultureInfo cachedCulture;
                    private bool suspended;
                    private bool rebind;
                    private bool updating;
                    private bool dirty;
                    private int pending;
                    private int pendingId;
            {{cellDispatch}}
            {{batchSupport}}

                    static CellText()
                    {
                        LanguageProperty.OverrideMetadata(typeof(CellText),
                            new global::System.Windows.FrameworkPropertyMetadata(OnLanguageChanged));
                        // WPF suppresses DataContextChanged for DisconnectedSource
                        // during recycling. Observe the property itself to detach immediately.
                        DataContextProperty.OverrideMetadata(typeof(CellText),
                            new global::System.Windows.FrameworkPropertyMetadata(OnDataContextChanged));
                    }

                    private static void OnLanguageChanged(global::System.Windows.DependencyObject d,
                        global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (CellText)d;
                        cell.cachedCulture = null;
                        if (cell.currentRow != null) cell.Refresh();
                    }

                    internal CellText(int slot, bool oneTime)
                    {
                        this.slot = slot;
                        usesCulture = UsesCulture(slot);
                        this.oneTime = oneTime;
                        var depth = oneTime ? 0 : PathDepth(slot);
                        if (depth != 0) owners = new object[depth];
                        // A binding owns Text even when its first value is empty.
                        Text = string.Empty;
                        if (!oneTime)
                        {
                            Unloaded += OnUnloaded;
                            Loaded += OnLoaded;
                        }
                    }

                    protected override void OnInitialized(global::System.EventArgs e)
                    {
                        // Wait for both DataContext and Language to be inherited.
                        // ElementStyle can also supply either property.
                        BindRow();
                        base.OnInitialized(e);
                    }

                    private static void OnDataContextChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (CellText)d;
                        if (cell.IsInitialized && !cell.suspended) cell.BindRow();
                    }

                    private void BindRow()
                    {
                        rebind = true;
                        Refresh();
                    }

                    private void UpdateSource()
                    {
                        rebind = false;
                        var row = suspended ? null : DataContext;
                        if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))
                            row = null;
                        if (global::System.Object.ReferenceEquals(currentRow, row)) return;
                        DetachSource();
                        currentRow = null;
                        if (rebind) return;
                        currentRow = row;
                        source = oneTime ? null : row as global::System.ComponentModel.INotifyPropertyChanged;
                        if (source != null)
                        {
                            if (rowLink == null) rowLink = CreateLink();
                            rowLink.Attach(source);
                        }
                    }

                    private PropertyLink CreateLink()
                    {
            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                        if (weakSelf == null) weakSelf = new global::System.WeakReference<ICellHost>(this);
            #else
                        if (weakSelf == null) weakSelf = new global::System.WeakReference<CellText>(this);
            #endif
                        return new PropertyLink(weakSelf);
                    }

                    // A path can revisit the same instance. Subscribe once while
                    // matching notifications against every position it occupies.
                    private bool ObservedEarlier(int index, object owner)
                    {
                        if (global::System.Object.ReferenceEquals(source, owner)) return true;
                        for (var i = 0; i < index; i++)
                            if (global::System.Object.ReferenceEquals(owners[i], owner)) return true;
                        return false;
                    }

                    public object GetOwner(int index) => owners[index];

                    public bool Observe(int index, object owner)
                    {
                        if (suspended || dirty) return false;
                        if (oneTime || global::System.Object.ReferenceEquals(owners[index], owner)) return owner != null;
                        DetachPath(index);
                        if (suspended || dirty) return false;
                        global::System.Threading.Volatile.Write(ref owners[index], owner);
                        if (owner is global::System.ComponentModel.INotifyPropertyChanged notifier && !ObservedEarlier(index, owner))
                        {
                            if (pathLinks == null) pathLinks = new PropertyLink[owners.Length];
                            if (pathLinks[index] == null) pathLinks[index] = CreateLink();
                            pathLinks[index].Attach(notifier);
                        }
                        return owner != null;
                    }{{observeSlotMethod}}

                    public void DetachPath(int index)
                    {
                        if (owners == null) return;
                        for (var i = owners.Length - 1; i >= index; i--)
                        {
                            global::System.Threading.Volatile.Write(ref owners[i], null);
                            if (pathLinks != null) pathLinks[i]?.Detach();
                        }
                    }

                    private void DetachSource()
                    {
                        {{(profiling ? "Profile[slot].Forget(this);\n            " : "")}}DetachPath(0);
                        source = null;
                        rowLink?.Detach();
                        global::System.Threading.Interlocked.Exchange(ref pending, 0);
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        if (suspended || !global::System.Object.ReferenceEquals(currentRow, DataContext))
                        {
                            suspended = false;
                            BindRow();
                        }
                    }

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        suspended = true;
                        BindRow();
                    }

                    // WPF retains the displayed value while it recycles a row.
                    // Only the row's own sentinel identifies this transition. A
                    // null item or an explicit disconnect must still clear Text.
                    private bool IsRecycling()
                    {
                        var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                        return global::System.Object.ReferenceEquals(DataContext, disconnected) &&
                            global::System.Windows.DependencyPropertyHelper.GetValueSource(this, DataContextProperty).BaseValueSource ==
                                global::System.Windows.BaseValueSource.Inherited &&
                            global::System.Object.ReferenceEquals(
                                global::System.Windows.Controls.DataGridRow.GetRowContainingElement(this)?.Item, disconnected);
                    }

                    public void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (sender == null) return;
                        if (Dispatcher.CheckAccess())
                        {
                            var step = ChangedStep(slot, source, owners, sender, args?.PropertyName);
                            if (step < 0) return;
            {{batchNotify}}
                            // WPF keeps the existing ancestors when only a child
                            // notifies on the UI thread. Cycles use the first match.
                            {{notifyMethod}}(step);
                            return;
                        }
                        if (args == null || args.GetType() == typeof(global::System.ComponentModel.PropertyChangedEventArgs))
                        {
                            if (ChangedStep(slot, source, owners, sender, args?.PropertyName) < 0) return;
                        }
                        var token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        if (token == 0) token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        {{(profiling ? "var arrival = " + dispatchProfile + ".Arrive();" : "")}}
                        if (global::System.Threading.Interlocked.CompareExchange(ref pending, token, 0) != 0) {{(profiling ? "{ " + dispatchProfile + ".Merge(arrival); return; }" : "return;")}}
                        PostRefresh(token{{arrival}});
                    }

                    // Only a worker that claimed this cell needs a callback closure.
                    private void PostRefresh(int token{{stamp}})
                    {
            {{queuePost}}
            {{postRefresh}}
            {{(cellQueue is null ? "" : "#endif")}}
                    }

                    {{(profiling ? "private void Notify(int step = 0) { Profile[slot].Notify(); Refresh(step); }\n        " : "")}}private void Refresh(int firstChange = 0)
                    {
            {{retireBatch}}
                        if (updating)
                        {
                            dirty = true;
                            return;
                        }
                        // A queued worker may have replaced any owner. A UI
                        // notification can drain that work by rereading the row.
                        if (global::System.Threading.Volatile.Read(ref pending) != 0)
                        {
                            global::System.Threading.Interlocked.Exchange(ref pending, 0);
                            firstChange = 0;
                        }
                        updating = true;
                        try
                        {
                            do
                            {
                                dirty = false;
                                // A model can change DataContext even inside its
                                // event accessor. Finish the current subscription
                                // before starting the next one.
                                if (rebind)
                                {
                                    firstChange = 0;
                                    UpdateSource();
                                }
                                if (suspended || dirty) continue;
                                // Detach every old listener first. Reusing the same
                                // label then requires no Text change or remeasure.
                                if (currentRow == null && IsRecycling()) continue;
                                if (usesCulture && cachedCulture == null)
                                {
                                    var lang = Language;
                                    cachedCulture = lang != null ? lang.GetSpecificCulture() : global::System.Globalization.CultureInfo.InvariantCulture;
                                }
                                {{(profiling ? "var sample = currentRow == null ? Profile[slot].Begin() : Profile[slot].Begin(this, TextProperty); try {\n                    " : "")}}var next = ReadText(this, slot, currentRow, cachedCulture, firstChange{{(profiling ? ", out sample.Failed" : "")}});
                                firstChange = 0; // A reentrant change may affect a different owner.
                                if (!suspended && !dirty && !string.Equals(Text, next, global::System.StringComparison.Ordinal))
                                    {{(profiling ? "{ Text = next; sample.Wrote = true; }\n                    } catch { sample.Failed = true; throw; } finally { sample.End(); }" : "Text = next;")}}
                            }
                            while (dirty);
                        }
                        finally { updating = false; }
                    }
                }

            #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
            {{(fastNumberCases.Length == 0 ? "" : EmitFastNumberCell(fastNumberCases, numberUsesSpanFormat))}}
                // Keep only short labels, only on this column. A one-off price pays no
                // DrawingGroup creation cost. A second appearance earns a cached drawing.
                private DrawingSlot[] drawings;

                private struct DrawingSlot
                {
                    internal int CandidateHash;
                    internal uint LastUse;
                    internal LabelDrawing Ready;
                }

                private sealed class LabelDrawing
                {
                    internal string Text;
                    internal global::System.Windows.Media.Typeface Typeface;
                    internal global::System.Windows.Media.Brush Foreground;
                    internal global::System.Globalization.CultureInfo Culture;
                    internal global::System.Windows.Size Size;
                    internal global::System.Windows.FlowDirection Direction;
                    internal global::System.Windows.Media.TextFormattingMode Mode;
                    internal double FontSize;
                    internal double Dpi;
                    internal global::System.Windows.Media.DrawingGroup Content;
                }

                private {{(numberCases.Length == 0 ? "sealed " : "")}}class FastCell : global::System.Windows.FrameworkElement, ICellHost
            {{batchInterface}}
                {
                    private readonly int slot;
                    private readonly bool usesCulture;
                    private readonly bool oneTime;
                    private readonly object[] owners;
                    private volatile global::System.ComponentModel.INotifyPropertyChanged source;
                    private global::System.WeakReference<ICellHost> weakSelf;
                    private PropertyLink rowLink;
                    private PropertyLink[] pathLinks;
                    private object currentRow;
                    private global::System.Globalization.CultureInfo cachedCulture;
                    private string currentText = string.Empty;
                    private global::System.Windows.Media.FontFamily fontFamily;
                    private global::System.Windows.FontStyle fontStyle;
                    private global::System.Windows.FontWeight fontWeight;
                    private global::System.Windows.FontStretch fontStretch;
                    private double fontSize;
                    private global::System.Windows.Media.Brush foreground;
                    private global::System.Windows.Media.Typeface typeface;
                    private readonly DrawingSlot[] renderCache;
                    [global::System.ThreadStatic] private static uint drawingClock;
                    private double cachedLineHeight;
                    private double cachedLineHeightDpi;
                    private bool measuresContent;
                    private bool suspended;
                    private bool rebind;
                    private bool updating;
                    private bool dirty;
                    private int pending;
                    private int pendingId;
            {{fastCellDispatch}}
            {{batchSupport}}

                    static FastCell()
                    {
                        LanguageProperty.OverrideMetadata(typeof(FastCell),
                            new global::System.Windows.FrameworkPropertyMetadata(OnLanguageChanged));
                        // WPF suppresses DataContextChanged for DisconnectedSource
                        // during recycling. Observe the property itself to detach immediately.
                        DataContextProperty.OverrideMetadata(typeof(FastCell),
                            new global::System.Windows.FrameworkPropertyMetadata(OnDataContextChanged));
                    }

                    private static void OnLanguageChanged(global::System.Windows.DependencyObject d,
                        global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (FastCell)d;
                        cell.cachedCulture = null;
                        if (cell.currentRow != null) cell.Refresh();
                        cell.InvalidateVisual();
                    }

                    internal FastCell(int slot, bool oneTime, global::System.Windows.Controls.DataGridTextColumn column)
                    {
                        var owner = ({{owner}})column;
                        renderCache = owner.drawings ?? (owner.drawings = new DrawingSlot[128]);
                        this.slot = slot;
                        usesCulture = UsesCulture(slot);
                        this.oneTime = oneTime;
                        var depth = oneTime ? 0 : PathDepth(slot);
                        if (depth != 0) owners = new object[depth];
                        ClipToBounds = true;
                        SyncMargin(column.ElementStyle);
                        SyncFont(column, null);
                        if (!oneTime)
                        {
                            Unloaded += OnUnloaded;
                            Loaded += OnLoaded;
                        }
                    }

                    internal void SyncMargin(global::System.Windows.Style style)
                    {
                        if (style == null) ClearValue(MarginProperty);
                        else Margin = new global::System.Windows.Thickness(2d, 0d, 2d, 0d);
                    }

                    internal void SyncFont(global::System.Windows.Controls.DataGridTextColumn column, string changed)
                    {
                        // Match DataGridTextColumn: a font size change must not clear a
                        // foreground (or other local property) set directly on the cell.
                        var initial = changed == null;
                        if (initial || changed == "FontFamily")
                            SyncValue(column, FontFamilyProperty, global::System.Windows.Documents.TextElement.FontFamilyProperty, initial);
                        if (initial || changed == "FontSize")
                            SyncValue(column, FontSizeProperty, global::System.Windows.Documents.TextElement.FontSizeProperty, initial);
                        if (initial || changed == "FontStyle")
                            SyncValue(column, FontStyleProperty, global::System.Windows.Documents.TextElement.FontStyleProperty, initial);
                        if (initial || changed == "FontWeight")
                            SyncValue(column, FontWeightProperty, global::System.Windows.Documents.TextElement.FontWeightProperty, initial);
                        if (initial || changed == "Foreground")
                            SyncValue(column, ForegroundProperty, global::System.Windows.Documents.TextElement.ForegroundProperty, initial);
                        if (initial) UpdateFontCache(false);
                    }

                    private void SyncValue(global::System.Windows.Controls.DataGridTextColumn column,
                        global::System.Windows.DependencyProperty from, global::System.Windows.DependencyProperty to, bool initial)
                    {
                        if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, from).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                            SetValue(to, column.GetValue(from));
                        else if (!initial)
                            ClearValue(to);
                    }

                    protected override void OnPropertyChanged(global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        base.OnPropertyChanged(e);
                        var dp = e.Property;
                        if (dp == global::System.Windows.Documents.TextElement.FontFamilyProperty ||
                            dp == global::System.Windows.Documents.TextElement.FontSizeProperty ||
                            dp == global::System.Windows.Documents.TextElement.FontStyleProperty ||
                            dp == global::System.Windows.Documents.TextElement.FontWeightProperty ||
                            dp == global::System.Windows.Documents.TextElement.FontStretchProperty ||
                            dp == global::System.Windows.Documents.TextElement.ForegroundProperty)
                        {
                            UpdateFontCache(IsInitialized);
                        }
                        else if (dp == global::System.Windows.Media.TextOptions.TextFormattingModeProperty ||
                                 dp == FlowDirectionProperty)
                            InvalidateVisual();
                    }

                    private void UpdateFontCache(bool invalidateMeasure)
                    {
                        var nextFamily = global::System.Windows.Documents.TextElement.GetFontFamily(this) ?? global::System.Windows.SystemFonts.MessageFontFamily;
                        var nextStyle = global::System.Windows.Documents.TextElement.GetFontStyle(this);
                        var nextWeight = global::System.Windows.Documents.TextElement.GetFontWeight(this);
                        var nextStretch = global::System.Windows.Documents.TextElement.GetFontStretch(this);
                        var nextSize = global::System.Windows.Documents.TextElement.GetFontSize(this);
                        var nextForeground = global::System.Windows.Documents.TextElement.GetForeground(this);
                        var metricsChanged = !global::System.Object.Equals(fontFamily, nextFamily) ||
                            fontStyle != nextStyle ||
                            fontWeight != nextWeight ||
                            fontStretch != nextStretch ||
                            fontSize != nextSize;
                        var brushChanged = !global::System.Object.ReferenceEquals(foreground, nextForeground);
                        if (!metricsChanged && !brushChanged && typeface != null) return;
                        fontFamily = nextFamily;
                        fontStyle = nextStyle;
                        fontWeight = nextWeight;
                        fontStretch = nextStretch;
                        fontSize = nextSize;
                        foreground = nextForeground;
                        if (metricsChanged || typeface == null)
                        {
                            typeface = new global::System.Windows.Media.Typeface(
                                fontFamily, fontStyle, fontWeight, fontStretch);
                            cachedLineHeight = 0d;
                            if (invalidateMeasure) InvalidateMeasure();
                        }
                        InvalidateVisual();
                    }

                    private global::System.Globalization.CultureInfo ResolveCulture()
                    {
                        if (cachedCulture == null)
                        {
                            var lang = Language;
                            cachedCulture = lang != null ? lang.GetSpecificCulture() : global::System.Globalization.CultureInfo.InvariantCulture;
                        }
                        return cachedCulture;
                    }

                    private double GetLineHeight()
                    {
                        var dpi = global::System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
                        if (cachedLineHeight > 0d && cachedLineHeightDpi == dpi) return cachedLineHeight;
                        if (typeface == null) UpdateFontCache(false);
                        var height = fontSize * fontFamily.LineSpacing;
                        if (double.IsNaN(height) || double.IsInfinity(height) || height <= 0d)
                        {
                            var sample = new global::System.Windows.Media.FormattedText(
                                "Ay",
                                ResolveCulture(),
                                FlowDirection,
                                typeface,
                                fontSize,
                                foreground,
                                dpi);
                            height = sample.Height;
                        }
                        cachedLineHeight = height;
                        cachedLineHeightDpi = dpi;
                        return height;
                    }

                    protected override global::System.Windows.Size MeasureOverride(global::System.Windows.Size availableSize)
                    {
                        var height = GetLineHeight();
                        if (!double.IsInfinity(availableSize.Height) && height > availableSize.Height)
                            height = availableSize.Height;
                        if (!double.IsInfinity(availableSize.Width))
                            return new global::System.Windows.Size(availableSize.Width, height);
                        // A realized column can switch to Auto or SizeToCells. Its first
                        // unconstrained measure makes subsequent text part of layout.
                        measuresContent = true;
                        if (string.IsNullOrEmpty(currentText))
                            return new global::System.Windows.Size(0d, height);
                        if (typeface == null) UpdateFontCache(false);
                        var formatted = new global::System.Windows.Media.FormattedText(
                            currentText,
                            cachedCulture ?? ResolveCulture(),
                            FlowDirection,
                            typeface,
                            fontSize,
                            foreground,
                            null,
                            global::System.Windows.Media.TextOptions.GetTextFormattingMode(this),
                            global::System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip);
                        formatted.MaxLineCount = 1;
                        return new global::System.Windows.Size(formatted.WidthIncludingTrailingWhitespace, height);
                    }

                    protected override void OnRender(global::System.Windows.Media.DrawingContext dc)
                    {
                        var text = currentText;
                        if (string.IsNullOrEmpty(text)) return;
                        var size = RenderSize;
                        if (size.Width <= 0d || size.Height <= 0d) return;
                        if (typeface == null) UpdateFontCache(false);
                        if (foreground == null) return;
                        var culture = cachedCulture ?? ResolveCulture();
                        var direction = FlowDirection;
                        var mode = global::System.Windows.Media.TextOptions.GetTextFormattingMode(this);
                        var dpi = global::System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
                        var admit = -1;
                        // Skip mutable brushes and avoid retaining image/visual resources.
                        // Keep only a fingerprint until a label repeats. Probing alternate
                        // slots lets common labels share a bucket without evicting each other.
                        if (text.Length <= 64 && foreground is global::System.Windows.Media.SolidColorBrush && foreground.IsFrozen)
                        {
                            var hash = text.GetHashCode();
                            var candidate = hash | 1;
                            var index = hash & (renderCache.Length - 1);
                            var step = (hash >> 16) | 1;
                            var stamp = unchecked(++drawingClock);
                            var replace = index;
                            uint oldest = 0;
                            for (var probe = 0; ; probe++)
                            {
                                ref var entry = ref renderCache[index];
                                var hit = entry.Ready;
                                if (hit != null && hit.Text == text && hit.Size == size &&
                                    hit.FontSize == fontSize && hit.Dpi == dpi && hit.Mode == mode &&
                                    hit.Direction == direction && hit.Typeface.Equals(typeface) &&
                                    global::System.Object.ReferenceEquals(hit.Foreground, foreground) &&
                                    global::System.Object.ReferenceEquals(hit.Culture, culture))
                                {
                                    entry.LastUse = stamp;
                                    dc.DrawDrawing(hit.Content);
                                    return;
                                }
                                if (entry.CandidateHash == candidate)
                                {
                                    entry.CandidateHash = 0;
                                    entry.LastUse = stamp;
                                    admit = index;
                                    break;
                                }
                                // A long scroll fills every slot with one-off prices.
                                // Always replacing the last probe lets two recurring
                                // prices evict one another before either can repeat.
                                var empty = entry.CandidateHash == 0 && hit == null;
                                var age = unchecked(stamp - entry.LastUse);
                                if (empty || age > oldest)
                                {
                                    oldest = age;
                                    replace = index;
                                }
                                if (empty || probe == 7)
                                {
                                    renderCache[replace].CandidateHash = candidate;
                                    renderCache[replace].LastUse = stamp;
                                    break;
                                }
                                index = (index + step) & (renderCache.Length - 1);
                            }
                        }
                        var formatted = new global::System.Windows.Media.FormattedText(
                            text, culture, direction, typeface, fontSize, foreground, null, mode, dpi);
                        formatted.MaxLineCount = 1;
                        formatted.MaxTextWidth = size.Width;
                        formatted.Trimming = global::System.Windows.TextTrimming.CharacterEllipsis;
                        var y = (size.Height - formatted.Height) * 0.5d;
                        var origin = new global::System.Windows.Point(0d, y);
                        if (admit < 0)
                        {
                            DrawLabel(dc, formatted, origin);
                            return;
                        }
                        var content = new global::System.Windows.Media.DrawingGroup();
                        using (var target = content.Open()) DrawLabel(target, formatted, origin);
                        if (content.CanFreeze)
                        {
                            content.Freeze();
                            renderCache[admit].Ready = new LabelDrawing
                            {
                                Text = text, Typeface = typeface, Foreground = foreground, Culture = culture,
                                Size = size, Direction = direction, Mode = mode, FontSize = fontSize, Dpi = dpi, Content = content
                            };
                        }
                        dc.DrawDrawing(content);
                    }

                    private static void DrawLabel(global::System.Windows.Media.DrawingContext dc,
                        global::System.Windows.Media.FormattedText text, global::System.Windows.Point origin)
                    {
                        // FormattedText has already laid out right-to-left glyphs. Undo
                        // FrameworkElement's layout mirror when drawing those glyphs.
                        var rtl = text.FlowDirection == global::System.Windows.FlowDirection.RightToLeft;
                        if (rtl)
                            dc.PushTransform(new global::System.Windows.Media.ScaleTransform(-1d, 1d, text.MaxTextWidth * 0.5d, 0d));
                        dc.DrawText(text, origin);
                        if (rtl) dc.Pop();
                    }

                    protected override global::System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
                        new FastCellPeer(this);

                    private sealed class FastCellPeer : global::System.Windows.Automation.Peers.FrameworkElementAutomationPeer
                    {
                        internal FastCellPeer(FastCell owner) : base(owner) { }

                        protected override string GetNameCore()
                        {
                            var name = base.GetNameCore();
                            if (!string.IsNullOrEmpty(name)) return name;
                            return ((FastCell)Owner).currentText ?? string.Empty;
                        }

                        protected override global::System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
                            global::System.Windows.Automation.Peers.AutomationControlType.Text;
                    }

                    private bool SetText(string next)
                    {
                        if (next == null) next = string.Empty;
                        if (string.Equals(currentText, next, global::System.StringComparison.Ordinal)) return false;
                        currentText = next;
                        if (measuresContent) InvalidateMeasure();
                        InvalidateVisual();
                        return true;
                    }

                    protected override void OnInitialized(global::System.EventArgs e)
                    {
                        BindRow();
                        base.OnInitialized(e);
                    }

                    private static void OnDataContextChanged(global::System.Windows.DependencyObject d,
                        global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (FastCell)d;
                        if (cell.IsInitialized && !cell.suspended) cell.BindRow();
                    }

                    private void BindRow()
                    {
                        rebind = true;
                        Refresh();
                    }

                    private void UpdateSource()
                    {
                        rebind = false;
                        var row = suspended ? null : DataContext;
                        if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))
                            row = null;
                        if (global::System.Object.ReferenceEquals(currentRow, row)) return;
                        DetachSource();
                        currentRow = null;
                        if (rebind) return;
                        currentRow = row;
                        source = oneTime ? null : row as global::System.ComponentModel.INotifyPropertyChanged;
                        if (source != null)
                        {
                            if (rowLink == null) rowLink = CreateLink();
                            rowLink.Attach(source);
                        }
                    }

                    private PropertyLink CreateLink()
                    {
                        if (weakSelf == null) weakSelf = new global::System.WeakReference<ICellHost>(this);
                        return new PropertyLink(weakSelf);
                    }

                    private bool ObservedEarlier(int index, object owner)
                    {
                        if (global::System.Object.ReferenceEquals(source, owner)) return true;
                        for (var i = 0; i < index; i++)
                            if (global::System.Object.ReferenceEquals(owners[i], owner)) return true;
                        return false;
                    }

                    public object GetOwner(int index) => owners[index];

                    public bool Observe(int index, object owner)
                    {
                        if (suspended || dirty) return false;
                        if (oneTime || global::System.Object.ReferenceEquals(owners[index], owner)) return owner != null;
                        DetachPath(index);
                        if (suspended || dirty) return false;
                        global::System.Threading.Volatile.Write(ref owners[index], owner);
                        if (owner is global::System.ComponentModel.INotifyPropertyChanged notifier && !ObservedEarlier(index, owner))
                        {
                            if (pathLinks == null) pathLinks = new PropertyLink[owners.Length];
                            if (pathLinks[index] == null) pathLinks[index] = CreateLink();
                            pathLinks[index].Attach(notifier);
                        }
                        return owner != null;
                    }{{observeSlotMethod}}

                    public void DetachPath(int index)
                    {
                        if (owners == null) return;
                        for (var i = owners.Length - 1; i >= index; i--)
                        {
                            global::System.Threading.Volatile.Write(ref owners[i], null);
                            if (pathLinks != null) pathLinks[i]?.Detach();
                        }
                    }

                    private void DetachSource()
                    {
                        {{(profiling ? "Profile[slot].Forget(this);\n            " : "")}}DetachPath(0);
                        source = null;
                        rowLink?.Detach();
                        global::System.Threading.Interlocked.Exchange(ref pending, 0);
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        if (suspended || !global::System.Object.ReferenceEquals(currentRow, DataContext))
                        {
                            suspended = false;
                            BindRow();
                        }
                    }

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        suspended = true;
                        BindRow();
                    }

                    private bool IsRecycling()
                    {
                        var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                        return global::System.Object.ReferenceEquals(DataContext, disconnected) &&
                            global::System.Windows.DependencyPropertyHelper.GetValueSource(this, DataContextProperty).BaseValueSource ==
                                global::System.Windows.BaseValueSource.Inherited &&
                            global::System.Object.ReferenceEquals(
                                global::System.Windows.Controls.DataGridRow.GetRowContainingElement(this)?.Item, disconnected);
                    }

                    public void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (sender == null) return;
                        if (Dispatcher.CheckAccess())
                        {
                            var step = ChangedStep(slot, source, owners, sender, args?.PropertyName);
                            if (step < 0) return;
            {{batchNotify}}
                            {{notifyMethod}}(step);
                            return;
                        }
                        if (args == null || args.GetType() == typeof(global::System.ComponentModel.PropertyChangedEventArgs))
                        {
                            if (ChangedStep(slot, source, owners, sender, args?.PropertyName) < 0) return;
                        }
                        var token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        if (token == 0) token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        {{(profiling ? "var arrival = " + dispatchProfile + ".Arrive();" : "")}}
                        if (global::System.Threading.Interlocked.CompareExchange(ref pending, token, 0) != 0) {{(profiling ? "{ " + dispatchProfile + ".Merge(arrival); return; }" : "return;")}}
                        PostRefresh(token{{arrival}});
                    }

                    private void PostRefresh(int token{{stamp}})
                    {
            {{fastQueuePost}}
            {{postRefresh}}
            {{(cellQueue is null ? "" : "#endif")}}
                    }

                    {{(profiling ? "private void Notify(int step = 0) { Profile[slot].Notify(); Refresh(step); }\n        " : "")}}private void Refresh(int firstChange = 0)
                    {
            {{retireBatch}}
                        if (updating)
                        {
                            dirty = true;
                            return;
                        }
                        if (global::System.Threading.Volatile.Read(ref pending) != 0)
                        {
                            global::System.Threading.Interlocked.Exchange(ref pending, 0);
                            firstChange = 0;
                        }
                        updating = true;
                        try
                        {
                            do
                            {
                                dirty = false;
                                if (rebind)
                                {
                                    firstChange = 0;
                                    UpdateSource();
                                }
                                if (suspended || dirty) continue;
                                if (currentRow == null && IsRecycling()) continue;
                                if (usesCulture && cachedCulture == null)
                                    ResolveCulture();
            {{fastWriteBlock}}
                            }
                            while (dirty);
                        }
                        finally { updating = false; }
                    }
                }
            #endif
            }
            """;
    }

    private static Dictionary<string, int> EmitExpressionOwners(StringBuilder readCases,
        ImmutableArray<ObservedPrefix> prefixes, bool summary)
    {
        var needed = new bool[prefixes.Length];
        for (var i = prefixes.Length - 1; i >= 0; i--)
        {
            if (prefixes[i].OwnerSlot >= 0 || prefixes[i].RequireNonNull)
                needed[i] = true;
            if (needed[i] && prefixes[i].ParentPrefixIndex >= 0)
                needed[prefixes[i].ParentPrefixIndex] = true;
        }
        var prefixKeys = new string[prefixes.Length];
        var prefixIndexByKey = new Dictionary<string, int>(prefixes.Length, StringComparer.Ordinal);
        var validExprs = new string?[prefixes.Length];
        for (var i = 0; i < prefixes.Length; i++)
        {
            var prefix = prefixes[i];
            var key = prefix.ParentPrefixIndex < 0
                ? prefix.PropertyName
                : prefixKeys[prefix.ParentPrefixIndex] + "." + prefix.PropertyName;
            prefixKeys[i] = key;
            prefixIndexByKey[key] = i;

            if (!needed[i]) continue;

            var parentValid = prefix.ParentPrefixIndex < 0 ? null : validExprs[prefix.ParentPrefixIndex];
            var receiver = prefix.ParentPrefixIndex < 0
                ? "__context"
                : prefix.ParentIsNullableValue
                    ? "__o" + prefix.ParentPrefixIndex.ToString(CultureInfo.InvariantCulture) + ".Value"
                    : "__o" + prefix.ParentPrefixIndex.ToString(CultureInfo.InvariantCulture);
            var readExpr = receiver + "." + CodeGenUtilities.EscapeIdentifier(prefix.PropertyName);
            var local = "__o" + i.ToString(CultureInfo.InvariantCulture);

            readCases.Append("                        var ").Append(local).Append(" = ");
            if (parentValid is not null)
                readCases.Append(parentValid).Append(" ? ").Append(readExpr).Append(" : default(").Append(prefix.TypeName).AppendLine(");");
            else
                readCases.Append(readExpr).AppendLine(";");

            if (prefix.OwnerSlot >= 0 && summary)
            {
                readCases.Append("                        if (!(").Append(local).Append(" is null)) block.Watch(")
                    .Append(local).AppendLine(", nested: true);");
            }
            else if (prefix.OwnerSlot >= 0)
            {
                readCases.Append("                        if (cell != null && !cell.ObserveSlot(")
                    .Append(prefix.OwnerSlot.ToString(CultureInfo.InvariantCulture)).Append(", ")
                    .Append(local).AppendLine(")) return string.Empty;");
                readCases.AppendLine("                        resolved++;");
            }

            // Synthetic receiver guards must never invoke the model's equality operators.
            validExprs[i] = prefix.IsReferenceType
                ? "!(" + local + " is null)"
                : prefix.IsNullableValue
                    ? local + ".HasValue"
                    : parentValid;
        }

        for (var i = 0; i < prefixes.Length; i++)
        {
            if (prefixes[i].RequireNonNull)
                readCases.Append("                        if (__o").Append(i.ToString(CultureInfo.InvariantCulture))
                    .AppendLine(summary ? " is null) continue;" : " is null) return string.Empty;");
        }
        return prefixIndexByKey;
    }

    private static void EmitExpressionColumnCase(StringBuilder readCases, StringBuilder matchCases, DirectColumn col)
    {
        readCases.Append("                        if (!(item is ").Append(col.RowType).AppendLine(" __context)) return string.Empty;");
        var expression = col.Expression!;
        var prefixes = expression.Prefixes;
        var prefixIndexByKey = EmitExpressionOwners(readCases, prefixes, summary: false);
        readCases.Append("                        var v = (").Append(expression.Code).AppendLine(");");

        var emittedMatches = new HashSet<(string Owner, string Property)>();
        foreach (var steps in expression.Paths)
        {
            var keyBuilder = new StringBuilder();
            for (var i = 0; i < steps.Length; i++)
            {
                var property = steps[i].PropertyName;
                string? observed;
                if (i == 0)
                {
                    observed = "source";
                }
                else
                {
                    var parentIndex = prefixIndexByKey[keyBuilder.ToString()];
                    var ownerSlot = prefixes[parentIndex].OwnerSlot;
                    observed = ownerSlot >= 0
                        ? "global::System.Threading.Volatile.Read(ref owners[" + ownerSlot.ToString(CultureInfo.InvariantCulture) + "])"
                        : null;
                }
                if (observed is not null && emittedMatches.Add((observed, property)))
                {
                    matchCases.Append("                        if (IsMatch(").Append(observed).Append(", sender, name, ")
                        .Append(CodeGenUtilities.EscapeStringLiteral(property)).AppendLine(")) return 0;");
                }
                if (i > 0) keyBuilder.Append('.');
                keyBuilder.Append(property);
            }
        }
    }

    private static string EmitNumberCell(StringBuilder cases, bool useSpanFormat) => $$"""
            private static CellText CreateCell(int slot, bool oneTime)
            {
                switch (slot)
                {
        {{cases}}            default: return new CellText(slot, oneTime);
                }
            }

        #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
            private interface INumberCell<T> where T : struct, {{(useSpanFormat ? "global::System.ISpanFormattable" : "global::System.IFormattable")}}
            {
                string Format(T value, string format, global::System.Globalization.CultureInfo culture);
            }
        #endif

            // One value per realized numeric cell. Always read the getter and
            // check the current Text, even when formatting can be skipped.
            private sealed class NumberCell<T> : CellText
        #if TYPEDXAML_WPF_DIRECT_RENDER_CELLS
                , INumberCell<T>
        #endif
                where T : struct, {{(useSpanFormat ? "global::System.ISpanFormattable" : "global::System.IFormattable")}}
            {
                {{(useSpanFormat ? "private readonly int cacheSlot;\n        " : "")}}private T last;
                private string display;
                private global::System.Globalization.CultureInfo previous;

                internal NumberCell(int slot, bool oneTime{{(useSpanFormat ? ", int cacheSlot" : "")}}) : base(slot, oneTime){{(useSpanFormat ? " { this.cacheSlot = cacheSlot; }" : " { }")}}

                public string Format(T value, string format, global::System.Globalization.CultureInfo culture)
                {
                    // Numeric equality loses decimal scale and the sign of zero.
                    if (display != null && global::System.MemoryExtensions.SequenceEqual<byte>(Bits(ref last), Bits(ref value)) &&
                        global::System.Object.ReferenceEquals(culture, previous) && culture != null && culture.IsReadOnly &&
                        culture.GetType() == typeof(global::System.Globalization.CultureInfo) && culture.NumberFormat.IsReadOnly)
                        return display;
                    var text = {{(useSpanFormat ? "FormatCached(cacheSlot, value, format, culture)" : "value.ToString(format, culture)")}};
                    last = value;
                    previous = culture;
                    return display = text;
                }

                private static global::System.ReadOnlySpan<byte> Bits(ref T value) =>
                    global::System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                        global::System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref value, 1));
            }

        """;

    private static string EmitFastNumberCell(StringBuilder cases, bool useSpanFormat) => $$"""
            private static FastCell CreateFastCell(int slot, bool oneTime, global::System.Windows.Controls.DataGridTextColumn column)
            {
                switch (slot)
                {
        {{cases}}            default: return new FastCell(slot, oneTime, column);
                }
            }

            private sealed class FastNumberCell<T> : FastCell, INumberCell<T>
                where T : struct, {{(useSpanFormat ? "global::System.ISpanFormattable" : "global::System.IFormattable")}}
            {
                {{(useSpanFormat ? "private readonly int cacheSlot;\n        " : "")}}private T last;
                private string display;
                private global::System.Globalization.CultureInfo previous;

                internal FastNumberCell(int slot, bool oneTime, global::System.Windows.Controls.DataGridTextColumn column{{(useSpanFormat ? ", int cacheSlot" : "")}})
                    : base(slot, oneTime, column){{(useSpanFormat ? " { this.cacheSlot = cacheSlot; }" : " { }")}}

                public string Format(T value, string format, global::System.Globalization.CultureInfo culture)
                {
                    // Numeric equality loses decimal scale and the sign of zero.
                    if (display != null && global::System.MemoryExtensions.SequenceEqual<byte>(Bits(ref last), Bits(ref value)) &&
                        global::System.Object.ReferenceEquals(culture, previous) && culture != null && culture.IsReadOnly &&
                        culture.GetType() == typeof(global::System.Globalization.CultureInfo) && culture.NumberFormat.IsReadOnly)
                        return display;
                    var text = {{(useSpanFormat ? "FormatCached(cacheSlot, value, format, culture)" : "value.ToString(format, culture)")}};
                    last = value;
                    previous = culture;
                    return display = text;
                }

                private static global::System.ReadOnlySpan<byte> Bits(ref T value) =>
                    global::System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                        global::System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref value, 1));
            }

        """;

    private static string EmitFormatCache(int cacheSlotCount) => $$"""
            private static readonly string[] formatCache = new string[{{(cacheSlotCount * 64).ToString(CultureInfo.InvariantCulture)}}];

            // A small working set often repeats across visible rows. Keep the
            // unformatted keys on the UI thread, never share mutable state
            // between dispatchers, and never keep a row or a cell alive.
            [global::System.ThreadStatic]
            private static object[] recentFormats;

            private sealed class RecentValues<T> where T : struct
            {
                internal struct Item
                {
                    internal T Value;
                    internal string Text;
                }

                internal readonly Item[] Items = new Item[128];
                internal readonly int[] Next = new int[32];
                internal global::System.Globalization.CultureInfo Culture;
                internal string Format;
                internal string PreviousMiss;
                internal int Misses;

                internal bool Matches(string format, global::System.Globalization.CultureInfo culture) =>
                    global::System.Object.ReferenceEquals(Culture, culture) &&
                    global::System.Object.ReferenceEquals(Format, format);

                internal static global::System.ReadOnlySpan<byte> Bits(ref T value) =>
                    global::System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                        global::System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref value, 1));
            }

            private static bool CanReuseFormat<T>(string format, global::System.Globalization.CultureInfo culture)
            {
                if (culture == null || !culture.IsReadOnly || culture.GetType() != typeof(global::System.Globalization.CultureInfo))
                    return false;
                if (typeof(T).IsPrimitive || typeof(T) == typeof(decimal))
                    return culture.NumberFormat.IsReadOnly;

                // A date pattern can depend on the current local time zone.
                // A read-only calendar can still override GetYear, etc.
                return typeof(T).Assembly == typeof(int).Assembly &&
                    format != null && format.Length > 1 && format.IndexOf('K') < 0 && format.IndexOf('z') < 0 &&
                    culture.DateTimeFormat.IsReadOnly && culture.DateTimeFormat.Calendar.IsReadOnly &&
                    culture.DateTimeFormat.Calendar.GetType().Assembly == typeof(int).Assembly;
            }

            private static string FormatCached<T>(int cacheSlot, T value, string format, global::System.Globalization.CultureInfo culture)
                where T : struct, global::System.ISpanFormattable
            {
                // Two windows can alternate languages on the same dispatcher.
                // Allocate the second working set only when needed.
                var slots = recentFormats;
                if (slots == null) recentFormats = slots = new object[{{(cacheSlotCount * 2).ToString(CultureInfo.InvariantCulture)}}];
                int slot = cacheSlot << 1;
                var recent = slots[slot] as RecentValues<T>;
                if (recent == null || !recent.Matches(format, culture))
                {
                    var other = slots[slot + 1] as RecentValues<T>;
                    if (other == null || !other.Matches(format, culture))
                    {
                        if (!CanReuseFormat<T>(format, culture))
                            return FormatText(cacheSlot, value, format, culture, null);
                        if (other == null)
                            other = new RecentValues<T>();
                        else
                        {
                            global::System.Array.Clear(other.Items, 0, other.Items.Length);
                            other.PreviousMiss = null;
                            other.Misses = 0;
                        }
                        other.Culture = culture;
                        other.Format = format;
                    }
                    slots[slot + 1] = recent;
                    slots[slot] = recent = other;
                }

                // Two full working sets of misses usually mean a continuous
                // stream of distinct values. Keep sampling so the first hit
                // can restore reuse when the visible rows settle down again.
                const int coldMissLimit = 256;
                const int probeInterval = 16;
                if (recent.Misses >= coldMissLimit)
                {
                    if (++recent.Misses < coldMissLimit + probeInterval)
                        return value.ToString(format, culture);
                    recent.Misses = coldMissLimit;
                }

                // Mix the high bits too (e.g. whole-day ticks). Four slots
                // per bucket bound the lookup cost even on a stream of misses.
                var bucket = (int)(unchecked((uint)value.GetHashCode() * 2654435769u) >> 27);
                var start = bucket << 2;
                var bits = RecentValues<T>.Bits(ref value);
                var items = recent.Items;
                for (int i = start; i < start + 4; i++)
                {
                    ref var item = ref items[i];
                    // Exact bits preserve decimal scale, signed zero, date
                    // kinds and original offsets even for equal hash codes.
                    if (item.Text != null && global::System.MemoryExtensions.SequenceEqual<byte>(
                            bits, RecentValues<T>.Bits(ref item.Value)))
                    {
                        recent.Misses = 0;
                        return item.Text;
                    }
                }

                // A stream of distinct values gains nothing from hashing the
                // text. Resume sharing when different inputs start rounding
                // to the same label, even if no raw key has repeated yet.
                string text;
                if (recent.Misses < 16)
                    text = FormatText(cacheSlot, value, format, culture, recent);
                else
                {
                    text = value.ToString(format, culture);
                    if (text == recent.PreviousMiss) recent.Misses = 0;
                    else if (recent.Misses < coldMissLimit) recent.Misses++;
                    recent.PreviousMiss = text.Length <= 64 ? text : null;
                }
                if (text.Length <= 64)
                {
                    ref var cursor = ref recent.Next[bucket];
                    ref var next = ref items[start + cursor];
                    next.Value = value;
                    next.Text = text;
                    cursor = (cursor + 1) & 3;
                }
                return text;
            }

            private static string FormatText<T>(int cacheSlot, T value, string format, global::System.Globalization.CultureInfo culture, RecentValues<T> recent)
                where T : struct, global::System.ISpanFormattable
            {
                global::System.Span<char> buffer = stackalloc char[64];
                if (!value.TryFormat(buffer, out int written, global::System.MemoryExtensions.AsSpan(format), culture))
                    return value.ToString(format, culture) ?? string.Empty;
                if (written == 0)
                    return string.Empty;
                global::System.ReadOnlySpan<char> formatted = buffer.Slice(0, written);
                uint hash;
                unchecked
                {
                    hash = 2166136261u;
                    for (var i = 0; i < written; i++)
                        hash = (hash ^ formatted[i]) * 16777619u;
                    hash ^= hash >> 16;
                    hash ^= hash >> 8;
                }
                var index = (cacheSlot << 6) | (int)(hash & 63u);
                var entry = global::System.Threading.Volatile.Read(ref formatCache[index]);
                if (entry != null &&
                    global::System.MemoryExtensions.SequenceEqual<char>(global::System.MemoryExtensions.AsSpan(entry), formatted))
                {
                    if (recent != null) recent.Misses = 0;
                    return entry;
                }
                if (recent != null) recent.Misses++;
                var text = new string(formatted);
                global::System.Threading.Volatile.Write(ref formatCache[index], text);
                return text;
            }

        """;

    private static void EmitDirectColumnFormat(StringBuilder sb, DirectColumn col, int formatCacheSlot)
    {
        var isNullable = col.PropertyType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var unwrapped = WpfExpressionPaths.UnwrapNullable(col.PropertyType);
        var val = isNullable ? "v.Value" : "v";
        if (col.CachedNumberType is { } number)
        {
            if (isNullable) sb.AppendLine("                        if (!v.HasValue) return string.Empty;");
            var fmtArg = col.Format is null ? "null" : CodeGenUtilities.EscapeStringLiteral(col.Format);
            if (col.IsExpression)
            {
                var fallback = formatCacheSlot >= 0
                    ? "FormatCached(" + formatCacheSlot.ToString(CultureInfo.InvariantCulture) + ", " + val + ", " + fmtArg + ", culture)"
                    : val + ".ToString(" + fmtArg + ", culture)";
                sb.AppendLine("#if TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
                sb.Append("                        return cell != null ? ((INumberCell<").Append(number).Append(">)cell).Format(")
                    .Append(val).Append(", ").Append(fmtArg).Append(", culture) : ")
                    .Append(fallback).AppendLine(";");
                sb.AppendLine("#else");
                sb.Append("                        return cell != null ? ((NumberCell<").Append(number).Append(">)cell).Format(")
                    .Append(val).Append(", ").Append(fmtArg).Append(", culture) : ")
                    .Append(fallback).AppendLine(";");
                sb.AppendLine("#endif");
            }
            else
            {
                sb.AppendLine("#if TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
                sb.Append("                        return ((INumberCell<").Append(number).Append(">)cell).Format(")
                    .Append(val).Append(", ").Append(fmtArg)
                    .AppendLine(", culture);");
                sb.AppendLine("#else");
                sb.Append("                        return ((NumberCell<").Append(number).Append(">)cell).Format(")
                    .Append(val).Append(", ").Append(fmtArg)
                    .AppendLine(", culture);");
                sb.AppendLine("#endif");
            }
            return;
        }
        if (formatCacheSlot >= 0)
        {
            if (isNullable) sb.AppendLine("                        if (!v.HasValue) return string.Empty;");
            var fmtArg = col.Format is null ? "null" : CodeGenUtilities.EscapeStringLiteral(col.Format);
            var cultureArg = col.CultureSensitive ? "culture" : "global::System.Globalization.CultureInfo.InvariantCulture";
            sb.Append("                        return FormatCached(")
                .Append(formatCacheSlot.ToString(CultureInfo.InvariantCulture)).Append(", ")
                .Append(val).Append(", ").Append(fmtArg).Append(", ").Append(cultureArg).AppendLine(");");
            return;
        }
        if (col.Format is not null)
        {
            var fmtLiteral = CodeGenUtilities.EscapeStringLiteral(col.Format);
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).Append(".ToString(").Append(fmtLiteral).AppendLine(", culture) : string.Empty;");
            else
                sb.Append("                        return ").Append(val).Append(".ToString(").Append(fmtLiteral).AppendLine(", culture);");
            return;
        }
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            sb.AppendLine("                        return v ?? string.Empty;");
        }
        else if (col.UseEnumName)
        {
            if (isNullable) sb.AppendLine("                        if (!v.HasValue) return string.Empty;");
            sb.Append("                        return global::System.Enum.GetName(").Append(val)
                .Append(") ?? ").Append(val).AppendLine(".ToString();");
        }
        else if (unwrapped.SpecialType == SpecialType.System_Boolean || unwrapped.TypeKind == TypeKind.Enum)
        {
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).AppendLine(".ToString() : string.Empty;");
            else
                sb.Append("                        return ").Append(val).AppendLine(".ToString();");
        }
        else
        {
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).AppendLine(".ToString(culture) : string.Empty;");
            else
                sb.Append("                        return ").Append(val).AppendLine(".ToString(culture);");
        }
    }
}
