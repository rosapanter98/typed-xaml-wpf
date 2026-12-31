using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Checks statically known native paths without rewriting their runtime binding.</summary>
internal static partial class WpfBindingPathValidator
{
    internal const string DiagnosticId = "TX0210";
    private static readonly MarkupExpressionParser MarkupParser = new();

    public static ImmutableArray<DiagnosticInfo> ValidateDocument(XamlDocumentModel document, Compilation compilation, CancellationToken cancellationToken)
    {
        if (!document.IsValid || !document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: false);
    }

    public static ImmutableArray<DiagnosticInfo> ValidateNativeDocument(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (!document.IsValid || !document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: false, nativeRowTypes: true);
    }
    public static ImmutableArray<DiagnosticInfo> ValidateResourceDictionary(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (!document.IsValid || document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: true);
    }

    internal static ImmutableArray<(DiagnosticInfo Diagnostic, TextSpan? Span)> ValidateNativeDocument(
        XamlDocumentModel document, Compilation compilation, string authoredXaml, bool resourceDictionary,
        CancellationToken cancellationToken, WpfNativeBindingCompilation? preparation = null)
    {
        if (!document.IsValid || document.IsClassBacked == resourceDictionary)
            return ImmutableArray<(DiagnosticInfo Diagnostic, TextSpan? Span)>.Empty;

        WpfBindingMigrationEdits? authored = null;
        bool attempted = false;
        Dictionary<DiagnosticInfo, TextSpan>? spans = null;
        SourceText? sourceText = null;
        var diagnostics = ValidateCore(document, compilation, cancellationToken, resourceDictionary,
            nativeRowTypes: !resourceDictionary, recordMissingBindingMember: RecordMissingBindingMember, preparation: preparation);
        return diagnostics.Select(Locate).ToImmutableArray();

        void RecordMissingBindingMember(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment, int index,
            string member, Func<string?>? _)
        {
            if (!attempted)
            {
                authored = WpfBindingMigrationEdits.TryRead(authoredXaml, document.XmlNamespaces);
                attempted = true;
            }
            if (authored?.FindOrdinaryPathMemberSpan(assignment.Line, assignment.Column, assignment.Value, index, member) is { } span)
                (spans ??= new Dictionary<DiagnosticInfo, TextSpan>())[diagnostic] = span;
        }

        (DiagnosticInfo Diagnostic, TextSpan? Span) Locate(DiagnosticInfo diagnostic)
        {
            if (spans is null || !spans.TryGetValue(diagnostic, out var span)) return (diagnostic, null);
            var location = (sourceText ??= SourceText.From(authoredXaml)).Lines.GetLinePosition(span.Start);
            return (diagnostic with { Line = location.Line + 1, Column = location.Character + 1 }, span);
        }
    }

    internal delegate void BindingObserver(XamlPropertyAssignment assignment, ITypeSymbol? source, WpfBindingMigrationFinding finding);

    public static ImmutableArray<WpfBindingMigrationFinding> ClassifyMigrationBindings(XamlDocumentModel document,
        string authoredXaml, Compilation compilation, CancellationToken cancellationToken, BindingObserver? observe = null,
        bool implicitExtensions = false, WpfBindingMigrationEdits? authored = null)
    {
        if (!document.IsValid) return ImmutableArray<WpfBindingMigrationFinding>.Empty;
        var findings = ImmutableArray.CreateBuilder<WpfBindingMigrationFinding>();
        authored ??= WpfBindingMigrationEdits.TryRead(authoredXaml, document.XmlNamespaces);
        ValidateCore(document, compilation, cancellationToken, resourceDictionary: false, nativeRowTypes: true, findings,
            authored, observe: observe, implicitExtensions: implicitExtensions);
        return findings.ToImmutable().Sort(static (left, right) =>
        {
            var line = left.Line.CompareTo(right.Line);
            return line == 0 ? left.Column.CompareTo(right.Column) : line;
        });
    }

    internal static WpfBindingMigrationQuickFix? FindOrdinaryTypoFix(XamlDocumentModel document, Compilation compilation,
        string source, TextSpan selection, CancellationToken cancellationToken)
    {
        if (!document.IsValid || !document.IsClassBacked ||
            WpfBindingMigrationEdits.TryRead(source, document.XmlNamespaces) is not { } authored ||
            !authored.HasSelectedBind(selection, ordinaryBinding: true))
            return null;

        WpfBindingMigrationQuickFix? fix = null;
        var ambiguous = false;
        ValidateCore(document, compilation, cancellationToken, resourceDictionary: false, nativeRowTypes: true,
            recordMissingBindingMember: RecordMissingMember);
        return ambiguous ? null : fix;

        void RecordMissingMember(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment, int index,
            string member, Func<string?>? suggestReplacement)
        {
            if (suggestReplacement is null ||
                authored.FindOrdinaryPathMemberSpan(assignment.Line, assignment.Column, assignment.Value, index, member) is not { } span ||
                !(selection.IsEmpty ? span.Contains(selection.Start) : span.Contains(selection)) ||
                suggestReplacement() is not { } replacement ||
                authored.PlanTypo(assignment.Line, assignment.Column, assignment.Value, index, member, replacement,
                    ordinaryBinding: true) is not { } plan)
                return;

            ambiguous |= fix is not null;
            fix = new WpfBindingMigrationQuickFix(plan.AttributeSpan, plan.Edits, source, replacement);
        }
    }

    private static ImmutableArray<DiagnosticInfo> ValidateCore(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken, bool resourceDictionary, bool nativeRowTypes = false,
        ImmutableArray<WpfBindingMigrationFinding>.Builder? findings = null,
        WpfBindingMigrationEdits? migrationEdits = null,
        MissingBindingMemberReporter? recordMissingBindingMember = null, WpfNativeBindingCompilation? preparation = null,
        BindingObserver? observe = null, bool implicitExtensions = false)
    {
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var genericChildren = preparation?.HasGenericChildren == true;
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            diagnostics, false, false, false, recordMissingBindingMember: recordMissingBindingMember,
            implicitExtensions: preparation?.ImplicitExtensions ?? implicitExtensions);
        if (resourceDictionary)
        {
            var root = document.RootObject;
            var rootType = TypeResolver.ResolveTypeSymbol(root.XmlNamespace, root.XmlTypeName, root.TypeArguments,
                context.WithXmlNamespaces(root.XmlNamespaces));
            if (!WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", compilation, out var dictionaryType) ||
                dictionaryType is null || !SymbolEqualityComparer.Default.Equals(rootType, dictionaryType))
                return ImmutableArray<DiagnosticInfo>.Empty;
        }
        var allowedDeclarations = resourceDictionary
            ? WpfNativeDictionaryTypeScopes.CollectAllowedDeclarations(document, context, cancellationToken) : null;
        var resources = resourceDictionary || nativeRowTypes ? new WpfNativeResourceLookup(context) : null;
        var designTypeHints = migrationEdits is null ? null : ReadDesignTypeHints(migrationEdits.Root, cancellationToken);
        var codeBehindDataType = findings is not null && observe is null
            ? InferCodeBehindDataContextType(document, compilation, cancellationToken) : null;
        var pageNames = nativeRowTypes && findings is null
            ? new Lazy<PageNames>(() => CollectPageNames(context, cancellationToken, genericChildren)) : null;
        Walk(document.RootObject, context);
        return diagnostics.Where(diagnostic => diagnostic.Id is DiagnosticId or ElementPathDiagnosticId or
            DefaultTwoWayDiagnosticId or ItemPathDiagnosticId).ToImmutableArray();

