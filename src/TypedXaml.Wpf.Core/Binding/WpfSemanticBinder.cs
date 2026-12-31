using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Models;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>
/// Phase 2 semantic binder for WPF XAML.
///
/// Resolves the full object graph for WXSG by mapping XML namespaces to CLR symbols via
/// <c>System.Windows.Markup.XmlnsDefinitionAttribute</c>, then binding:
/// <list type="bullet">
///   <item>Object node types (root + descendants)</item>
///   <item>Property assignments (including attached-property syntax)</item>
///   <item>Property elements</item>
///   <item>Event subscriptions</item>
/// </list>
///
/// Diagnostics are produced for unknown element types and unresolved properties.
/// </summary>
public sealed class WpfSemanticBinder : IXamlSemanticBinder
{
    public (ResolvedViewModel? ViewModel, ImmutableArray<DiagnosticInfo> Diagnostics) Bind(
        XamlDocumentModel document,
        Compilation compilation,
        GeneratorOptions options,
        XamlTransformConfiguration transformConfiguration)
    {
        if (!document.IsValid)
        {
            return (null, ImmutableArray<DiagnosticInfo>.Empty);
        }

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var declaration in NativeRowTypeDeclarations(document.RootObject))
            diagnostics.Add(new DiagnosticInfo("TX0218",
                "tx:DataGrid.RowType is supported only by class-backed Native WPF preparation.",
                document.FilePath, declaration.Line, declaration.Column, true));
        if (diagnostics.Count != 0 || document.ClassFullName is null)
            return (null, diagnostics.ToImmutable());
        var xmlnsMap = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        var context = new BindingContext(
            document,
            compilation,
            xmlnsMap,
            diagnostics,
            options.StrictMode,
            options.CSharpExpressionsEnabled,
            options.ImplicitCSharpExpressionsEnabled);

        var rootNode = BindObjectNode(document.RootObject, context);
        if (compilation.Language == LanguageNames.CSharp)
            ValidateTemplateFactoryPropertyElements(rootNode, context, isFactoryNode: false);
        var namedElements = ResolveNamedElements(rootNode, context);

        // Detect whether the user has authored an OnStartup override on the partial App class.
        bool hasUserOnStartupOverride = false;
        if (!string.IsNullOrWhiteSpace(document.ClassFullName))
        {
            var classSymbol = context.Compilation.GetTypeByMetadataName(document.ClassFullName);
            if (classSymbol is not null)
            {
                foreach (var member in classSymbol.GetMembers("OnStartup"))
                {
                    if (member is IMethodSymbol method && method.IsOverride && method.Parameters.Length == 1)
                    {
                        var paramType = method.Parameters[0].Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        if (paramType?.EndsWith("System.Windows.StartupEventArgs", StringComparison.Ordinal) == true)
                        {
                            hasUserOnStartupOverride = true;
                            break;
                        }
                    }
                }
            }
        }

        // AXSG's ResolvedViewModel no longer carries this flag, so hand it to the emitter
        // through StartupOverrideRegistry keyed by the same model instance.
        StartupOverrideRegistry.Set(document, hasUserOnStartupOverride);

        // WPF relative pack URI: /AssemblyName;component/SubFolder/File.xaml
        var buildUri = BuildPackUri(document, compilation);

        var viewModel = new ResolvedViewModel(
            Document: document,
            BuildUri: buildUri,
            ClassModifier: document.ClassModifier ?? "public",
            CreateSourceInfo: false,
            EnableHotReload: false,
            EnableHotDesign: false,
            PassExecutionTrace: ImmutableArray<string>.Empty,
            EmitNameScopeRegistration: false,
            EmitStaticResourceResolver: false,
            HasXBind: false,
            RootObject: rootNode,
            NamedElements: namedElements,
            Resources: ImmutableArray<ResolvedResourceDefinition>.Empty,
            Templates: ImmutableArray<ResolvedTemplateDefinition>.Empty,
            CompiledBindings: ImmutableArray<ResolvedCompiledBindingDefinition>.Empty,
            UnsafeAccessors: ImmutableArray<ResolvedUnsafeAccessorDefinition>.Empty,
            Styles: ImmutableArray<ResolvedStyleDefinition>.Empty,
            ControlThemes: ImmutableArray<ResolvedControlThemeDefinition>.Empty,
            Includes: ImmutableArray<ResolvedIncludeDefinition>.Empty,
            HotDesignArtifactKind: ResolvedHotDesignArtifactKind.View,
            HotDesignScopeHints: ImmutableArray<string>.Empty);