        void Walk(XamlObjectNode node, BindingContext parent, INamedTypeSymbol? columnRowType = null,
            WpfNativeStyleScope? styleScope = null, INamedTypeSymbol? itemTemplateSource = null,
            DesignTypeHint? inheritedDesignHint = null, INamedTypeSymbol? gridViewRowType = null,
            bool inheritedCodeBehindHint = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nodeContext = parent.WithXmlNamespaces(node.XmlNamespaces);
            var genericType = genericChildren && WpfNativeGenericTypes.HasDirective(node)
                ? WpfNativeGenericTypes.Resolve(node, nodeContext) : null;
            var type = genericType ?? TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, nodeContext);
            // Unsupported scope annotations are diagnosed by native preparation.
            // This entry point must never open such scopes on its own.
            if (resourceDictionary && !string.IsNullOrWhiteSpace(node.DataType) &&
                !allowedDeclarations!.Contains(node)) return;

            // These objects receive an eventual target/row context, not the lexical view model.
            if (IsA(type, "System.Windows.Style") || IsA(type, "System.Windows.ResourceDictionary") ||
                (nativeRowTypes ? WpfDataGridRowType.IsDataGridColumn(type, parent) : IsA(type, "System.Windows.Controls.DataGridColumn")) ||
                (resourceDictionary || nativeRowTypes) && IsA(type, "System.Windows.FrameworkTemplate"))
                parent = parent.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            // The popup has its own data context. Start the boundary here so the
            // menu, its Items property element and its direct children agree.
            if (findings is not null && node.DataType is null && IsA(type, "System.Windows.Controls.ContextMenu") &&
                !node.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "InheritDataContext" } or
                    { XmlNamespace: WpfXmlNamespaces.TypedXaml, PropertyName: "ContextMenu.InheritDataContext" } &&
                    string.Equals(a.Value.Trim(), "True", StringComparison.OrdinalIgnoreCase) &&
                    migrationEdits?.UsesOwnerPlacementTarget(a) == true))
                parent = parent.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            var isClasslessControlTemplate = resourceDictionary && WpfNativeDictionaryTypeScopes.IsControlTemplate(type, parent);
            if (isClasslessControlTemplate)
                parent = parent.WithoutCompiledBindings();
            var scope = WpfSemanticBinder.ResolveObjectScope(node, parent,
                inferNativeDataTemplate: resourceDictionary || nativeRowTypes, nativeItemsSourceType: itemTemplateSource,
                nativeObjectType: genericType, cancellationToken: cancellationToken);
            var current = scope.Context;
            if (findings is not null && node.DataType is null && current.DataType is not null &&
                StyleMaySetDataContext(node, type, current, resources))
                current = current.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            var ownDesignHint = node.DataType is null && parent.DataType is not null &&
                SymbolEqualityComparer.Default.Equals(current.DataType, parent.DataType) ? inheritedDesignHint : null;
            var ownCodeBehindHint = node.DataType is null && parent.DataType is not null &&
                SymbolEqualityComparer.Default.Equals(current.DataType, parent.DataType) && inheritedCodeBehindHint;
            if (designTypeHints is not null && node.DataType is null && (current.DataType is null || ownDesignHint is not null) &&
                designTypeHints.TryGetValue((node.Line, node.Column), out var designed))
            {
                var designType = designed.TypeToken is { } token
                    ? TypeResolver.ResolveTypeToken(token, current) as INamedTypeSymbol : null;
                ownDesignHint = designType is { TypeKind: TypeKind.Class, Arity: 0 } ? designed : null;
                current = current.WithDataType(ownDesignHint is not null ? designType : null);
                ownCodeBehindHint = false;
            }
            else if (ReferenceEquals(node, document.RootObject) && node.DataType is null && current.DataType is null &&
                codeBehindDataType is not null)
            {
                current = current.WithDataType(codeBehindDataType);
                ownCodeBehindHint = true;
            }
            // A classless ControlTemplate annotation applies to its triggers.
            var controlTriggerType = isClasslessControlTemplate && node.DataType is not null ? current.DataType : null;
            if (controlTriggerType is not null)
                current = current.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            var ownStyleScope = WpfNativeStyleScope.Create(node, type, current, normalizedObjectTarget: null);
            if (ownStyleScope is not null) styleScope = ownStyleScope;
            else if (IsA(type, "System.Windows.ResourceDictionary") || IsA(type, "System.Windows.FrameworkTemplate")) styleScope = null;
            // A Style's contract describes the eventual target context. A binding
            // that sets canonical DataContext instead reads the framework parent.
            // Explicit local Setter/Binding annotations remain authoritative.
            var setterValueContext = string.IsNullOrWhiteSpace(node.DataType) &&
                WpfNativeStyleScope.IsSetterProperty("Value", string.Empty, node, type, current, "Value") &&
                WpfNativeStyleScope.UsesInheritedDataContext(node, type, current, styleScope) is not false
                ? current.WithDataType(null, MissingDataTypeReason.ScopeBoundary) : current;
            // A design-only source can inform this view, but an inferred item
            // template would lose the hint needed to justify migration edits.
            var itemsSourceType = ownDesignHint is null && (resourceDictionary || nativeRowTypes)
                ? WpfNativeItemsSourceType.Infer(node, type, current) : null;
            var editForm = node.XmlTypeName == "Form" && node.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
                type?.ContainingAssembly.Name == "TypedXaml.Wpf.Controls";
            INamedTypeSymbol? preparedType = null;
            if (itemsSourceType is null && ownDesignHint is null &&
                preparation?.BoundScopeTypes is { } boundScopes &&
                boundScopes.Types.TryGetValue((node.Line, node.Column), out var boundType) &&
                WpfValidationTargetTypes.TryMap(boundType, boundScopes.Compilation, compilation, out var mapped))
                preparedType = mapped as INamedTypeSymbol;
            // Form attributes bind to the parent. Only its children inherit the draft.
            // Without a proven draft, migration and rename must not target the parent.
            var formContent = editForm ? current.WithDataType(preparedType,
                preparedType is null ? MissingDataTypeReason.ScopeBoundary : MissingDataTypeReason.None) : null;
            if (!editForm) itemsSourceType ??= preparedType;
            var effectiveRowType = resourceDictionary || nativeRowTypes
                ? WpfDataGridRowType.ResolveEffectiveType(node, type, current, itemsSourceType) : null;
            // A column annotation is authoritative, including an explicit empty
            // annotation that preserves the existing untyped boundary.
            var useColumnHint = columnRowType is not null && node.DataType is null &&
                WpfDataGridRowType.IsDataGridColumn(type, current);
            var gridViewColumnRowType = WpfNativeGridViewRowType.GetColumnRowType(node, type, gridViewRowType, current);
            if (IsA(type, "System.Windows.Data.Binding"))
            {
                bool NeedsSourceResolution(string name) => HasExplicitSource(name) ||
                    (findings is not null && name == "BindsDirectlyToSource");
                var explicitSource = node.PropertyAssignments.Any(assignment => NeedsSourceResolution(LocalProperty(assignment.PropertyName))) ||
                    node.PropertyElements.Any(property => NeedsSourceResolution(LocalProperty(property.PropertyName)));
                var path = node.PropertyAssignments.FirstOrDefault(assignment => LocalProperty(assignment.PropertyName) == "Path");
                var mode = node.PropertyAssignments.FirstOrDefault(assignment => LocalProperty(assignment.PropertyName) == "Mode")?.Value ??
                    node.PropertyElements.FirstOrDefault(property => LocalProperty(property.PropertyName) == "Mode")?.TextContent;
                var pathElement = node.PropertyElements.FirstOrDefault(property => LocalProperty(property.PropertyName) == "Path");
                // Object-valued Path/Mode are dynamic and remain native.
                var supportsPathCheck = !explicitSource && (pathElement is null || pathElement.ObjectValues.IsEmpty) &&
                    !node.PropertyElements.Any(property => LocalProperty(property.PropertyName) == "Mode" && !property.ObjectValues.IsEmpty);
                var bindingPath = path?.Value ?? pathElement?.TextContent ?? "";
                var line = path?.Line ?? pathElement?.Line ?? node.Line;
                var column = path?.Column ?? pathElement?.Column ?? node.Column;
                if (findings is not null)
                {
                    var sourceNames = node.PropertyAssignments.Select(a => LocalProperty(a.PropertyName))
                        .Concat(node.PropertyElements.Select(p => LocalProperty(p.PropertyName)));
                    AddMigrationFinding(findings, bindingPath, mode, current, line, column, supportsPathCheck,
                        plan: null, ownDesignHint is not null,
                        unverifiedReason: DescribeUnverifiedBinding(sourceNames, bindingPath, supportsPathCheck),
                        usesCodeBehindHint: ownCodeBehindHint, reviewReason: "Binding elements need manual migration.",
                        authored: migrationEdits);
                    if (path is not null)
                        observe?.Invoke(path, supportsPathCheck && ownDesignHint is null ? current.DataType : null,
                            findings[findings.Count - 1]);
                }
                else if (supportsPathCheck)
                    ValidatePath(bindingPath, mode, current, line, column, authoredAssignment: path);
                else if (pageNames is not null && explicitSource && !string.IsNullOrWhiteSpace(node.DataType) &&
                    (pathElement is null || pathElement.ObjectValues.IsEmpty) &&
                    !node.PropertyElements.Any(property => LocalProperty(property.PropertyName) == "Mode" && !property.ObjectValues.IsEmpty) &&
                    WpfKnownTypeResolver.TryResolve("System.Windows.Data", "Binding", compilation, out var binding) &&
                    binding is not null && SymbolEqualityComparer.Default.Equals(type, binding) && UsesFindAncestor(node, binding, current))
                    ValidatePath(bindingPath, mode, current, line, column, ancestorDataContext: true, authoredAssignment: path);
            }
            var directTarget = pageNames is not null && !ReferenceEquals(node, document.RootObject) && node.FactoryMethod is null
                ? type : null;
            foreach (var assignment in node.PropertyAssignments)
            {
                if (nativeRowTypes && WpfDataGridRowType.IsDeclaration(assignment)) continue;
                var assignmentContext = WpfSemanticBinder.ResolvePropertyValueContext(assignment.PropertyName, assignment.XmlNamespace,
                    node.XmlNamespace, type, current, scope.InheritedContext);
                if (WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
                        node, type, current, "Value"))
                    assignmentContext = setterValueContext;
                if (useColumnHint && WpfDataGridRowType.CanUseInferredRowType(assignment.PropertyName, assignment.XmlNamespace,
                        node.XmlNamespace, type, current))
                    assignmentContext = current.WithDataType(columnRowType);
                if ((resourceDictionary || nativeRowTypes) && WpfNativeGridViewRowType.IsDisplayMemberBinding(
                        assignment.PropertyName, assignment.XmlNamespace, node, type, assignmentContext))
                    assignmentContext = WpfNativeGridViewRowType.WithDisplayBindingRow(assignmentContext, node, gridViewColumnRowType);
                if (findings is null)
                    ValidateMarkup(assignment, assignmentContext, node, directTarget, pageNames, itemsSourceType);
                else
                    InspectMarkup(node, type, assignment, assignmentContext, findings, migrationEdits, resources,
                        EffectiveDesignHint(assignmentContext, ReferenceEquals(assignmentContext, scope.InheritedContext)),
                        ownCodeBehindHint && SymbolEqualityComparer.Default.Equals(assignmentContext.DataType, current.DataType),
                        observe, cancellationToken);
            }
            foreach (var property in node.PropertyElements)
            {
                var inheritedValueContext = scope.InheritedContext.WithXmlNamespaces(property.XmlNamespaces);
                var valueContext = WpfSemanticBinder.ResolvePropertyValueContext(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, type, current.WithXmlNamespaces(property.XmlNamespaces), inheritedValueContext);
                if (formContent is not null && property.PropertyName is "Children" or "Form.Children")
                    valueContext = formContent;
                var usesInheritedValue = ReferenceEquals(valueContext, inheritedValueContext);
                var nestedStyleScope = styleScope;
                if (WpfNativeStyleScope.IsSetterProperty(property.PropertyName, property.XmlNamespace,
                        node, type, current.WithXmlNamespaces(property.XmlNamespaces), "Value"))
                {
                    valueContext = setterValueContext;
                    nestedStyleScope = null;
                }
                if (WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, current) ||
                    ((resourceDictionary || nativeRowTypes) && WpfNativeDictionaryTypeScopes.IsTemplateResources(
                        property.PropertyName, property.XmlNamespace, node.XmlNamespace, type, valueContext)) ||
                    WpfNativeStyleScope.IsStyleProperty(property.PropertyName,
                        property.XmlNamespace, node, type, current.WithXmlNamespaces(property.XmlNamespaces), "Resources"))
                {
                    valueContext = valueContext.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
                    if (resourceDictionary) valueContext = valueContext.WithoutCompiledBindings();
                    nestedStyleScope = null;
                }
                valueContext = valueContext.WithXmlNamespaces(property.XmlNamespaces);
                if (controlTriggerType is not null && WpfNativeMarkupRewriter.IsCanonicalProperty(
                        property.PropertyName, property.XmlNamespace, node.XmlNamespace, type, valueContext,
                        "System.Windows.Controls", "ControlTemplate", "Triggers"))
                    valueContext = valueContext.WithDataType(controlTriggerType);
                if (nativeRowTypes && useColumnHint && WpfDataGridRowType.IsRowBindingProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, valueContext))
                    valueContext = valueContext.WithDataType(columnRowType);
                if ((resourceDictionary || nativeRowTypes) && WpfNativeGridViewRowType.IsDisplayMemberBinding(
                        property.PropertyName, property.XmlNamespace, node, type, valueContext))
                    valueContext = WpfNativeGridViewRowType.WithDisplayBindingRow(valueContext, node, gridViewColumnRowType);
                var directColumnHint = effectiveRowType is not null &&
                    WpfDataGridRowType.IsColumnsProperty(property, node.XmlNamespace, type,
                        current.WithXmlNamespaces(property.XmlNamespaces)) ? effectiveRowType : null;
                var directGridViewRowType = itemsSourceType is not null &&
                    WpfNativeGridViewRowType.IsInlineView(property, node, type, valueContext) ? itemsSourceType
                    : gridViewRowType is not null && WpfNativeGridViewRowType.IsColumnsProperty(property, node, type, valueContext)
                        ? gridViewRowType : null;
                var directItemTemplateSource = itemsSourceType is not null &&
                    WpfNativeItemsSourceType.IsInlineItemTemplate(property, node, type, valueContext, resources)
                    ? itemsSourceType
                    : WpfDataGridRowType.InferInlineRowDetailsTemplate(property, node, type, valueContext, effectiveRowType) ??
                        WpfDataGridRowType.InferInlineCellTemplate(property, node, type, valueContext, columnRowType) ??
                        WpfNativeGridViewRowType.InferInlineCellTemplate(property, node, type, valueContext, gridViewColumnRowType);
                foreach (var value in property.ObjectValues)
                    Walk(value, valueContext, directColumnHint, nestedStyleScope, directItemTemplateSource,
                        EffectiveDesignHint(valueContext, usesInheritedValue), directGridViewRowType,
                        ownCodeBehindHint && SymbolEqualityComparer.Default.Equals(valueContext.DataType, current.DataType));
            }
            foreach (var child in node.ConstructorArguments) Walk(child, current, inheritedDesignHint: ownDesignHint, inheritedCodeBehindHint: ownCodeBehindHint);
            var childContext = formContent ?? (isClasslessControlTemplate ? current.WithCompiledBindings() : current);
            // Migration sees the authored tree, before Native lowers these bodies
            // into templates. A property on the view cannot prove a row's binding.
            var repeat = findings is not null && node.XmlNamespace == WpfXmlNamespaces.TypedXaml && node.XmlTypeName == "For";
            if (findings is not null &&
                (node.XmlNamespace == WpfXmlNamespaces.TypedXaml && node.XmlTypeName is "Loaded" or "When" ||
                 node.XmlNamespace == WpfXmlNamespaces.Presentation && node.XmlTypeName == "ContentControl" &&
                 node.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "DetailOf" } or
                     { XmlNamespace: WpfXmlNamespaces.TypedXaml, PropertyName: "ContentControl.DetailOf" })))
                childContext = childContext.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            // The authored detail has a direct child. Native preparation places
            // that child in a DataTemplate at the source attribute's coordinates.
            if (node.XmlTypeName == "ContentControl" && preparation?.BoundScopeTypes is { } details &&
                node.PropertyAssignments.FirstOrDefault(a => a.PropertyName is "DetailOf" or "ContentControl.DetailOf") is { } source &&
                details.Types.TryGetValue((source.Line, source.Column), out var selected) &&
                WpfValidationTargetTypes.TryMap(selected, details.Compilation, compilation, out var detailType))
                childContext = childContext.WithDataType(detailType as INamedTypeSymbol).WithoutElementNames();
            var directGridViewChildRow = gridViewRowType is not null && WpfNativeGridViewRowType.HasDirectColumns(node, type, current)
                ? gridViewRowType : null;
            foreach (var child in node.ChildObjects)
                Walk(child, repeat && child is not { XmlNamespace: WpfXmlNamespaces.TypedXaml, XmlTypeName: "Empty" }
                        ? childContext.WithDataType(null, MissingDataTypeReason.ScopeBoundary) : childContext,
                    styleScope: styleScope, inheritedDesignHint: editForm ? null : ownDesignHint,
                    gridViewRowType: directGridViewChildRow, inheritedCodeBehindHint: editForm ? false : ownCodeBehindHint);

            DesignTypeHint? EffectiveDesignHint(BindingContext valueContext, bool inheritsParent)
            {
                if (valueContext.DataType is null) return null;
                if (inheritsParent && SymbolEqualityComparer.Default.Equals(valueContext.DataType, scope.InheritedContext.DataType))
                    return inheritedDesignHint;
                return SymbolEqualityComparer.Default.Equals(valueContext.DataType, current.DataType) ? ownDesignHint : null;
            }
        }

        bool IsA(INamedTypeSymbol? type, string metadataName)
        {
            if (type is null) return false;
            INamedTypeSymbol? expected;
            if (resourceDictionary || nativeRowTypes)
            {
                if (metadataName == "System.Windows.Controls.DataGridColumn")
                {
                    // DataGridColumn is outside BAML's fixed known-type table.
                    // Anchor this boundary to the target PresentationFramework,
                    // rather than a source type with the same metadata name.
                    if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation,
                            out var frameworkElement) || frameworkElement is null) return false;
                    var assembly = frameworkElement.ContainingAssembly;
                    expected = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
                }
                else
                {
                    var separator = metadataName.LastIndexOf('.');
                    if (!WpfKnownTypeResolver.TryResolve(metadataName.Substring(0, separator),
                            metadataName.Substring(separator + 1), compilation, out expected)) return false;
                }
            }
            else expected = compilation.GetTypeByMetadataName(metadataName);
            return expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);
        }
    }

    private static string LocalProperty(string name)
        => XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out _, out var local) ? local : name;

    private static bool HasExplicitSource(string name) => name is "Source" or "RelativeSource" or "ElementName" or "XPath";

    private static ITypeSymbol? ValidatePath(string path, string? mode, BindingContext context, int line, int column,
        bool ancestorDataContext = false, string? defaultTwoWayTarget = null, XamlPropertyAssignment? authoredAssignment = null,
        bool allowTypoRepair = false)
    {
        var authoredPath = NormalizePath(path);
        path = authoredPath;
        if (ancestorDataContext)
        {
            if (!path.StartsWith(DataContextPrefix, StringComparison.Ordinal)) return null;
            path = path.Substring(DataContextPrefix.Length);
        }

        var effectiveMode = NormalizeMode(mode);
        var check = CheckPath(path, effectiveMode, context.DataType,
            requireStableEndpoint: defaultTwoWayTarget is not null && effectiveMode == "Default");
        if (check.Error is { } error)
        {
            var diagnostic = new DiagnosticInfo(DiagnosticId, "Binding path '" + authoredPath + "': " + error,
                context.Document.FilePath, line, column, IsError: false);
            context.Diagnostics.Add(diagnostic);
            if (authoredAssignment is { Condition: null } && check.MissingMember is { } missing &&
                context.RecordMissingBindingMember is { } record)
            {
                // A custom target can inherit or override BindsTwoWayByDefault.
                var repairMode = effectiveMode == "Default" ? "TwoWay" : effectiveMode;
                record(diagnostic, authoredAssignment, ancestorDataContext ? missing.Index + 1 : missing.Index, missing.Name,
                    allowTypoRepair && missing.Receiver is { } receiver
                        ? () => SuggestOrdinaryMember(path, repairMode, context.DataType, receiver, missing.Index, missing.Name)
                        : null);
            }
        }
        else if (defaultTwoWayTarget is not null && effectiveMode == "Default" && check.Endpoint is { } endpoint &&
            endpoint.SetMethod?.DeclaredAccessibility != Accessibility.Public)
            context.Diagnostics.Add(new DiagnosticInfo(DefaultTwoWayDiagnosticId,
                "Binding path '" + authoredPath + "': '" + endpoint.Name + "' on '" + endpoint.ContainingType.ToDisplayString() +
                "' has no public setter. Stock " + defaultTwoWayTarget + " binds TwoWay by default.",
                context.Document.FilePath, line, column, IsError: false));
        return check.ValueType;
    }

    private static string NormalizePath(string path) => XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();

    private static string NormalizeMode(string? mode) => mode is null ? "Default" : NormalizePath(mode);

    private static string? SuggestOrdinaryMember(string path, string mode, ITypeSymbol? source, INamedTypeSymbol receiver,
        int index, string misspelling)
    {
        if (!receiver.IsSealed)
            return null;

        var spelling = new WpfPropertySpelling(misspelling);
        foreach (var property in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver)
                     .SelectMany(type => type.GetMembers().OfType<IPropertySymbol>()))
        {
            if (property.CanBeReferencedByName && WpfCompiledBinding.IsSupportedPathProperty(property, mode == "OneWayToSource"))
                spelling.Consider(property.Name);
        }

        if (spelling.IsAmbiguous || spelling.Best is not { } replacement)
            return null;

        var members = path.Split('.');
        members[index] = replacement;
        var revised = CheckPath(string.Join(".", members), mode, source, requireStablePath: true);
        return revised.Error is null && revised.Endpoint is { } endpoint &&
            (mode is not ("TwoWay" or "OneWayToSource") ||
             endpoint.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
                ? replacement : null;
    }

    private static (ITypeSymbol? ValueType, IPropertySymbol? Endpoint, string? Error,
        (int Index, string Name, INamedTypeSymbol? Receiver)? MissingMember) CheckPath(string path, string mode, ITypeSymbol? source,
        bool requireStableEndpoint = false, bool requireStablePath = false)
    {
        if (source is null || mode is not ("Default" or "OneWay" or "OneTime" or "TwoWay" or "OneWayToSource"))
            return default;
        if (!TryParseSimplePath(path, out var segments)) return default;
        IPropertySymbol? endpointProperty = null;
        var stableEndpoint = true;
        for (var index = 0; index < segments.Length; index++)
        {
            if (IsRuntimeShaped(source) || requireStablePath && source is not INamedTypeSymbol { IsSealed: true })
                return default;
            var name = segments[index].MemberName;
            var receiver = source as INamedTypeSymbol;
            var property = TypeMemberFinder.FindProperty(receiver, name);
            if (property?.IsStatic == true || requireStablePath && property is not null &&
                !WpfCompiledBinding.HasUnambiguousPropertyIdentity(receiver!, property))
                return default;
            var endpoint = index == segments.Length - 1;
            var reads = !endpoint || mode != "OneWayToSource";
            var writes = endpoint && mode is "TwoWay" or "OneWayToSource";
            string? error = null;
            if (property is null || property.IsIndexer)
                error = "'" + name + "' is not an instance property on '" + source.ToDisplayString() + "'.";
            else if (reads && property.GetMethod?.DeclaredAccessibility != Accessibility.Public)
                error = "Property '" + name + "' on '" + source.ToDisplayString() + "' requires a public getter.";
            else
            {
                // WPF resolves every member on the runtime receiver. A derived
                // source can hide even a getter-only property with a writable one.
                if (requireStableEndpoint && (receiver is null ||
                    receiver.IsReferenceType && !receiver.IsSealed ||
                    !WpfCompiledBinding.HasUnambiguousPropertyIdentity(receiver, property)))
                    stableEndpoint = false;
                if (writes && stableEndpoint && property.SetMethod?.DeclaredAccessibility != Accessibility.Public)
                    error = "Property '" + name + "' on '" + source.ToDisplayString() + "' requires a public setter for " + mode + ".";
            }
            if (error is not null) return (null, null, error, property is null ? (index, name, receiver) : null);
            endpointProperty = property!;
            source = endpointProperty.Type;
        }
        return (source, stableEndpoint ? endpointProperty : null, null, null);
    }

    private static void InspectMarkup(XamlObjectNode node, INamedTypeSymbol? type, XamlPropertyAssignment assignment,
        BindingContext context, ImmutableArray<WpfBindingMigrationFinding>.Builder findings,
        WpfBindingMigrationEdits? migrationEdits, WpfNativeResourceLookup? resources, DesignTypeHint? designHint, bool usesCodeBehindHint,
        BindingObserver? observe, CancellationToken cancellationToken)
    {
        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(assignment.Value) ||
            !MarkupParser.TryParseMarkupExtension(assignment.Value, out var markup) ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding) return;

        var path = markup.PositionalArguments.IsEmpty ? "" : markup.PositionalArguments[0];
        var paths = markup.Arguments.Where(argument => argument.IsNamed &&
            string.Equals(argument.Name, "Path", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (paths.Length != 0) path = paths[0].Value;
        markup.NamedArguments.TryGetValue("Mode", out var mode);
        var supportsPathCheck = assignment.Condition is null && node.Condition is null &&
            paths.Length <= 1 && (paths.Length == 0 || paths[0].Name == "Path") &&
            markup.PositionalArguments.Length + paths.Length <= 1 &&
            markup.Arguments.Count(argument => string.Equals(argument.Name, "Mode", StringComparison.OrdinalIgnoreCase)) <= 1 &&
            !markup.NamedArguments.Keys.Any(name => HasExplicitSource(name) || name == "BindsDirectlyToSource");
        var directProperty = !ReferenceEquals(node, context.Document.RootObject) &&
            assignment.XmlNamespace.Length == 0 && !assignment.IsAttached;
        var oneWayTarget = directProperty && type is not null && node.FactoryMethod is null &&
            node.XmlNamespace == WpfXmlNamespaces.Presentation &&
            IsStockOneWayTarget(type, assignment.PropertyName, context.Compilation);
        var declaredMode = NormalizeMode(mode);
        var effectiveMode = declaredMode;
        if (effectiveMode == "Default")
        {
            if (oneWayTarget ||
                (directProperty && type is not null && node.FactoryMethod is null &&
                    node.XmlNamespace == WpfXmlNamespaces.Presentation &&
                    IsStockOneWayDisplayProperty(type, assignment.PropertyName, context.Compilation)) ||
                (assignment.IsAttached && assignment.XmlNamespace.Length == 0 &&
                    IsStockOneWayAttachedProperty(assignment.PropertyName)))
                effectiveMode = "OneWay";
            else if (directProperty && type is not null &&
                WpfCompiledBinding.IsStockEditableTarget(type, assignment.PropertyName, context.Compilation))
                effectiveMode = "TwoWay";
        }

        MarkupExtensionArgument? option = null;
        var display = directProperty && effectiveMode == "OneWay" && assignment.Value.EndsWith("}", StringComparison.Ordinal) &&
            type is not null && node.FactoryMethod is null && node.XmlNamespace == WpfXmlNamespaces.Presentation &&
            CanMigrateDisplay(markup, node, type, assignment, context, resources, oneWayTarget, out option);
        markup.NamedArguments.TryGetValue("UpdateSourceTrigger", out var trigger);
        var updateTrigger = trigger is null ? null : NormalizePath(trigger);
        var editableText = effectiveMode == "TwoWay" && designHint is null &&
            directProperty && assignment.PropertyName == "Text" && node.FactoryMethod is null &&
            node.XmlNamespace == WpfXmlNamespaces.Presentation &&
            assignment.Value.EndsWith("}", StringComparison.Ordinal) &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "TextBox", context.Compilation, out var stockTextBox) &&
            stockTextBox is not null && SymbolEqualityComparer.Default.Equals(type, stockTextBox) &&
            markup.Arguments.All(argument => !argument.IsNamed || argument.Name is "Path" or "Mode" or "UpdateSourceTrigger") &&
            markup.Arguments.Count(argument => argument.Name == "UpdateSourceTrigger") <= 1 &&
            updateTrigger is null or "Default" or "LostFocus" or "PropertyChanged" or "Explicit";

        var normalizedPath = NormalizePath(path);
        var visible = false;
        var canConvert = !usesCodeBehindHint && supportsPathCheck && context.Document.IsClassBacked && context.CompiledBindingsAllowed &&
            markup.PositionalArguments.Length + paths.Length == 1 && (display || editableText) &&
            HasSupportedConversionSource(context, normalizedPath, node, type!, assignment.PropertyName, editableText,
                option, cancellationToken, out visible);

        var replacementMode = display ? "OneWay" : mode is null ? null : declaredMode;
        var plan = canConvert ? migrationEdits?.Plan(assignment.Line, assignment.Column, assignment.PropertyName, assignment.Value,
            normalizedPath, replacementMode, updateTrigger, designHint?.DataContext, designHint?.TypeToken,
            WpfMarkupExtensionSemantics.IsImplicitExtension(visible ? "Visible" : "Bind", assignment.Value, context),
            visible, option) : null;
        var target = type?.Name + "." + assignment.PropertyName;
        AddMigrationFinding(findings, path, effectiveMode, context, assignment.Line, assignment.Column, supportsPathCheck,
            plan, designHint is not null, requireStableEndpoint: declaredMode == "Default" && effectiveMode == "TwoWay",
            targetName: target,
            unverifiedReason: DescribeUnverifiedBinding(markup.NamedArguments.Keys, normalizedPath, supportsPathCheck),
            usesCodeBehindHint: usesCodeBehindHint, reviewReason: plan is null && observe is not null ? ReviewReason() : null,
            authored: migrationEdits);
        observe?.Invoke(assignment, supportsPathCheck && designHint is null && !usesCodeBehindHint ? context.DataType : null, findings[findings.Count - 1]);

        string ReviewReason()
        {
            var option = markup.NamedArguments.Keys.FirstOrDefault(name => name is not ("Path" or "Mode" or "UpdateSourceTrigger"));
            if (option is not null) return option + " needs manual migration.";
            if (normalizedPath.Contains(".")) return "Automatic migration requires a single source property.";
            if (!display && !editableText) return target + " with Mode=" + effectiveMode + " needs manual migration.";
            return "Could not verify equivalent updates for " + target + ".";
        }
    }

    internal static IPropertySymbol? ResolveStableProperty(string path, ITypeSymbol? source) =>
        CheckPath(path, "OneWay", source, requireStablePath: true).Endpoint;

    private static readonly HashSet<string> StockOneWayAttachedProperties = new(StringComparer.Ordinal)
    {
        "AutomationProperties.Name", "AutomationProperties.HelpText", "AutomationProperties.AutomationId",
        "ToolTipService.ToolTip", "ToolTipService.IsEnabled",
        "Panel.ZIndex", "Grid.Row", "Grid.Column", "Grid.RowSpan", "Grid.ColumnSpan",
        "DockPanel.Dock", "Canvas.Left", "Canvas.Top", "Canvas.Right", "Canvas.Bottom",
        "TextBlock.Foreground", "TextBlock.FontWeight", "TextBlock.FontSize"
    };

    private static bool IsStockOneWayAttachedProperty(string name) =>
        StockOneWayAttachedProperties.Contains(name);

    private static readonly HashSet<string> StockOneWayFrameworkElementProperties = new(StringComparer.Ordinal)
    {
        "Visibility", "Opacity", "ToolTip", "IsHitTestVisible", "Cursor", "Tag", "AllowDrop",
        "Margin", "Width", "Height", "MinWidth", "MaxWidth", "MinHeight", "MaxHeight",
        "HorizontalAlignment", "VerticalAlignment", "FlowDirection", "Focusable", "IsTabStop",
        "Foreground", "Background", "BorderBrush", "BorderThickness", "CornerRadius",
        "FontFamily", "FontSize", "FontWeight", "FontStyle", "Padding",
        "HorizontalContentAlignment", "VerticalContentAlignment",
        "Content", "Header", "Title", "Command", "CommandParameter", "IsDefault", "IsCancel",
        "IsReadOnly", "IsIndeterminate", "Minimum", "Maximum", "Source", "DataContext", "Style",
        "ItemTemplate", "ContentTemplate", "DisplayMemberPath", "SelectedValuePath",
        "TextWrapping", "TextTrimming", "TextAlignment", "MaxLength", "IsThreeState",
        "Orientation", "Stretch", "Icon", "InputGestureText", "StaysOpenOnClick",
        "CanUserSort", "CanUserResize", "CanUserReorder", "CanUserAddRows", "CanUserDeleteRows",
        "AutoGenerateColumns", "SelectionMode", "NavigateUri",
        "Fill", "Stroke", "StrokeThickness", "Data"
    };

    private static bool IsStockOneWayDisplayProperty(INamedTypeSymbol target, string name, Compilation compilation)
    {
        if (!StockOneWayFrameworkElementProperties.Contains(name)) return false;
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var element) ||
            element is null || !SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, element.ContainingAssembly))
            return false;
        var supportedBase = TypeMemberFinder.IsSameOrDerivedFrom(target, element) ||
            (WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkContentElement", compilation, out var contentElement) &&
                contentElement is not null && TypeMemberFinder.IsSameOrDerivedFrom(target, contentElement)) ||
            (WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "DataGridColumn", compilation, out var gridColumn) &&
                gridColumn is not null && TypeMemberFinder.IsSameOrDerivedFrom(target, gridColumn));
        return supportedBase && !WpfCompiledBinding.IsStockEditableTarget(target, name, compilation);
    }

    private static bool IsStockOneWayTarget(INamedTypeSymbol target, string name, Compilation compilation)
    {
        if (name is not ("Text" or "Command" or "ItemsSource" or "IsEnabled") ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Control", compilation, out var control) ||
            control is null || !SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, control.ContainingAssembly))
            return false;

        return name switch
        {
            "Text" => target.ToDisplayString() == "System.Windows.Controls.TextBlock",
            "Command" => target.ToDisplayString() is "System.Windows.Controls.Button" or "System.Windows.Controls.MenuItem" or
                "System.Windows.Controls.CheckBox" or "System.Windows.Controls.RadioButton" or
                "System.Windows.Controls.Primitives.ToggleButton" or "System.Windows.Controls.Primitives.RepeatButton",
            "ItemsSource" => target.ToDisplayString() is "System.Windows.Controls.ItemsControl" or "System.Windows.Controls.ListBox" or
                "System.Windows.Controls.ListView" or "System.Windows.Controls.ComboBox" or "System.Windows.Controls.DataGrid" or
                "System.Windows.Controls.TreeView" or "System.Windows.Controls.TabControl",
            _ => WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var element) &&
                element is not null && TypeMemberFinder.IsSameOrDerivedFrom(target, element)
        };
    }

    private static bool HasSupportedConversionSource(BindingContext context, string path, XamlObjectNode node, INamedTypeSymbol target,
        string targetProperty, bool requireWritable, MarkupExtensionArgument? option, CancellationToken cancellationToken, out bool visible)
    {
        visible = false;
        if (context.Compilation is not CSharpCompilation compilation || !SyntaxFacts.IsValidIdentifier(path) ||
            SyntaxFacts.GetKeywordKind(path) != SyntaxKind.None ||
            context.DataType is not { TypeKind: TypeKind.Class } sourceType ||
            !sourceType.IsSealed && (requireWritable || !HasClosedModelType(sourceType, compilation, cancellationToken)) ||
            !context.Compilation.IsSymbolAccessibleWithin(sourceType, context.Compilation.Assembly) ||
            !WpfCompiledBinding.IsReadSource(sourceType, requiresNotifications: true, explicitSource: false))
            return false;

        // WPF resolves the name against the runtime receiver, including hidden members.
        // Keep late-bound paths in place unless the resulting member identity is stable.
        var members = sourceType.GetMembers(path);
        if (members.Length != 1 || members[0] is not IPropertySymbol property ||
            !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) ||
            !WpfCompiledBinding.HasUnambiguousPropertyIdentity(sourceType, property))
            return false;

        if (option is { Name: "StringFormat" } literal) return IsSupportedDisplayFormat(property.Type, literal);
        if (option is { Name: "Converter" })
        {
            // Visible requires bool. A nullable source must keep the WPF converter
            // so that null and false both collapse, including after a live update.
            visible = property.Type.SpecialType == SpecialType.System_Boolean;
            return visible || WpfExpressionPaths.UnwrapNullable(property.Type).SpecialType == SpecialType.System_Boolean;
        }
        if (targetProperty == "Text")
            return property.Type.SpecialType == SpecialType.System_String &&
                (!requireWritable || property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false });
        if (targetProperty == "IsEnabled") return property.Type.SpecialType == SpecialType.System_Boolean;

        // Only a direct reference assignment preserves WPF's value without a converter.
        if (property.Type.TypeKind is TypeKind.Dynamic or TypeKind.Error || !property.Type.IsReferenceType ||
            property.Type.SpecialType == SpecialType.System_String ||
            TypeMemberFinder.FindProperty(target, targetProperty) is not { } destination)
            return false;
        var conversion = compilation.ClassifyConversion(property.Type, destination.Type);
        if (conversion.IsIdentity) return true;
        // A stronger command type can introduce parameter diagnostics (TX0225).
        // Preserve the stock pair unless the command is declared as plain ICommand.
        if (targetProperty == "Command" &&
            (node.PropertyAssignments.Any(item => LocalProperty(item.PropertyName) == "CommandParameter") ||
             node.PropertyElements.Any(item => LocalProperty(item.PropertyName) == "CommandParameter")))
            return false;
        return conversion.IsImplicit && conversion.IsReference;
    }

    private static readonly ConditionalWeakTable<Compilation, ImmutableHashSet<INamedTypeSymbol>> ModelBaseTypes = new();

    internal static bool HasClosedModelType(INamedTypeSymbol source, Compilation compilation, CancellationToken token)
    {
        // No outside assembly can derive from this model. Check the entire current
        // compilation as well, including nested and generated types, once per snapshot.
        if (source.IsAbstract || !SymbolEqualityComparer.Default.Equals(source.ContainingAssembly, compilation.Assembly) ||
            source.DeclaredAccessibility != Accessibility.Internal &&
                source.InstanceConstructors.Any(ctor => ctor.DeclaredAccessibility is
                    Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal) ||
            compilation.Assembly.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InternalsVisibleToAttribute"))
            return false;

        var bases = ModelBaseTypes.GetValue(compilation, current =>
            current.GetSymbolsWithName(static _ => true, SymbolFilter.Type, token)
                .OfType<INamedTypeSymbol>().Select(type => type.BaseType?.OriginalDefinition)
                .OfType<INamedTypeSymbol>().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));
        return !bases.Contains(source.OriginalDefinition);
    }

    private static string? DescribeUnverifiedBinding(IEnumerable<string> optionNames, string path, bool supportsPathCheck)
    {
        if (!supportsPathCheck)
        {
            foreach (var name in optionNames)
            {
                if (string.Equals(name, "RelativeSource", StringComparison.OrdinalIgnoreCase))
                    return "The binding uses RelativeSource.";
                if (string.Equals(name, "ElementName", StringComparison.OrdinalIgnoreCase))
                    return "The binding uses ElementName.";
                if (string.Equals(name, "Source", StringComparison.OrdinalIgnoreCase))
                    return "The binding uses an explicit Source.";
                if (string.Equals(name, "BindsDirectlyToSource", StringComparison.OrdinalIgnoreCase))
                    return "The binding uses BindsDirectlyToSource.";
            }
            return null;
        }
        var trimmed = NormalizePath(path);
        if (trimmed.Length == 0 || trimmed == ".")
            return "The binding targets the current DataContext directly.";
        if (trimmed.Contains('('))
            return "The binding uses an attached-property path.";
        return null;
    }

    private static INamedTypeSymbol? InferCodeBehindDataContextType(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (!document.IsClassBacked || string.IsNullOrWhiteSpace(document.ClassFullName)) return null;
        var viewType = compilation.GetTypeByMetadataName(document.ClassFullName!);
        if (viewType is null) return null;

        INamedTypeSymbol? inferred = null;
        var ambiguous = false;

        void Record(ITypeSymbol? candidate)
        {
            if (ambiguous || candidate is not INamedTypeSymbol named ||
                named.TypeKind is TypeKind.Error or TypeKind.Dynamic ||
                named.SpecialType == SpecialType.System_Object) return;
            if (inferred is null) inferred = named;
            else if (!SymbolEqualityComparer.Default.Equals(inferred, named)) ambiguous = true;
        }

        static bool IsDataContextAccess(ExpressionSyntax expr) =>
            expr is IdentifierNameSyntax { Identifier.ValueText: "DataContext" } ||
            expr is MemberAccessExpressionSyntax
            {
                Expression: ThisExpressionSyntax,
                Name: IdentifierNameSyntax { Identifier.ValueText: "DataContext" }
            };

        foreach (var reference in viewType.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax(cancellationToken);
            var model = compilation.GetSemanticModel(syntax.SyntaxTree);
            var dataContextHandlers = new HashSet<string>(StringComparer.Ordinal);

            foreach (var assignment in syntax.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (assignment.IsKind(SyntaxKind.AddAssignmentExpression) &&
                    (assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "DataContextChanged" } ||
                     assignment.Left is MemberAccessExpressionSyntax
                     {
                         Expression: ThisExpressionSyntax,
                         Name: IdentifierNameSyntax { Identifier.ValueText: "DataContextChanged" }
                     }))
                {
                    if (assignment.Right is IdentifierNameSyntax handlerName)
                        dataContextHandlers.Add(handlerName.Identifier.ValueText);
                    else if (assignment.Right is AnonymousFunctionExpressionSyntax lambda)
                        InspectDataContextChangedBody(lambda, model, Record, cancellationToken);
                    continue;
                }

                if (!assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || !IsDataContextAccess(assignment.Left))
                    continue;
                if (assignment.Right.IsKind(SyntaxKind.NullLiteralExpression) ||
                    assignment.Right.IsKind(SyntaxKind.DefaultLiteralExpression)) continue;
                var rhsType = model.GetTypeInfo(assignment.Right, cancellationToken).Type;
                if (rhsType is null || rhsType.SpecialType == SpecialType.System_Object) return null;
                Record(rhsType);
            }

            foreach (var binary in syntax.DescendantNodes().OfType<BinaryExpressionSyntax>())
            {
                if (!binary.IsKind(SyntaxKind.AsExpression) || !IsDataContextAccess(binary.Left)) continue;
                Record(model.GetTypeInfo(binary.Right, cancellationToken).Type);
            }

            foreach (var isPattern in syntax.DescendantNodes().OfType<IsPatternExpressionSyntax>())
            {
                if (!IsDataContextAccess(isPattern.Expression)) continue;
                RecordPatternType(isPattern.Pattern, model, Record, cancellationToken);
            }

            foreach (var cast in syntax.DescendantNodes().OfType<CastExpressionSyntax>())
            {
                if (!IsDataContextAccess(cast.Expression)) continue;
                Record(model.GetTypeInfo(cast.Type, cancellationToken).Type);
            }

            if (dataContextHandlers.Count > 0)
            {
                foreach (var method in syntax.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (dataContextHandlers.Contains(method.Identifier.ValueText))
                        InspectDataContextChangedBody(method, model, Record, cancellationToken);
                }
            }

            if (ambiguous) return null;
        }
        return ambiguous ? null : inferred;

        static void InspectDataContextChangedBody(SyntaxNode container, SemanticModel model,
            Action<ITypeSymbol?> record, CancellationToken token)
        {
            static bool IsNewValueAccess(ExpressionSyntax expr) =>
                expr is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "NewValue" };

            foreach (var binary in container.DescendantNodes().OfType<BinaryExpressionSyntax>())
                if (binary.IsKind(SyntaxKind.AsExpression) && IsNewValueAccess(binary.Left))
                    record(model.GetTypeInfo(binary.Right, token).Type);

            foreach (var isPattern in container.DescendantNodes().OfType<IsPatternExpressionSyntax>())
                if (IsNewValueAccess(isPattern.Expression))
                    RecordPatternType(isPattern.Pattern, model, record, token);
        }

        static void RecordPatternType(PatternSyntax pattern, SemanticModel model,
            Action<ITypeSymbol?> record, CancellationToken token)
        {
            if (pattern is DeclarationPatternSyntax decl)
                record(model.GetTypeInfo(decl.Type, token).Type);
            else if (pattern is TypePatternSyntax typePat)
                record(model.GetTypeInfo(typePat.Type, token).Type);
            else if (pattern is RecursivePatternSyntax { Type: { } recType })
                record(model.GetTypeInfo(recType, token).Type);
        }
    }

    private static void AddMigrationFinding(ImmutableArray<WpfBindingMigrationFinding>.Builder findings, string path,
        string? mode, BindingContext context, int line, int column, bool supportsPathCheck,
        WpfBindingMigrationEdits.EditPlan? plan, bool usesDesignHint, bool requireStableEndpoint = false,
        string? targetName = null, string? unverifiedReason = null, bool usesCodeBehindHint = false,
        string? reviewReason = null, WpfBindingMigrationEdits? authored = null)
    {
        path = NormalizePath(path);
        var effectiveMode = NormalizeMode(mode);
        var check = supportsPathCheck ? CheckPath(path, effectiveMode, context.DataType, requireStableEndpoint) : default;
        var needsTargetMetadata = effectiveMode == "Default" && check.ValueType is not null &&
            CheckPath(path, "TwoWay", context.DataType).Error is not null;
        var designNote = usesDesignHint ? " The source type comes from d:DesignInstance."
            : usesCodeBehindHint ? " The source type was inferred from code-behind DataContext." : "";
        WpfBindingMigrationKind kind;
        string message;
        if (check.Error is { } error)
        {
            kind = WpfBindingMigrationKind.Broken;
            message = error + designNote;
        }
        else if (check.ValueType is null)
        {
            kind = WpfBindingMigrationKind.Unverified;
            message = context.DataType is null && supportsPathCheck
                ? "The binding has no statically declared source type."
                : unverifiedReason ?? "The binding uses an unsupported path, option, or runtime source.";
        }
        else if (requireStableEndpoint && check.Endpoint is null)
        {
            kind = WpfBindingMigrationKind.Unverified;
            message = "The stock target binds TwoWay by default, but the writable property depends on the runtime source type." + designNote;
        }
        else if (needsTargetMetadata)
        {
            kind = WpfBindingMigrationKind.Unverified;
            message = "The path has a public getter, but target metadata determines whether a setter is required." + designNote;
        }
        else if (plan.HasValue)
        {
            kind = WpfBindingMigrationKind.Convertible;
            message = effectiveMode == "TwoWay"
                ? "Direct WPF TextBox.Text binding can use tx:Bind with the same mode and source update trigger."
                : "Direct WPF " + targetName + (plan.Value.UsesVisible
                    ? " binding can use tx:Visible with the same Boolean-to-visibility mapping."
                    : " binding can use tx:Bind with Mode=OneWay.") +
                    (usesDesignHint ? " Declare the design type with tx:Scope.DataType for the compiled binding." : "");
        }
        else
        {
            kind = WpfBindingMigrationKind.Valid;
            message = "Path verified against '" + context.DataType!.ToDisplayString() + "'." + designNote;
        }
        findings.Add(new WpfBindingMigrationFinding(kind, context.Document.FilePath, line, column, path, message)
        {
            Edits = kind == WpfBindingMigrationKind.Convertible && plan is { } conversion
                ? conversion.Edits : ImmutableArray<WpfBindingMigrationEdit>.Empty,
            AttributeSpan = kind == WpfBindingMigrationKind.Convertible ? plan?.AttributeSpan : null,
            ReviewReason = kind == WpfBindingMigrationKind.Valid ? reviewReason : null,
            SourceType = kind == WpfBindingMigrationKind.Broken
                ? context.DataType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null,
            TargetMember = kind == WpfBindingMigrationKind.Broken
                ? authored?.TargetIdentity(line, column, targetName) : null
        });
    }

    private sealed record DesignTypeHint(XAttribute DataContext, string? TypeToken);

    private static ImmutableDictionary<(int Line, int Column), DesignTypeHint> ReadDesignTypeHints(XElement root,
        CancellationToken cancellationToken)
    {
        var hints = ImmutableDictionary.CreateBuilder<(int Line, int Column), DesignTypeHint>();
        XNamespace design = WpfXmlNamespaces.BlendDesign;
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.Attribute(design + "DataContext") is not { } dataContext) continue;
            // An unsupported design declaration starts a new design scope as well.
            hints[WpfBindingMigrationEdits.Position(element)] = new DesignTypeHint(dataContext, ReadDesignType(dataContext));
        }
        return hints.ToImmutable();
    }

    internal static string? ReadDesignType(XAttribute dataContext)
    {
        if (dataContext.Parent is not { } element ||
            !MarkupParser.TryParseMarkupExtension(dataContext.Value, out var markup)) return null;
        var separator = markup.Name.IndexOf(':');
        if (separator <= 0 || markup.Name.Substring(separator + 1) != "DesignInstance" ||
            element.GetNamespaceOfPrefix(markup.Name.Substring(0, separator)) != WpfXmlNamespaces.BlendDesign ||
            markup.Arguments.Any(argument => argument.IsNamed && argument.Name is not ("Type" or "IsDesignTimeCreatable")) ||
            markup.Arguments.Count(argument => argument.Name == "Type") > 1) return null;
        if (markup.PositionalArguments.IsEmpty)
            return markup.NamedArguments.TryGetValue("Type", out var type) ? type : null;
        return markup.PositionalArguments.Length == 1 && !markup.NamedArguments.ContainsKey("Type")
            ? markup.PositionalArguments[0] : null;
    }

    internal static bool IsRuntimeShaped(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object || type.TypeKind is TypeKind.Dynamic or TypeKind.TypeParameter ||
            type is not INamedTypeSymbol named) return true;
        if (named.SpecialType == SpecialType.System_Nullable_T) return true;
        if (named.SpecialType == SpecialType.System_String) return false;
        for (var current = named; current is not null; current = current.BaseType)
            if (current.ToDisplayString() is "System.Windows.Data.DataSourceProvider" or "System.Windows.Data.CollectionViewSource" or "System.Windows.DependencyObject" ||
                current.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeDescriptionProviderAttribute"))
                return true;
        return new[] { named }.Concat(named.AllInterfaces).Any(candidate => candidate.ToDisplayString() is
            "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList" or
            "System.Collections.IEnumerable<System.Object>" or "System.ComponentModel.ICollectionView" or
            "System.ComponentModel.ITypedList" or "System.ComponentModel.ICustomTypeDescriptor" or
            "System.Reflection.ICustomTypeProvider" or "System.Dynamic.IDynamicMetaObjectProvider");
    }
}