        return (viewModel, diagnostics.ToImmutable());
    }

    private static IEnumerable<XamlPropertyAssignment> NativeRowTypeDeclarations(XamlObjectNode node)
    {
        foreach (var assignment in node.PropertyAssignments)
            if (WpfDataGridRowType.IsDeclaration(assignment)) yield return assignment;
        foreach (var child in node.ConstructorArguments.Concat(node.ChildObjects)
                     .Concat(node.PropertyElements.SelectMany(property => property.ObjectValues)))
            foreach (var declaration in NativeRowTypeDeclarations(child)) yield return declaration;
    }
    internal static INamedTypeSymbol? ResolveMemberReceiverType(XamlObjectNode node, INamedTypeSymbol? nodeType,
        BindingContext context)
        => ReferenceEquals(node, context.Document.RootObject) && context.Document.ClassFullName is { } rootClassName
            ? context.Compilation.GetTypeByMetadataName(rootClassName) ?? nodeType : nodeType;

    private static ResolvedObjectNode BindObjectNode(XamlObjectNode node, BindingContext context)
    {
        var isDocumentRoot = ReferenceEquals(node, context.Document.RootObject);
        var scope = ResolveObjectScope(node, context);
        context = scope.Context;
        var inheritedContext = scope.InheritedContext;
        var nodeType = scope.Type;
        // The generated root local has the class's CLR type, including code-behind hiding members.
        var memberReceiverType = ResolveMemberReceiverType(node, nodeType, context);
        node = WpfRuntimeNameSemantics.Resolve(node, nodeType, context);
        if (string.Equals(node.XmlNamespace, Framework.WpfXmlNamespaces.Xaml, StringComparison.Ordinal) &&
            string.Equals(node.XmlTypeName, "Static", StringComparison.Ordinal))
            return WpfStaticMemberBinder.Bind(node, context) with { FieldModifier = node.FieldModifier };
        if (string.Equals(node.XmlNamespace, Framework.WpfXmlNamespaces.Xaml, StringComparison.Ordinal) &&
            string.Equals(node.XmlTypeName, "Type", StringComparison.Ordinal))
            return WpfTypeObjectBinder.Bind(node, context) with { FieldModifier = node.FieldModifier };

        if (string.Equals(node.XmlNamespace, Framework.WpfXmlNamespaces.Xaml, StringComparison.Ordinal) &&
            string.Equals(node.XmlTypeName, "Array", StringComparison.Ordinal))
        {
            return BindXamlArrayNode(node, context);
        }

        if (nodeType is null)
        {
            context.AddUnknownTypeDiagnostic(node.XmlTypeName, node.Line, node.Column, scope.UnresolvedTypeArgument);
        }

        var typeName = nodeType is not null ? ToDisplayName(nodeType) : "object";
        var assignments = ImmutableArray.CreateBuilder<ResolvedPropertyAssignment>();
        var propertyElementAssignments = ImmutableArray.CreateBuilder<ResolvedPropertyElementAssignment>();
        var eventSubscriptions = ImmutableArray.CreateBuilder<ResolvedEventSubscription>();

        foreach (var assignment in node.PropertyAssignments)
        {
            if (WpfScalarPropertyTextBinder.IsXmlSpace(assignment)) continue;
            BindPropertyAssignment(
                assignment,
                node.XmlNamespace,
                nodeType,
                memberReceiverType,
                ResolvePropertyValueContext(assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace,
                    nodeType, context, inheritedContext),
                assignments,
                eventSubscriptions);
        }

        foreach (var propertyElement in node.PropertyElements)
        {
            var valueContext = ResolvePropertyValueContext(propertyElement.PropertyName, propertyElement.XmlNamespace,
                node.XmlNamespace, nodeType, context.WithXmlNamespaces(propertyElement.XmlNamespaces),
                inheritedContext.WithXmlNamespaces(propertyElement.XmlNamespaces));
            if (IsResourcesProperty(propertyElement.PropertyName, propertyElement.XmlNamespace, node.XmlNamespace, nodeType, valueContext))
                valueContext = valueContext.WithoutCompiledBindings();
            propertyElementAssignments.Add(BindPropertyElement(propertyElement, node.XmlNamespace, nodeType, memberReceiverType, valueContext));
        }

        WpfScalarPropertyTextBinder.ValidateDeclarations(node, nodeType, context, propertyElementAssignments);
        if (WpfScalarPropertyTextBinder.HasUnsupportedPreservedInlineText(node, nodeType, context))
            context.Diagnostics.Add(new DiagnosticInfo("TX0220", "Use a scalar property element for preserved inline text.",
                context.Document.FilePath, node.Line, node.Column, true));

        var children = ImmutableArray.CreateBuilder<ResolvedObjectNode>();
        foreach (var constructorArgument in node.ConstructorArguments)
        {
            children.Add(BindObjectNode(constructorArgument, context));
        }

        foreach (var child in node.ChildObjects)
        {
            // The enricher supplies x:Code to the partial class emitter.
            if (isDocumentRoot && context.Document.IsClassBacked &&
                child.XmlNamespace == Framework.WpfXmlNamespaces.Xaml && child.XmlTypeName == "Code")
                continue;
            children.Add(BindObjectNode(child, context));
        }

        var contentPropertyName = TypeMemberFinder.FindContentPropertyName(nodeType);
        var contentProperty = TypeMemberFinder.FindProperty(nodeType, contentPropertyName ?? string.Empty);
        var contentPropertyType = contentProperty?.Type;
        if (string.IsNullOrWhiteSpace(contentPropertyName) &&
            TypeMemberFinder.IsDictionaryLikeType(nodeType))
        {
            contentPropertyName = "__self";
            contentPropertyType = nodeType;
        }

        string? factoryExpression = null;
        if (nodeType is not null &&
            children.Count == 0 &&
            !string.IsNullOrWhiteSpace(node.TextContent))
        {
            var inlineTextContent = (node.RawTextContent ?? node.TextContent)?.Trim();
            if (inlineTextContent is { Length: > 0 })
            {
                var literalExpression = CodeGenUtilities.EscapeStringLiteral(inlineTextContent);
                var handledAsContentProperty = false;

                if (!string.IsNullOrWhiteSpace(contentPropertyName) &&
                    contentPropertyType is not null &&
                    !HasResolvedPropertyAssignment(assignments, contentPropertyName!) &&
                    !HasResolvedPropertyElementAssignment(propertyElementAssignments, contentPropertyName!))
                {
                    if (ShouldTreatInlineTextAsInlineCollectionChild(contentPropertyName!, contentPropertyType))
                    {
                        children.Add(CreateInlineTextRunNode(inlineTextContent, node.Line, node.Column, node.Condition));
                    }
                    else
                    {
                        var value = MarkupExtensionResolver.ConvertScalarTextValue(inlineTextContent, context,
                            node.Line, node.Column, contentPropertyType, contentProperty);
                        assignments.Add(new ResolvedPropertyAssignment(
                            PropertyName: contentPropertyName!,
                            ValueExpression: value.ValueExpression,
                            ClrPropertyOwnerTypeName: nodeType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                            ClrPropertyTypeName: contentPropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                            Line: node.Line,
                            Column: node.Column,
                            Condition: node.Condition,
                            ValueKind: value.ValueKind,
                            FrameworkPayload: BindContentPropertyPayload(contentProperty, nodeType, context)));
                    }

                    handledAsContentProperty = true;
                }

                if (!handledAsContentProperty &&
                    assignments.Count == 0 &&
                    propertyElementAssignments.Count == 0 &&
                    eventSubscriptions.Count == 0)
                {
                    factoryExpression = CodeGenUtilities.ConvertLiteralExpression(literalExpression, typeName);
                }
            }
        }

        var childAttachmentMode = TypeMemberFinder.ResolveChildAttachmentMode(children.Count, contentPropertyName, contentPropertyType);

        return new ResolvedObjectNode(
            KeyExpression: BuildObjectNodeKeyExpression(node.Key, context, node.Line, node.Column),
            Name: node.Name,
            TypeName: typeName,
            IsBindingObjectNode: false,
            FactoryExpression: factoryExpression,
            FactoryValueRequirements: ResolvedValueRequirements.None,
            UseServiceProviderConstructor: false,
            UseTopDownInitialization: IsUsableDuringInitialization(nodeType),
            PropertyAssignments: assignments.ToImmutable(),
            PropertyElementAssignments: propertyElementAssignments.ToImmutable(),
            EventSubscriptions: eventSubscriptions.ToImmutable(),
            Children: children.ToImmutable(),
            ChildAttachmentMode: childAttachmentMode,
            ContentPropertyName: contentPropertyName,
            Line: node.Line,
            Column: node.Column,
            Condition: node.Condition,
            ContentPropertyTypeName: contentPropertyType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            SemanticFlags: GetObjectSemanticFlags(nodeType, context))
        {
            FieldModifier = node.FieldModifier,
            ContentPropertyPayload = childAttachmentMode == ResolvedChildAttachmentMode.Content
                ? BindContentPropertyPayload(contentProperty, nodeType, context) : null
        };
    }

    internal static (INamedTypeSymbol? Type, BindingContext Context, BindingContext InheritedContext,
        string? UnresolvedTypeArgument) ResolveObjectScope(
        XamlObjectNode node, BindingContext context, bool inferNativeDataTemplate = false,
        INamedTypeSymbol? nativeItemsSourceType = null, INamedTypeSymbol? nativeObjectType = null,
        bool nativeDesignTime = false, System.Threading.CancellationToken cancellationToken = default)
    {
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        string? unresolvedTypeArgument = null;
        var nodeType = nativeObjectType ?? TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName,
            node.TypeArguments, context, out unresolvedTypeArgument);
        if (WpfCompiledBinding.IsDeferredScope(nodeType, context)) context = context.WithoutCompiledBindings();
        if (context.NativeElementNamesAllowed &&
            (WpfElementSource.IsBoundary(node, nodeType, context) ||
             context.Compilation.GetTypeByMetadataName("System.Windows.ResourceDictionary") is { } dictionary &&
                 nodeType is not null && TypeMemberFinder.IsSameOrDerivedFrom(nodeType, dictionary) ||
             context.Compilation.GetTypeByMetadataName("System.Windows.Controls.DataGridColumn") is { } column &&
                 nodeType is not null && TypeMemberFinder.IsSameOrDerivedFrom(nodeType, column)))
            context = context.WithoutElementNames();
        var inheritedContext = context;
        if (!string.IsNullOrWhiteSpace(node.DataType))
        {
            var dataType = WpfViewModelSource.ResolveDeclaredType(node, context, cancellationToken);
            if (dataType is null)
                context.Diagnostics.Add(new DiagnosticInfo("TX0200", node.DataType == "Auto"
                    ? "Cannot infer the root DataContext. Set tx:Scope.DataType to the model type or assign the same notifying model directly in every constructor."
                    : "Cannot resolve x:DataType '" + node.DataType + "'.",
                    context.Document.FilePath, node.Line, node.Column, true));
            context = context.WithDataType(dataType, dataType is null
                ? MissingDataTypeReason.InvalidDeclaration : MissingDataTypeReason.None);
            if (dataType is not null && nodeType is not null &&
                context.Compilation.GetTypeByMetadataName("System.Windows.DataTemplate") is { } itemTemplate &&
                TypeMemberFinder.IsSameOrDerivedFrom(nodeType, itemTemplate))
                context = context.WithCompiledBindings();
        }
        else if (inferNativeDataTemplate &&
            WpfNativeTemplateSourceType.Infer(node, nodeType, context, nativeItemsSourceType) is { } templateSource)
        {
            context = context.WithDataType(templateSource).WithCompiledBindings();
        }
        else if (IsFrameworkTemplate(nodeType, context) ||
            WpfBindingSourceContext.IsContentPresenter(nodeType, context.Compilation) ||
            node.PropertyAssignments.Any(assignment => IsDataContextProperty(assignment.PropertyName,
                assignment.XmlNamespace, node.XmlNamespace, nodeType, inheritedContext)) ||
            node.PropertyElements.Any(property => IsDataContextProperty(property.PropertyName,
                property.XmlNamespace, node.XmlNamespace, nodeType, inheritedContext)))
        {
            if ((inferNativeDataTemplate || nativeDesignTime) &&
                WpfNativeSnapshotScope.Infer(node, nodeType, inheritedContext) is { } snapshot)
                context = context.WithDataType(snapshot, snapshotSource: true);
            else
                context = context.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
        }
        return (nodeType, context, inheritedContext, unresolvedTypeArgument);
    }

    /// <summary>Validate native binding paths against a completed compilation, including generated model members.</summary>
    public static ImmutableArray<DiagnosticInfo> ValidateBindingPaths(XamlDocumentModel document, Compilation compilation,
        System.Threading.CancellationToken cancellationToken = default)
        => WpfBindingPathValidator.ValidateDocument(document, compilation, cancellationToken);

    /// <summary>Validate ordinary paths in prepared class-backed Native XAML, including selective DataGrid row hints.</summary>
    /// <remarks>Native preparation owns declaration diagnostics. This method does not emit helpers or alter runtime bindings.</remarks>
    public static ImmutableArray<DiagnosticInfo> ValidateNativeBindingPaths(XamlDocumentModel document, Compilation compilation,
        System.Threading.CancellationToken cancellationToken = default)
        => WpfBindingPathValidator.ValidateNativeDocument(document, compilation, cancellationToken);
    /// <summary>Validate native paths in typed templates and styles of a successfully prepared classless ResourceDictionary.</summary>
    public static ImmutableArray<DiagnosticInfo> ValidateResourceDictionaryBindingPaths(XamlDocumentModel document, Compilation compilation,
        System.Threading.CancellationToken cancellationToken = default)
        => WpfBindingPathValidator.ValidateResourceDictionary(document, compilation, cancellationToken);

    /// <summary>Validate ordinary Native paths and report proven authored missing-member spans.</summary>
    /// <remarks>The authored text must match the parsed document. Unproven spans retain the diagnostic's original location.</remarks>
    public static ImmutableArray<(DiagnosticInfo Diagnostic, TextSpan? Span)> ValidateNativeBindingPaths(
        XamlDocumentModel document, Compilation compilation, string authoredXaml, bool resourceDictionary,
        System.Threading.CancellationToken cancellationToken = default)
        => WpfBindingPathValidator.ValidateNativeDocument(document, compilation, authoredXaml, resourceDictionary, cancellationToken);

    /// <summary>Validate ordinary Native paths with the item scopes proved by preparation of the same source.</summary>
    public static ImmutableArray<(DiagnosticInfo Diagnostic, TextSpan? Span)> ValidateNativeBindingPaths(
        XamlDocumentModel document, Compilation compilation, string authoredXaml, bool resourceDictionary,
        WpfNativeBindingCompilation preparation, System.Threading.CancellationToken cancellationToken)
        => WpfBindingPathValidator.ValidateNativeDocument(document, compilation, authoredXaml, resourceDictionary, cancellationToken, preparation);

    /// <summary>Inspect ordinary binding paths and conversion candidates against the authored source declarations.</summary>
    /// <remarks>The authored text must match the parsed document. Design hints apply only to this report.</remarks>
    public static ImmutableArray<WpfBindingMigrationFinding> ClassifyMigrationBindings(XamlDocumentModel document,
        string authoredXaml, Compilation compilation, System.Threading.CancellationToken cancellationToken = default)
        => ClassifyMigrationBindings(document, authoredXaml, compilation, false, cancellationToken);

    /// <summary>Use short Bind syntax only when the owning project and the markup scope permit it.</summary>
    public static ImmutableArray<WpfBindingMigrationFinding> ClassifyMigrationBindings(XamlDocumentModel document,
        string authoredXaml, Compilation compilation, bool implicitExtensions, System.Threading.CancellationToken cancellationToken)
        => WpfBindingPathValidator.ClassifyMigrationBindings(document, authoredXaml, compilation, cancellationToken,
            implicitExtensions: implicitExtensions);

    private static bool IsFrameworkTemplate(INamedTypeSymbol? type, BindingContext context) =>
        type is not null &&
        context.Compilation.GetTypeByMetadataName("System.Windows.FrameworkTemplate") is { } templateType &&
        TypeMemberFinder.IsSameOrDerivedFrom(type, templateType);

    // DataContext and canonical ContentPresenter.Content bindings read a framework
    // parent. Other presenter properties use its local/content context, whose type
    // is unknown without a separate declaration.
    internal static BindingContext ResolvePropertyValueContext(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext current, BindingContext inherited)
    {
        if (IsDataContextProperty(name, propertyXmlNamespace, objectXmlNamespace, objectType, inherited)) return inherited;
        var usesParent = WpfBindingSourceContext.IsContentProperty(name, propertyXmlNamespace, objectXmlNamespace, objectType, inherited);
        return usesParent is true ? inherited : usesParent is false ? current
            : current.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
    }

    internal static bool IsDataContextProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context)
        => IsFrameworkContextProperty(name, propertyXmlNamespace, objectXmlNamespace, objectType, context, "DataContext");

    internal static bool IsResourcesProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context)
        => IsFrameworkContextProperty(name, propertyXmlNamespace, objectXmlNamespace, objectType, context, "Resources");

    private static bool IsFrameworkContextProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context, string memberName)
    {
        var owner = objectType;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var propertyName))
        {
            if (propertyName != memberName) return false;
            // <local:Picker.DataContext> names the constructed Picker<T>
            // already selected for this object, even if a sibling Picker exists.
            owner = objectType is { IsGenericType: true } && ownerToken == objectType.Name &&
                propertyXmlNamespace == objectXmlNamespace
                ? objectType
                : TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
            if (owner is null || objectType is null) return false;
            var conversion = context.Compilation.ClassifyCommonConversion(objectType, owner);
            if (!conversion.IsIdentity && !(conversion.IsImplicit && conversion.IsReference)) return false;
        }
        else if (name != memberName)
            return false;

        var declaringType = TypeMemberFinder.FindProperty(owner, memberName)?.ContainingType.ToDisplayString();
        return declaringType is "System.Windows.FrameworkElement" or "System.Windows.FrameworkContentElement";
    }

    private static ResolvedFrameworkPropertyPayload? BindContentPropertyPayload(
        IPropertySymbol? contentProperty, INamedTypeSymbol? receiverType, BindingContext context)
    {
        if (contentProperty is not { IsStatic: false }) return null;
        return BindCanonicalDependencyPropertyPayload(contentProperty.Name, receiverType, receiverType, context, out _);
    }

    private static ResolvedFrameworkPropertyPayload? BindCanonicalDependencyPropertyPayload(
        string propertyName, INamedTypeSymbol? receiverType, INamedTypeSymbol? lookupType,
        BindingContext context, out bool inaccessibleField) =>
        BindCanonicalDependencyPropertyPayload(propertyName, receiverType, lookupType, context, out inaccessibleField, out _);

    private static ResolvedFrameworkPropertyPayload? BindCanonicalDependencyPropertyPayload(
        string propertyName, INamedTypeSymbol? receiverType, INamedTypeSymbol? lookupType,
        BindingContext context, out bool inaccessibleField, out IFieldSymbol? boundField)
    {
        inaccessibleField = false;
        boundField = null;
        if (receiverType is null || lookupType is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", context.Compilation, out var dependencyObject) ||
            dependencyObject is null || !TypeMemberFinder.IsSameOrDerivedFrom(receiverType, dependencyObject) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", context.Compilation, out var dependencyProperty) ||
            dependencyProperty is null) return null;

        var caller = (ISymbol?)(context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
        // WPF searches registrations from the schema lookup type through its bases,
        // independently of C# hiding declarations that are not static DP fields.
        for (var current = lookupType; current is not null; current = current.BaseType)
        {
            var members = current.GetMembers(propertyName + "Property");
            if (members.IsEmpty) continue;
            var field = members.OfType<IFieldSymbol>().FirstOrDefault(candidate => candidate.IsStatic &&
                SymbolEqualityComparer.Default.Equals(candidate.Type, dependencyProperty));
            if (field is null) continue;
            // An inaccessible DP field may represent a derived registration.
            // Do not silently select a base field past that boundary.
            if (field.DeclaredAccessibility != Accessibility.Public ||
                !context.Compilation.IsSymbolAccessibleWithin(field, caller))
            {
                inaccessibleField = true;
                return null;
            }
            boundField = field;
            return new ResolvedFrameworkPropertyPayload("WPF",
                field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), field.Name)
            { UsePropertyFieldForAssignment = true };
        }
        return null;
    }

    private static ResolvedObjectNodeSemanticFlags GetObjectSemanticFlags(INamedTypeSymbol? type, BindingContext context)
    {
        var flags = WpfRuntimeNameSemantics.CreatesNameScope(type, context.Compilation)
            ? ResolvedObjectNodeSemanticFlags.CreatesNameScope : ResolvedObjectNodeSemanticFlags.None;
        if (type is not null &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Markup", "MarkupExtension", context.Compilation, out var markupExtension) &&
            markupExtension is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, markupExtension))
        {
            flags |= ResolvedObjectNodeSemanticFlags.IsMarkupExtension;
        }

        return flags;
    }

    private static bool IsUsableDuringInitialization(INamedTypeSymbol? type)
    {
        // Honor the nearest declaration, including a derived control's explicit opt-out.
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() ==
                    "System.Windows.Markup.UsableDuringInitializationAttribute")
                {
                    return attribute.ConstructorArguments.Length > 0 &&
                        attribute.ConstructorArguments[0].Value is true;
                }
            }
        }

        return false;
    }

    private static bool ShouldTreatInlineTextAsInlineCollectionChild(string contentPropertyName, ITypeSymbol contentPropertyType)
    {
        if (!contentPropertyName.Equals("Inlines", StringComparison.Ordinal))
        {
            return false;
        }

        return TypeMemberFinder.IsCollectionLikeType(contentPropertyType) ||
               contentPropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                   .Contains("InlineCollection", StringComparison.Ordinal);
    }

    private static ResolvedObjectNode CreateInlineTextRunNode(string inlineTextContent, int line, int column, ConditionalXamlExpression? condition)
    {
        return new ResolvedObjectNode(
            KeyExpression: null,
            Name: null,
            TypeName: "global::System.Windows.Documents.Run",
            IsBindingObjectNode: false,
            FactoryExpression: null,
            FactoryValueRequirements: ResolvedValueRequirements.None,
            UseServiceProviderConstructor: false,
            UseTopDownInitialization: false,
            PropertyAssignments: ImmutableArray.Create(
                new ResolvedPropertyAssignment(
                    PropertyName: "Text",
                    ValueExpression: CodeGenUtilities.EscapeStringLiteral(inlineTextContent),
                    ClrPropertyOwnerTypeName: "global::System.Windows.Documents.Run",
                    ClrPropertyTypeName: "global::System.String",
                    Line: line,
                    Column: column,
                    Condition: condition)),
            PropertyElementAssignments: ImmutableArray<ResolvedPropertyElementAssignment>.Empty,
            EventSubscriptions: ImmutableArray<ResolvedEventSubscription>.Empty,
            Children: ImmutableArray<ResolvedObjectNode>.Empty,
            ChildAttachmentMode: ResolvedChildAttachmentMode.None,
            ContentPropertyName: null,
            Line: line,
            Column: column,
            Condition: condition,
            ContentPropertyTypeName: null);
    }

    private static bool HasResolvedPropertyAssignment(
        ImmutableArray<ResolvedPropertyAssignment>.Builder assignments,
        string propertyName)
    {
        foreach (var assignment in assignments)
        {
            if (string.Equals(assignment.PropertyName, propertyName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasResolvedPropertyElementAssignment(
        ImmutableArray<ResolvedPropertyElementAssignment>.Builder assignments,
        string propertyName)
    {
        foreach (var assignment in assignments)
        {
            if (string.Equals(assignment.PropertyName, propertyName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ResolvedObjectNode BindXamlArrayNode(XamlObjectNode node, BindingContext context)
    {
        var elementType = TypeResolver.ResolveTypeToken(node.ArrayItemType ?? string.Empty, context);
        if (elementType is null)
        {
            context.AddUnknownTypeDiagnostic(node.ArrayItemType ?? "Array", node.Line, node.Column);
        }

        var elementTypeName = elementType is not null
            ? elementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : "object";

        var children = ImmutableArray.CreateBuilder<ResolvedObjectNode>(node.ChildObjects.Length + node.ConstructorArguments.Length);
        foreach (var constructorArgument in node.ConstructorArguments)
        {
            children.Add(BindObjectNode(constructorArgument, context));
        }

        foreach (var child in node.ChildObjects)
        {
            children.Add(BindObjectNode(child, context));
        }

        var nodeModel = new ResolvedObjectNode(
            KeyExpression: BuildObjectNodeKeyExpression(node.Key, context, node.Line, node.Column),
            Name: node.Name,
            TypeName: "global::System.Object",
            IsBindingObjectNode: false,
            FactoryExpression: null,
            FactoryValueRequirements: ResolvedValueRequirements.None,
            UseServiceProviderConstructor: false,
            UseTopDownInitialization: false,
            PropertyAssignments: ImmutableArray<ResolvedPropertyAssignment>.Empty,
            PropertyElementAssignments: ImmutableArray<ResolvedPropertyElementAssignment>.Empty,
            EventSubscriptions: ImmutableArray<ResolvedEventSubscription>.Empty,
            Children: children.ToImmutable(),
            ChildAttachmentMode: ResolvedChildAttachmentMode.None,
            ContentPropertyName: null,
            Line: node.Line,
            Column: node.Column,
            Condition: node.Condition,
            ContentPropertyTypeName: elementTypeName,
            SemanticFlags: ResolvedObjectNodeSemanticFlags.None) { FieldModifier = node.FieldModifier };
        XamlArrayRegistry.Set(nodeModel);
        return nodeModel;
    }

    private static void BindPropertyAssignment(
        XamlPropertyAssignment assignment,
        string ownerObjectXmlNamespace,
        INamedTypeSymbol? objectType,
        INamedTypeSymbol? memberReceiverType,
        BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder assignments,
        ImmutableArray<ResolvedEventSubscription>.Builder eventSubscriptions)
    {
        if (objectType is null)
        {
            return;
        }

        var assignmentName = assignment.PropertyName;
        if (assignment.IsAttached)
        {
            if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(
                    assignmentName,
                    out var ownerToken,
                    out var attachedPropertyName))
            {
                context.AddUnknownPropertyDiagnostic(assignmentName, ToDisplayName(objectType), assignment.Line, assignment.Column);
                return;
            }

            var ownerType = TypeResolver.ResolveOwnerQualifiedTypeSymbol(
                ownerToken,
                assignment.XmlNamespace,
                ownerObjectXmlNamespace,
                context);
            if (ownerType is null)
            {
                context.AddUnknownTypeDiagnostic(ownerToken, assignment.Line, assignment.Column);
                return;
            }

            var ownerConversion = context.Compilation.ClassifyCommonConversion(objectType, ownerType);
            var ownerQualifiedInstanceProperty = ownerConversion.IsIdentity || ownerConversion.IsImplicit && ownerConversion.IsReference
                ? TypeMemberFinder.FindProperty(ownerType, attachedPropertyName) : null;
            if (ownerQualifiedInstanceProperty is { IsStatic: false })
            {
                BindInstanceAttribute(assignment, ownerQualifiedInstanceProperty, ownerType, objectType,
                    memberReceiverType, context, assignments, ownerQualified: true);
                return;
            }

            var routedEventField = TypeMemberFinder.FindRoutedEventField(ownerType, attachedPropertyName);
            if (routedEventField is not null)
            {
                if (!XamlEventHandlerNameSemantics.TryParseHandlerName(assignment.Value, out var attachedHandlerName))
                {
                    context.AddInvalidEventHandlerDiagnostic(attachedPropertyName, assignment.Line, assignment.Column);
                    return;
                }

                var routedEventHandlerTypeName = TypeMemberFinder.FindEvent(ownerType, attachedPropertyName)?.Type
                    .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

                eventSubscriptions.Add(new ResolvedEventSubscription(
                    EventName: attachedPropertyName,
                    HandlerMethodName: attachedHandlerName,
                    Kind: ResolvedEventSubscriptionKind.RoutedEvent,
                    RoutedEventOwnerTypeName: ToDisplayName(ownerType),
                    RoutedEventFieldName: routedEventField.Name,
                    RoutedEventHandlerTypeName: routedEventHandlerTypeName,
                    Line: assignment.Line,
                    Column: assignment.Column,
                    Condition: assignment.Condition));

                return;
            }

            var attachedPropertyType = TypeResolver.ResolveAttachedPropertyType(ownerType, attachedPropertyName, context);
            if (attachedPropertyType is null)
            {
                context.AddUnknownPropertyDiagnostic(assignmentName, ToDisplayName(ownerType), assignment.Line, assignment.Column);
                return;
            }

            if (TryBindExpressionAssignment(assignment, attachedPropertyName, attachedPropertyType, ownerType, objectType,
                context, assignments, attached: true)) return;
            var attachedValueConversion = MarkupExtensionResolver.ConvertAssignmentValue(assignment.Value, context, assignment.Line, assignment.Column, attachedPropertyType);
            assignments.Add(new ResolvedPropertyAssignment(
                PropertyName: attachedPropertyName,
                ValueExpression: attachedValueConversion.ValueExpression,
                ClrPropertyOwnerTypeName: ToDisplayName(ownerType),
                ClrPropertyTypeName: attachedPropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                Line: assignment.Line,
                Column: assignment.Column,
                Condition: assignment.Condition,
                ValueKind: attachedValueConversion.ValueKind,
                FrameworkPayload: new ResolvedFrameworkPropertyPayload(
                    FrameworkId: "WPF",
                    PropertyOwnerTypeName: ToDisplayName(ownerType),
                    PropertyFieldName: FindDependencyPropertyFieldName(ownerType, attachedPropertyName),
                    ProvidedMarkupArguments: attachedValueConversion.ProvidedArguments)));

            return;
        }

        var eventSymbol = TypeMemberFinder.FindEvent(objectType, assignment.PropertyName);
        if (eventSymbol is not null)
        {
            if (!XamlEventHandlerNameSemantics.TryParseHandlerName(assignment.Value, out var handlerName))
            {
                context.AddInvalidEventHandlerDiagnostic(eventSymbol.Name, assignment.Line, assignment.Column);
                return;
            }

            eventSubscriptions.Add(new ResolvedEventSubscription(
                EventName: eventSymbol.Name,
                HandlerMethodName: handlerName,
                Kind: ResolvedEventSubscriptionKind.ClrEvent,
                RoutedEventOwnerTypeName: null,
                RoutedEventFieldName: null,
                RoutedEventHandlerTypeName: null,
                Line: assignment.Line,
                Column: assignment.Column,
                Condition: assignment.Condition));
            return;
        }

        var property = TypeMemberFinder.FindProperty(objectType, assignmentName);
        if (property is null)
        {
            // Support unqualified attached-property attribute syntax (e.g. `ShowAlternation="True"`)
            // by resolving attached properties owned by the element type itself.
            var attachedPropertyType = TypeResolver.ResolveAttachedPropertyType(objectType!, assignmentName, context);
            if (attachedPropertyType is not null)
            {
                if (TryBindExpressionAssignment(assignment, assignmentName, attachedPropertyType, objectType, objectType,
                    context, assignments, attached: true)) return;
                var attachedValueConversion = MarkupExtensionResolver.ConvertAssignmentValue(assignment.Value, context, assignment.Line, assignment.Column, attachedPropertyType);
                assignments.Add(new ResolvedPropertyAssignment(
                    PropertyName: assignmentName,
                    ValueExpression: attachedValueConversion.ValueExpression,
                    ClrPropertyOwnerTypeName: ToDisplayName(objectType),
                    ClrPropertyTypeName: attachedPropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    Line: assignment.Line,
                    Column: assignment.Column,
                    Condition: assignment.Condition,
                    ValueKind: attachedValueConversion.ValueKind,
                    FrameworkPayload: new ResolvedFrameworkPropertyPayload(
                        FrameworkId: "WPF",
                        PropertyOwnerTypeName: ToDisplayName(objectType),
                        PropertyFieldName: FindDependencyPropertyFieldName(objectType, assignmentName),
                        ProvidedMarkupArguments: attachedValueConversion.ProvidedArguments)));

                return;
            }

            context.AddUnknownPropertyDiagnostic(assignmentName, ToDisplayName(objectType), assignment.Line, assignment.Column);
            return;
        }

        BindInstanceAttribute(assignment, property, objectType, objectType, memberReceiverType, context, assignments);
    }

    private static void BindInstanceAttribute(XamlPropertyAssignment source, IPropertySymbol property,
        INamedTypeSymbol lookupType, INamedTypeSymbol receiverType, INamedTypeSymbol? memberReceiverType,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder assignments, bool ownerQualified = false)
    {
        TryResolveInstanceDependencyPropertyTarget(property.Name, receiverType, lookupType, context,
            out var payload, out var frameworkValueType, out var frameworkConverterProperty, out var reason,
            allowCollectionValueType: true);
        if (reason is not null)
        {
            if (ownerQualified)
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0223", "Dependency-property attribute '" + source.PropertyName +
                    "': " + reason, context.Document.FilePath, source.Line, source.Column, true));
                return;
            }
            // Preserve existing unqualified attributes when metadata/helper registration
            // cannot prove an effective value type. Do not infer it from a wrapper.
            payload = null;
            frameworkValueType = null;
            frameworkConverterProperty = null;
        }

        string? accessType = null;
        if (payload is null && memberReceiverType is not null && NeedsOwnerQualifiedClrAccess(property, memberReceiverType))
        {
            var caller = (ISymbol?)(context.Document.ClassFullName is { } className
                ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
            if (property.SetMethod is not { IsInitOnly: false } setter ||
                !context.Compilation.IsSymbolAccessibleWithin(property, caller, property.ContainingType) ||
                !context.Compilation.IsSymbolAccessibleWithin(setter, caller, property.ContainingType))
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0222", "Attribute '" + source.PropertyName +
                    "' requires an accessible setter through '" + ToDisplayName(property.ContainingType) + "'.",
                    context.Document.FilePath, source.Line, source.Column, true));
                return;
            }
            accessType = ToDisplayName(property.ContainingType);
        }
        var count = assignments.Count;
        if (TryBindExpressionAssignment(source, property.Name, property.Type, property.ContainingType, receiverType,
            context, assignments, resolvedTargetPayload: payload, effectivePropertyType: frameworkValueType))
        {
            if (assignments.Count > count) assignments[count] = assignments[count] with { ClrPropertyAccessTypeName = accessType };
            return;
        }
        var value = MarkupExtensionResolver.ConvertAssignmentValue(source.Value, context, source.Line, source.Column,
            frameworkValueType ?? property.Type, payload is null ? property : frameworkConverterProperty);
        var assignmentPayload = payload is null ? CreateProvidedArgumentPayload(value.ProvidedArguments, property.ContainingType, property.Name)
            : payload with { ProvidedMarkupArguments = value.ProvidedArguments };
        assignments.Add(new ResolvedPropertyAssignment(property.Name, value.ValueExpression,
            property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), source.Line, source.Column,
            source.Condition, value.ValueKind, FrameworkPayload: assignmentPayload) { ClrPropertyAccessTypeName = accessType });
    }

    private static ResolvedFrameworkPropertyPayload? CreateProvidedArgumentPayload(
        ImmutableArray<ResolvedProvidedMarkupArgument> arguments, INamedTypeSymbol ownerType, string propertyName)
    {
        var fieldName = FindDependencyPropertyFieldName(ownerType, propertyName);
        return arguments.IsDefaultOrEmpty && fieldName is null ? null :
            new ResolvedFrameworkPropertyPayload("WPF", null, fieldName, ProvidedMarkupArguments: arguments);
    }

    internal static string? FindDependencyPropertyFieldName(INamedTypeSymbol ownerType, string propertyName)
    {
        foreach (var lookupType in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(ownerType))
        {
            var members = lookupType.GetMembers(propertyName + "Property");
            if (members.IsEmpty) continue;
            // Respect hiding declarations, as owner-qualified generated access does.
            return members.OfType<IFieldSymbol>().FirstOrDefault(field => field.IsStatic &&
                field.DeclaredAccessibility == Accessibility.Public &&
                field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ==
                    "global::System.Windows.DependencyProperty")?.Name;
        }
        return null;
    }

    internal static bool TryBindExpressionAssignment(
        XamlPropertyAssignment assignment,
        string propertyName,
        ITypeSymbol propertyType,
        INamedTypeSymbol propertyOwner,
        INamedTypeSymbol? targetObjectType,
        BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder assignments,
        bool attached = false,
        ITypeSymbol? expressionTargetType = null,
        ResolvedFrameworkPropertyPayload? resolvedTargetPayload = null,
        ITypeSymbol? effectivePropertyType = null,
        bool allowNativeWrites = false,
        ITypeSymbol? registeredStyleTargetType = null,
        Action<WpfCompiledBinding.BoundValueType>? captureValueType = null, bool followDataContext = false)
    {
        var bindingOwner = resolvedTargetPayload?.PropertyOwnerTypeName is { } boundOwner
            ? context.Compilation.GetTypeByMetadataName(boundOwner.Replace("global::", string.Empty)) ?? propertyOwner : propertyOwner;
        var compiled = WpfCompiledBinding.TryBind(assignment, bindingOwner, propertyName, attached, targetObjectType,
            context, out var binding, out var bindingKind, allowTwoWay: allowNativeWrites, captureValueType: captureValueType,
            followDataContext: followDataContext);
        if (!compiled && !WpfExpressionBinding.TryBind(assignment, expressionTargetType ?? effectivePropertyType ?? propertyType,
                context, out binding, bindingOwner, propertyName, registeredStyleTargetType ?? effectivePropertyType,
                captureBoxedResult: propertyName is "CommandParameter" or "Content" ? captureValueType : null)) return false;
        var ownerName = propertyOwner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var propertyFieldName = FindDependencyPropertyFieldName(propertyOwner, propertyName);
        assignments.Add(new ResolvedPropertyAssignment(
            PropertyName: propertyName,
            ValueExpression: binding,
            ClrPropertyOwnerTypeName: ownerName,
            ClrPropertyTypeName: propertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Line: assignment.Line, Column: assignment.Column, Condition: assignment.Condition,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: resolvedTargetPayload is not null ? resolvedTargetPayload with
            {
                UsePropertyFieldForAssignment = false,
                BindingKind = compiled ? bindingKind : null
            } : attached || compiled || propertyFieldName is not null ? new ResolvedFrameworkPropertyPayload(
                FrameworkId: "WPF", PropertyOwnerTypeName: attached || compiled ? ownerName : null,
                PropertyFieldName: propertyFieldName,
                BindingKind: compiled ? bindingKind : null) : null));
        return true;
    }

    private static ResolvedPropertyElementAssignment BindPropertyElement(
        XamlPropertyElement propertyElement,
        string ownerObjectXmlNamespace,
        INamedTypeSymbol? objectType,
        INamedTypeSymbol? memberReceiverType,
        BindingContext context)
    {
        context = context.WithXmlNamespaces(propertyElement.XmlNamespaces);
        var objectValues = ImmutableArray.CreateBuilder<ResolvedObjectNode>();
        foreach (var objectValue in propertyElement.ObjectValues)
        {
            objectValues.Add(BindObjectNode(objectValue, context));
        }

        string propertyName = propertyElement.PropertyName;
        string? ownerTypeName = null;
        string? propertyTypeName = null;
        var isCollectionAdd = false;
        var useTopDownInitialization = false;
        IPropertySymbol? instanceProperty = null;
        var propertyLookupType = objectType;
        ResolvedFrameworkPropertyPayload? frameworkPayload = null;

        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(
                propertyElement.PropertyName,
                out var ownerToken,
                out var attachedPropertyName))
        {
            propertyName = attachedPropertyName;
            var ownerType = TypeResolver.ResolveOwnerQualifiedTypeSymbol(
                ownerToken,
                propertyElement.XmlNamespace,
                ownerObjectXmlNamespace,
                context);
            if (ownerType is null)
            {
                context.AddUnknownTypeDiagnostic(ownerToken, propertyElement.Line, propertyElement.Column);
            }
            else
            {
                propertyLookupType = ownerType;
                var ownerConversion = objectType is null ? default
                    : context.Compilation.ClassifyCommonConversion(objectType, ownerType);
                var ownerProperty = ownerConversion.IsIdentity || ownerConversion.IsImplicit && ownerConversion.IsReference
                    ? TypeMemberFinder.FindProperty(ownerType, attachedPropertyName) : null;
                if (ownerProperty is { IsStatic: false })
                {
                    instanceProperty = ownerProperty;
                    isCollectionAdd = TypeMemberFinder.IsCollectionLikeType(ownerProperty.Type) || TypeMemberFinder.IsDictionaryLikeType(ownerProperty.Type);
                    ownerTypeName = ownerProperty.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    propertyTypeName = ownerProperty.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    frameworkPayload = CreateProvidedArgumentPayload(default, ownerProperty.ContainingType, ownerProperty.Name);
                    useTopDownInitialization = propertyElement.ObjectValues.Length == 1 && CanAssignScalarDuringInitialization(ownerProperty, context);
                }
                else
                {
                    ownerTypeName = ToDisplayName(ownerType);
                    propertyTypeName = TypeResolver.ResolveAttachedPropertyType(ownerType, attachedPropertyName, context)?
                        .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (propertyTypeName is null)
                    {
                        context.AddUnknownPropertyDiagnostic(
                            propertyElement.PropertyName,
                            ToDisplayName(ownerType),
                            propertyElement.Line,
                            propertyElement.Column);
                    }
                    else
                    {
                        frameworkPayload = new ResolvedFrameworkPropertyPayload(
                            FrameworkId: "WPF",
                            PropertyOwnerTypeName: ownerTypeName,
                            PropertyFieldName: FindDependencyPropertyFieldName(ownerType, attachedPropertyName));
                    }
                }
            }
        }
        else if (objectType is not null)
        {
            var property = TypeMemberFinder.FindProperty(objectType, propertyElement.PropertyName);
            if (property is null)
            {
                context.AddUnknownPropertyDiagnostic(
                    propertyElement.PropertyName,
                    ToDisplayName(objectType),
                    propertyElement.Line,
                    propertyElement.Column);
            }
            else
            {
                instanceProperty = property;
                propertyName = property.Name;
                ownerTypeName = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                propertyTypeName = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                frameworkPayload = CreateProvidedArgumentPayload(default, property.ContainingType, property.Name);
                useTopDownInitialization = propertyElement.ObjectValues.Length == 1 && CanAssignScalarDuringInitialization(property, context);
                isCollectionAdd = TypeMemberFinder.IsCollectionLikeType(property.Type) || TypeMemberFinder.IsDictionaryLikeType(property.Type);
            }
        }

        var resolved = new ResolvedPropertyElementAssignment(
            PropertyName: propertyName,
            ClrPropertyOwnerTypeName: ownerTypeName,
            ClrPropertyTypeName: propertyTypeName,
            IsCollectionAdd: isCollectionAdd,
            IsDictionaryMerge: false,
            ObjectValues: objectValues.ToImmutable(),
            Line: propertyElement.Line,
            Column: propertyElement.Column,
            Condition: propertyElement.Condition,
            FrameworkPayload: frameworkPayload) { UseTopDownInitialization = useTopDownInitialization };
        resolved = BindOrdinaryDependencyPropertyTarget(propertyElement, resolved, instanceProperty, objectType,
            propertyLookupType, context, out var frameworkValueType, out var frameworkConverterProperty);
        resolved = WpfScalarPropertyTextBinder.Bind(propertyElement, resolved, ownerObjectXmlNamespace, objectType, context,
            frameworkValueType, frameworkConverterProperty);
        resolved = BindScalarObjectTarget(propertyElement, resolved, ownerObjectXmlNamespace, objectType, context);
        return BindPropertyElementAccess(propertyElement, resolved, instanceProperty, memberReceiverType, context);
    }

    private static ResolvedPropertyElementAssignment BindOrdinaryDependencyPropertyTarget(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved, IPropertySymbol? property,
        INamedTypeSymbol? receiverType, INamedTypeSymbol? lookupType, BindingContext context,
        out ITypeSymbol? valueType, out IPropertySymbol? converterProperty)
    {
        valueType = null;
        converterProperty = null;
        if (property is not { IsStatic: false } || resolved.PropertyName is "Resources" or "VisualTree" ||
            source.ObjectValues.Length > 1 || resolved.ObjectValues.Any(value =>
                value.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension) ||
                value.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue))) return resolved;
        TryResolveInstanceDependencyPropertyTarget(resolved.PropertyName, receiverType, lookupType, context,
            out var payload, out valueType, out converterProperty, out var reason);
        if (reason is not null) return ReportOrdinaryDependencyTarget(source, resolved, context, reason);
        if (payload is null) return resolved;
        return resolved with
        {
            FrameworkPayload = payload,
            IsCollectionAdd = false,
            UseTopDownInitialization = source.ObjectValues.Length == 1,
            ClrPropertyAccessTypeName = null
        };
    }

    internal static bool TryResolveInstanceDependencyPropertyTarget(string propertyName,
        INamedTypeSymbol? receiverType, INamedTypeSymbol? lookupType, BindingContext context,
        out ResolvedFrameworkPropertyPayload? payload, out ITypeSymbol? valueType,
        out IPropertySymbol? converterProperty, out string? reason, bool allowCollectionValueType = false)
    {
        payload = BindCanonicalDependencyPropertyPayload(propertyName, receiverType, lookupType,
            context, out var inaccessible, out var field);
        valueType = null;
        converterProperty = null;
        reason = null;
        if (payload is null || field is null)
        {
            if (inaccessible) reason = "The canonical dependency-property field is not publicly accessible.";
            return false;
        }
        if (!WpfDependencyPropertyRegistrationResolver.TryResolve(field, context, out var registration, out reason))
        { payload = null; return false; }
        if (registration.Name != propertyName || lookupType is null ||
            !registration.OwnerTypes.Any(owner => TypeMemberFinder.IsSameOrDerivedFrom(lookupType, owner)))
            reason = "The selected field does not prove a registration with this name for the authored owner.";
        else if (registration.IsReadOnly is true) reason = "The registered dependency property is read-only.";
        else if (!allowCollectionValueType && (TypeMemberFinder.IsCollectionLikeType(registration.ValueType) ||
            TypeMemberFinder.IsDictionaryLikeType(registration.ValueType)))
            reason = "Collection-valued dependency properties require a separate collection assignment policy.";
        if (reason is not null) { payload = null; return false; }
        valueType = registration.ValueType;
        // Source registrations prove their original owner; metadata uses its qualified access-owner mapping.
        converterProperty = TypeMemberFinder.FindProperty(registration.OwnerTypes[0], registration.Name);
        payload = payload with { PropertyValueTypeName = valueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) };
        return true;
    }

    private static bool NeedsOwnerQualifiedClrAccess(IPropertySymbol property, INamedTypeSymbol receiverType)
    {
        foreach (var current in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiverType))
        {
            var members = current.GetMembers(property.Name);
            if (members.IsEmpty) continue;
            foreach (var candidate in members.OfType<IPropertySymbol>())
                for (IPropertySymbol? slot = candidate; slot is not null; slot = slot.OverriddenProperty)
                    if (SymbolEqualityComparer.Default.Equals(slot.OriginalDefinition, property.OriginalDefinition)) return false;
            return true;
        }
        return property.ContainingType.TypeKind == TypeKind.Interface;
    }

    private static ResolvedPropertyElementAssignment ReportOrdinaryDependencyTarget(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved, BindingContext context, string reason)
    {
        context.Diagnostics.Add(new DiagnosticInfo("TX0223", "Dependency-property element '" + source.PropertyName +
            "': " + reason, context.Document.FilePath, source.Line, source.Column, true));
        return resolved;
    }
    private static ResolvedPropertyElementAssignment BindPropertyElementAccess(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved,
        IPropertySymbol? property, INamedTypeSymbol? receiverType, BindingContext context)
    {
        if (property is not { IsStatic: false } || receiverType is null || resolved.ScalarObjectTarget is not null ||
            resolved.FrameworkPayload is { UsePropertyFieldForAssignment: true } ||
            resolved.IsScalarText && resolved.ScalarValue is null ||
            !resolved.IsScalarText && resolved.ObjectValues.IsDefaultOrEmpty) return resolved;

        if (!NeedsOwnerQualifiedClrAccess(property, receiverType)) return resolved;

        var caller = (ISymbol?)(context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
        var replacesResources = resolved.PropertyName == "Resources" && resolved.ObjectValues.Length > 0 &&
            WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", context.Compilation, out var dictionary) &&
            dictionary is not null && resolved.ObjectValues.All(value => SymbolEqualityComparer.Default.Equals(
                context.Compilation.GetTypeByMetadataName(value.TypeName.Replace("global::", string.Empty)), dictionary));
        var readsCollection = resolved.IsCollectionAdd && resolved.PropertyName != "ItemsSource" && !replacesResources;
        var accessor = readsCollection ? property.GetMethod : property.SetMethod;
        if (accessor is null || !readsCollection && accessor.IsInitOnly ||
            !context.Compilation.IsSymbolAccessibleWithin(property, caller, property.ContainingType) ||
            !context.Compilation.IsSymbolAccessibleWithin(accessor, caller, property.ContainingType))
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0222", "Property element '" + source.PropertyName +
                "' requires access through '" + ToDisplayName(property.ContainingType) + "', but its " +
                (readsCollection ? "getter" : "setter") + " is not accessible for a direct CLR access.",
                context.Document.FilePath, source.Line, source.Column, true));
        }
        return resolved with { ClrPropertyAccessTypeName = ToDisplayName(property.ContainingType) };
    }

    private static ResolvedPropertyElementAssignment BindScalarObjectTarget(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context)
    {
        if (resolved.IsScalarText || resolved.ObjectValues.Length != 1 || objectType is null ||
            resolved.PropertyName is "Resources" or "VisualTree") return resolved;
        var value = resolved.ObjectValues[0];
        if (!value.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension) &&
            !value.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue)) return resolved;

        var lookupType = objectType;
        var name = source.PropertyName;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var memberName))
        {
            name = memberName;
            lookupType = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, source.XmlNamespace, objectXmlNamespace, context);
            if (lookupType is null) return resolved;
        }

        var caller = (ISymbol?)(context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
        var receiverConversion = context.Compilation.ClassifyCommonConversion(objectType, lookupType);
        var property = receiverConversion.IsIdentity || receiverConversion.IsImplicit && receiverConversion.IsReference
            ? TypeMemberFinder.FindProperty(lookupType, name) : null;
        if (property is { IsStatic: false } && property.Parameters.IsEmpty)
        {
            if (IsExcludedScalarObjectCollection(property.Type, name)) return resolved;
            if (source.HasNamespaceDeclarations || !source.Attributes.IsDefaultOrEmpty ||
                WpfScalarPropertyTextBinder.HasNonWhitespaceXmlText(source.RawTextContent ?? source.TextContent))
                return ReportScalarObjectTarget(source, resolved, context, "Use one object value without property-element attributes, namespace declarations or mixed text.");
            var payload = BindCanonicalDependencyPropertyPayload(name, objectType, lookupType, context, out var inaccessibleField);
            if (payload is not null)
                return resolved with { ScalarObjectTarget = new ResolvedPropertyValueTarget(
                    ResolvedPropertyValueTargetKind.FrameworkProperty,
                    ToDisplayName(lookupType), payload.PropertyOwnerTypeName!, name,
                    ScalarObjectRuntimeTypeName(property.Type, context), FrameworkPayload: payload) };
            if (inaccessibleField)
                return ReportScalarObjectTarget(source, resolved, context, "The canonical dependency-property field is not publicly accessible.");
            if (objectType.IsValueType || property.SetMethod is not { } setter ||
                !context.Compilation.IsSymbolAccessibleWithin(property, caller) ||
                !context.Compilation.IsSymbolAccessibleWithin(setter, caller) ||
                !CanRepresentScalarObjectType(property.Type))
                return ReportScalarObjectTarget(source, resolved, context, "The CLR target requires an accessible instance setter on a reference-type receiver.");
            return resolved with { ScalarObjectTarget = new ResolvedPropertyValueTarget(
                ResolvedPropertyValueTargetKind.ClrProperty, ToDisplayName(lookupType),
                ToDisplayName(property.ContainingType), property.Name, ScalarObjectRuntimeTypeName(property.Type, context)) };
        }

        var setters = new List<IMethodSymbol>();
        foreach (var current in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(lookupType))
        {
            foreach (var setter in current.GetMembers("Set" + name).OfType<IMethodSymbol>())
            {
                if (!setter.IsStatic || setter.IsGenericMethod || setter.Parameters.Length != 2 ||
                    setter.MethodKind != MethodKind.Ordinary ||
                    setter.Parameters.Any(parameter => parameter.RefKind != RefKind.None || !CanRepresentScalarObjectType(parameter.Type)) ||
                    !context.Compilation.IsSymbolAccessibleWithin(setter, caller)) continue;
                // A derived setter with the same signature hides its base declaration.
                if (!setters.Any(existing => SymbolEqualityComparer.Default.Equals(existing.Parameters[0].Type, setter.Parameters[0].Type) &&
                    SymbolEqualityComparer.Default.Equals(existing.Parameters[1].Type, setter.Parameters[1].Type))) setters.Add(setter);
            }
        }
        if (setters.Count != 1)
            return ReportScalarObjectTarget(source, resolved, context, setters.Count == 0
                ? "No accessible, non-generic two-parameter static setter can represent this target."
                : "The attached target has multiple accessible static setter signatures: " +
                  string.Join(", ", setters.Select(setter => setter.ToDisplayString()).OrderBy(signature => signature, StringComparer.Ordinal)) + ".");
        var attachedSetter = setters[0];
        var valueType = attachedSetter.Parameters[1].Type;
        if (IsExcludedScalarObjectCollection(valueType, name)) return resolved;
        if (source.HasNamespaceDeclarations || !source.Attributes.IsDefaultOrEmpty ||
            WpfScalarPropertyTextBinder.HasNonWhitespaceXmlText(source.RawTextContent ?? source.TextContent))
            return ReportScalarObjectTarget(source, resolved, context, "Use one object value without property-element attributes, namespace declarations or mixed text.");
        var targetConversion = context.Compilation.ClassifyCommonConversion(objectType, ScalarObjectRuntimeType(attachedSetter.Parameters[0].Type, context));
        if (objectType.IsValueType || !(targetConversion.IsIdentity || targetConversion.IsImplicit && targetConversion.IsReference))
            return ReportScalarObjectTarget(source, resolved, context, "The attached setter's target parameter is not applicable to this reference-type receiver.");
        var attachedPayload = BindCanonicalDependencyPropertyPayload(name, objectType, lookupType, context, out var inaccessibleAttachedField);
        if (attachedPayload is not null)
            return resolved with { ScalarObjectTarget = new ResolvedPropertyValueTarget(
                ResolvedPropertyValueTargetKind.FrameworkProperty, ToDisplayName(lookupType),
                attachedPayload.PropertyOwnerTypeName!, name, ScalarObjectRuntimeTypeName(valueType, context), FrameworkPayload: attachedPayload) };
        if (inaccessibleAttachedField)
            return ReportScalarObjectTarget(source, resolved, context, "The canonical dependency-property field is not publicly accessible.");
        if (attachedSetter.DeclaredAccessibility != Accessibility.Public)
        {
            var publicGetters = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(lookupType)
                .SelectMany(type => type.GetMembers("Get" + name).OfType<IMethodSymbol>())
                .Where(getter => getter.IsStatic && !getter.IsGenericMethod && getter.Parameters.Length == 1 &&
                    getter.DeclaredAccessibility == Accessibility.Public && !getter.ReturnsVoid).ToArray();
            if (publicGetters.Length > 0 && !publicGetters.Any(getter =>
                SymbolEqualityComparer.Default.Equals(getter.Parameters[0].Type, attachedSetter.Parameters[0].Type) &&
                SymbolEqualityComparer.Default.Equals(getter.ReturnType, valueType)))
                return ReportScalarObjectTarget(source, resolved, context, "The public attached getter does not pair with the non-public setter.");
        }
        return resolved with { ScalarObjectTarget = new ResolvedPropertyValueTarget(
            ResolvedPropertyValueTargetKind.StaticSetter, ToDisplayName(lookupType),
            ToDisplayName(attachedSetter.ContainingType), attachedSetter.Name, ScalarObjectRuntimeTypeName(valueType, context),
            SetterTargetTypeName: ScalarObjectRuntimeTypeName(attachedSetter.Parameters[0].Type, context)) };
    }

    private static ITypeSymbol ScalarObjectRuntimeType(ITypeSymbol type, BindingContext context) =>
        type.TypeKind == TypeKind.Dynamic ? context.Compilation.GetSpecialType(SpecialType.System_Object) : type;

    private static string ScalarObjectRuntimeTypeName(ITypeSymbol type, BindingContext context) =>
        ToDisplayName(ScalarObjectRuntimeType(type, context));

    private static bool IsExcludedScalarObjectCollection(ITypeSymbol type, string name) =>
        name != "ItemsSource" && (TypeMemberFinder.IsCollectionLikeType(type) || TypeMemberFinder.IsDictionaryLikeType(type));

    private static bool CanRepresentScalarObjectType(ITypeSymbol type) =>
        type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter) &&
        !(type is INamedTypeSymbol { IsRefLikeType: true });

    private static ResolvedPropertyElementAssignment ReportScalarObjectTarget(
        XamlPropertyElement source, ResolvedPropertyElementAssignment resolved, BindingContext context, string message)
    {
        context.Diagnostics.Add(new DiagnosticInfo("TX0221", "Scalar object target '" + source.PropertyName + "': " + message,
            context.Document.FilePath, source.Line, source.Column, true));
        return resolved;
    }

    private static bool CanAssignScalarDuringInitialization(IPropertySymbol property, BindingContext context)
    {
        if (property is not { IsStatic: false, SetMethod: { IsInitOnly: false } setter } ||
            !property.Parameters.IsEmpty || TypeMemberFinder.IsCollectionLikeType(property.Type) ||
            TypeMemberFinder.IsDictionaryLikeType(property.Type)) return false;
        var caller = (ISymbol?)(context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null) ?? context.Compilation.Assembly;
        return context.Compilation.IsSymbolAccessibleWithin(setter, caller);
    }

    private static ImmutableArray<ResolvedNamedElement> ResolveNamedElements(
        ResolvedObjectNode root, BindingContext context)
    {
        var classSymbol = context.Document.ClassFullName is { } className
            ? context.Compilation.GetTypeByMetadataName(className) : null;
        var builder = ImmutableArray.CreateBuilder<ResolvedNamedElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Traverse(root);
        return builder.ToImmutable();

        void Traverse(ResolvedObjectNode node)
        {
            if (node.Name is { } name && !string.IsNullOrWhiteSpace(name) && seen.Add(name) &&
                (classSymbol is null || classSymbol.GetMembers(name).Length == 0))
                builder.Add(new ResolvedNamedElement(name, node.TypeName,
                    node.FieldModifier ?? "internal", node.Line, node.Column));

            // Template names are retained on nodes for local factories, not
            // promoted into the enclosing view's fields or namescope.
            if (node.HasSemantic(ResolvedObjectNodeSemanticFlags.CreatesNameScope)) return;
            foreach (var child in node.Children) Traverse(child);
            foreach (var property in node.PropertyElementAssignments)
                foreach (var value in property.ObjectValues) Traverse(value);
        }
    }

    private static void ValidateTemplateFactoryPropertyElements(ResolvedObjectNode node, BindingContext context, bool isFactoryNode)
    {
        foreach (var property in node.PropertyElementAssignments)
        {
            var supportedScalar = property.IsScalarText && (property.ScalarValue is null ||
                !string.IsNullOrWhiteSpace(property.GetFrameworkPropertyFieldName("WPF")));
            if (isFactoryNode && !supportedScalar)
                context.Diagnostics.Add(new DiagnosticInfo("TX0214", "The template factory cannot emit property element '" +
                    node.TypeName.Replace("global::", string.Empty) + "." + property.PropertyName + "'.",
                    context.Document.FilePath, property.Line, property.Column, true));
            foreach (var value in property.ObjectValues)
                ValidateTemplateFactoryPropertyElements(value, context,
                    isFactoryNode: !isFactoryNode && property.PropertyName == "VisualTree");
        }
        foreach (var child in node.Children)
            ValidateTemplateFactoryPropertyElements(child, context, isFactoryNode || node.ContentPropertyName == "VisualTree");
    }

    private static string BuildPackUri(XamlDocumentModel document, Compilation compilation)
    {
        var assemblyName = compilation.AssemblyName ?? "Application";
        var targetPath = document.TargetPath.Replace('\\', '/').TrimStart('/');
        return "/" + assemblyName + ";component/" + CanonicalizeResourcePath(targetPath);
    }

    private static string CanonicalizeResourcePath(string path)
    {
        // Match WPF's MIT-licensed ResourceIDHelper: canonicalize and escape the URI
        // path before lowercasing it. The assembly portion keeps its original case.
        var baseUri = new Uri("http://foo/");
        var sourceUri = new Uri(baseUri, path.Replace("#", "%23"));
        if (baseUri.Scheme != sourceUri.Scheme || baseUri.Host != sourceUri.Host)
            return string.Empty;

        var basePath = baseUri.GetComponents(UriComponents.Path, UriFormat.UriEscaped).ToLowerInvariant();
        var sourcePath = sourceUri.GetComponents(UriComponents.Path, UriFormat.UriEscaped).ToLowerInvariant();
        return sourcePath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)
            ? sourcePath.Substring(basePath.Length)
            : string.Empty;
    }

    internal static string? BuildObjectNodeKeyExpression(string? key, BindingContext context, int line, int column)
    {
        var value = key?.Trim();
        if (value is null or "")
        {
            return null;
        }

        if (WpfResourceKeySemantics.TryBindKnownKey(value, context, line, column, out var keyExpression))
            return keyExpression;
        if (CodeGenUtilities.MarkupParser.TryParseMarkupExtension(value, out var markup))
        {
            var resolution = WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context);
            if (resolution.Error is not null)
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0205", resolution.Error,
                    context.Document.FilePath, line, column, true));
                return "default(object)";
            }
            switch (WpfMarkupExtensionSemantics.Classify(markup.Name, context))
            {
                case XamlMarkupExtensionKind.Type:
                    return MarkupExtensionResolver.ConvertAssignmentValue(value, context, line, column).ValueExpression;
                case XamlMarkupExtensionKind.Static:
                    return "(object)(" + WpfStaticMemberBinder.BindMarkup(markup, context, line, column).FactoryExpression + ")";
            }
        }
        if (value.StartsWith("{}", StringComparison.Ordinal))
            return CodeGenUtilities.EscapeStringLiteral(value.Substring(2));
        return CodeGenUtilities.EscapeStringLiteral(value);
    }

    private static string ToDisplayName(ITypeSymbol symbol) =>
        symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", string.Empty);
}
