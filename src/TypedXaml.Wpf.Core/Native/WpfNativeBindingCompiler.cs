using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Diagnostics;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Prepares C# XAML for native WPF construction, with class-backed bindings or classless typed templates/styles.</summary>
public sealed class WpfNativeBindingCompiler
{
    private static readonly XNamespace XamlNamespace = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace DesignNamespace = WpfXmlNamespaces.BlendDesign;
    private static bool IsCompiledBindingObject(XName name) =>
        name.LocalName == "Bind" && WpfXmlNamespaces.IsTypedXaml(name.NamespaceName);
    private const string CompiledBindingObjectShape =
        "A compiled binding collection child requires Path and accepts Mode, IsAsync, UpdateSourceTrigger, Delay, Debounce, " +
        "Converter, ConverterParameter, ConverterCulture, FallbackValue, TargetNullValue, StringFormat, BindingGroupName, " +
        "ValidatesOnExceptions, ValidatesOnDataErrors, ValidatesOnNotifyDataErrors, and NotifyOnValidationError where supported.";

    private static bool IsCompiledBindingObjectAttribute(string name) =>
        WpfCompiledBinding.IsLiteralValueOption(name) ||
        name is "Path" or "Mode" or "IsAsync" or "UpdateSourceTrigger" or "Delay" or "Debounce" or "Converter" or "ConverterParameter" or
            "ValidatesOnExceptions" or "ValidatesOnDataErrors" or "ValidatesOnNotifyDataErrors" or "NotifyOnValidationError";

    /// <summary>Returns standard XAML and binding factories without generating a view constructor or object graph.</summary>
    /// <remarks>Unrelated pre-markup C# errors, such as a missing InitializeComponent, do not invalidate semantic preparation.</remarks>
    private readonly bool useBatchedValidation;
    internal WpfNativeTemplateQuery? TemplateQuery { get; init; }
    private readonly bool preferStockBindings;
    internal int? CompactPreviewLine { get; init; }
    internal bool CaptureValidationDocument { get; init; }
    internal bool DirectBindings { get; init; }
    internal bool DirectTwoWayBindings { get; init; }
    internal bool DirectBindingsReport { get; init; }
    internal const string ActiveBranchesSymbol = "TYPEDXAML_WPF_ACTIVE_BRANCHES";
    internal IReadOnlyDictionary<string, bool>? PageBranchSettings { get; init; }
    internal static bool UseActiveBranches(Compilation compilation, bool? pageOverride = null) =>
        compilation.SyntaxTrees.FirstOrDefault()?.Options is CSharpParseOptions parse &&
        (pageOverride ?? parse.PreprocessorSymbolNames.Contains(ActiveBranchesSymbol)) && !HotReloadExpressionEmitter.IsEnabled(parse);
    private readonly bool implicitProperties;
    private readonly bool implicitExtensions;
    private readonly string? sharedSupportOwner;

    public WpfNativeBindingCompiler() : this(useBatchedValidation: true) { }

    private readonly IReadOnlyList<XamlDocumentModel> resourceDocuments;
    private readonly IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources;
    private readonly ImmutableHashSet<string> resourceConstants = ImmutableHashSet<string>.Empty;

    public WpfNativeBindingCompiler(bool useBatchedValidation) : this(useBatchedValidation, Array.Empty<XamlDocumentModel>()) { }

    internal WpfNativeBindingCompiler(bool useBatchedValidation, bool implicitProperties, bool implicitExtensions = false)
        : this(useBatchedValidation)
    {
        this.implicitProperties = implicitProperties;
        this.implicitExtensions = implicitExtensions;
    }

    public WpfNativeBindingCompiler(bool useBatchedValidation, IReadOnlyList<XamlDocumentModel> resourceDocuments)
        : this(useBatchedValidation, resourceDocuments, Array.Empty<WpfNativeReferencedResourceDictionary>()) { }

    public WpfNativeBindingCompiler(bool useBatchedValidation, IReadOnlyList<XamlDocumentModel> resourceDocuments,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources)
        : this(useBatchedValidation, resourceDocuments, referencedResources, preferStockBindings: false) { }

    /// <summary>Allows a package-free export to use stock markup where compiler proof permits it.</summary>
    public WpfNativeBindingCompiler(bool useBatchedValidation, IReadOnlyList<XamlDocumentModel> resourceDocuments,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources, bool preferStockBindings)
    {
        this.useBatchedValidation = useBatchedValidation;
        this.preferStockBindings = preferStockBindings;
        this.resourceDocuments = resourceDocuments;
        this.referencedResources = referencedResources;
    }

    internal WpfNativeBindingCompiler(bool useBatchedValidation, IReadOnlyList<XamlDocumentModel> resourceDocuments,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources, bool preferStockBindings,
        string? sharedSupportOwner, string? constantFingerprints, bool implicitProperties = false,
        bool implicitExtensions = false)
        : this(useBatchedValidation, resourceDocuments, referencedResources, preferStockBindings)
    {
        this.sharedSupportOwner = sharedSupportOwner;
        this.implicitProperties = implicitProperties;
        this.implicitExtensions = implicitExtensions;
        if (constantFingerprints is { Length: > 0 } && constantFingerprints.Length <= WpfResourceConstantFingerprint.MaxEntries * 45)
            resourceConstants = constantFingerprints.Split(',').ToImmutableHashSet(StringComparer.Ordinal);
    }

    internal static string EmitSharedBindingSupport(string supportOwner, WpfNativeBindingSupport support)
    {
        if (support == WpfNativeBindingSupport.None) return string.Empty;
        const string globalPrefix = "global::";
        if (!supportOwner.StartsWith(globalPrefix, StringComparison.Ordinal) ||
            !SyntaxFacts.IsValidIdentifier(supportOwner.Substring(globalPrefix.Length)))
            throw new ArgumentException("Expected a globally qualified generated binding support type.", nameof(supportOwner));

        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable disable");
        builder.AppendLine();
        builder.AppendLine("internal static class " + supportOwner.Substring(globalPrefix.Length));
        builder.AppendLine("{");
        if ((support & (WpfNativeBindingSupport.ReadOnly | WpfNativeBindingSupport.Writable)) != 0)
            PropertyDescriptorEmitter.EmitHelpers(builder, "    ",
                includeWritable: (support & WpfNativeBindingSupport.Writable) != 0, shared: true);
        if ((support & WpfNativeBindingSupport.Validation) != 0)
            ValidationBindingEmitter.EmitHelpers(builder, "    ", shared: true);
        if ((support & WpfNativeBindingSupport.FormValidation) != 0)
            FormValidationBindingEmitter.EmitHelpers(builder, "    ", shared: true);
        if ((support & WpfNativeBindingSupport.Async) != 0)
            AsyncBindingEmitter.EmitHelpers(builder, "    ", shared: true);
        if ((support & WpfNativeBindingSupport.Expression) != 0)
            ExpressionBindingEmitter.EmitHelpers(builder, "    ", shared: true);
        WpfNativeDirectBindingEmitter.EmitSharedHelpers(builder, support);
        builder.AppendLine("}");
        WpfNativeDirectBindingEmitter.EmitBatchHook(builder, supportOwner, support);
        if ((support & WpfNativeBindingSupport.Profiler) != 0)
            builder.AppendLine(WpfBindingProfileEmitter.Runtime);
        return builder.ToString();
    }

    internal static string EmitHotReloadBindSupport() => HotReloadBindingEmitter.Emit();

    public WpfNativeBindingCompilation Prepare(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options = null, CancellationToken cancellationToken = default) =>
        PrepareCore(input, compilation, options, cancellationToken, namespaceOnly: false);

    /// <summary>Prepares a classless ResourceDictionary, emitting helpers for typed DataTemplate bindings and direct typed Style values.</summary>
    /// <remarks>Native path validation is separate; Style values require their own type contract and a direct Setter.Value sink.</remarks>
    public WpfNativeBindingCompilation PrepareResourceDictionary(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options = null, CancellationToken cancellationToken = default) =>
        PrepareCore(input, compilation, options, cancellationToken, namespaceOnly: true);

    /// <summary>Prepares Native bindings and records exact authored member spans when they can be proved.</summary>
    public WpfNativeBindingCompilation PrepareForEditor(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options, bool namespaceOnly, CancellationToken cancellationToken)
        => PrepareCore(input, compilation, options, cancellationToken, namespaceOnly, includeDiagnosticSpans: true);

    /// <summary>Audits known string keys in the project's stock resource dictionaries and their known merges.</summary>
    public ImmutableArray<DiagnosticInfo> ValidateResourceKeys(Compilation compilation, CancellationToken cancellationToken = default)
    {
        var document = resourceDocuments.FirstOrDefault(candidate => candidate.IsValid);
        if (document is null) return ImmutableArray<DiagnosticInfo>.Empty;
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            diagnostics, strictMode: false, csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false);
        new WpfNativeResourceLookup(context, resourceDocuments, referencedResources, resourceConstants).ValidateKeys(cancellationToken);
        return diagnostics.ToImmutable();
    }

    internal static ImmutableArray<WpfNativePathCorrection> FindPathCorrections(XamlFileInput input, Compilation compilation,
        GeneratorOptions options, bool namespaceOnly, CancellationToken cancellationToken, bool implicitExtensions, bool implicitProperties,
        bool supportsEditor310 = true, bool supportsEditor311 = true)
    {
        var corrections = ImmutableArray.CreateBuilder<WpfNativePathCorrection>();
        CollectPathMembers(input, compilation, options, namespaceOnly,
            new WpfNativePathQuery { Corrections = corrections, SupportsEditor310 = supportsEditor310, SupportsEditor311 = supportsEditor311 },
            cancellationToken, implicitProperties: implicitProperties, implicitExtensions: implicitExtensions);
        return corrections.ToImmutable();
    }

    internal static ImmutableArray<WpfNativeLocalizationCorrection> FindLocalizationCorrections(XamlFileInput input, Compilation compilation,
        GeneratorOptions options, bool namespaceOnly, CancellationToken cancellationToken, bool implicitExtensions, bool implicitProperties,
        bool supportsEditor37 = true)
    {
        var corrections = ImmutableArray.CreateBuilder<WpfNativeLocalizationCorrection>();
        CollectPathMembers(input, compilation, options, namespaceOnly,
            new WpfNativePathQuery { LocalizationCorrections = corrections, SupportsEditor37 = supportsEditor37 },
            cancellationToken, implicitProperties: implicitProperties, implicitExtensions: implicitExtensions);
        return corrections.ToImmutable();
    }

    internal static void CollectPathMembers(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        bool namespaceOnly, WpfNativePathQuery query, CancellationToken cancellationToken, bool implicitProperties = false,
        bool implicitExtensions = false)
    {
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: false, implicitProperties: implicitProperties,
            implicitExtensions: implicitExtensions);
        compiler.PrepareOnce(input, compilation, options, cancellationToken, namespaceOnly, validationSession: null,
            pathQuery: query);
    }

    private WpfNativeBindingCompilation PrepareCore(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options, CancellationToken cancellationToken, bool namespaceOnly, bool includeDiagnosticSpans = false)
    {
        WpfNativeBindingCompilation PreparePass(WpfBindingValidationSession? validation) =>
            PrepareOnce(input, compilation, options, cancellationToken, namespaceOnly, validation,
                pathQuery: null, includeDiagnosticSpans: includeDiagnosticSpans)
            ?? throw new InvalidOperationException("Only an editor path query can skip producing a compilation.");

        if (!useBatchedValidation) return PreparePass(null);
        // Two enum operands can each need a lookup before the expression itself can be checked.
        const int maxValidationWaves = 3;
        var session = new WpfBindingValidationSession();
        for (var wave = 0; ; wave++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WpfNativeBindingCompilation? result = null;
            try
            {
                result = PreparePass(session);
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, session) && (session.Unsupported || session.HasPending))
            {
                // Discovery has no public result. Complete its queries or use
                // fresh serial state without finishing a discarded preparation.
            }
            if (session.Unsupported) break;
            if (!session.HasPending) return result!;
            if (wave == maxValidationWaves || !session.CompletePending(cancellationToken)) break;
        }
        // Failed/unsupported batches use the original path and fresh state, so
        // full negative diagnostics, ordering and authored locations stay intact.
        return PreparePass(null);
    }

    private WpfNativeBindingCompilation? PrepareOnce(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options, CancellationToken cancellationToken, bool namespaceOnly,
        WpfBindingValidationSession? validationSession, WpfNativePathQuery? pathQuery,
        bool includeDiagnosticSpans = false)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        if (compilation is null) throw new ArgumentNullException(nameof(compilation));
        options ??= GeneratorOptions.From(EmptyOptions.Instance, compilation.AssemblyName);
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var capture = new CaptureDocument();
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        var parser = profile.CreateNativeParser(compilation, options, settings, capture);
        var parsed = parser.Parse(input);
        if (options.ImplicitProjectNamespacesEnabled)
            WpfCompactViewClass.AddParserDiagnostics(diagnostics, parsed.Diagnostics, parsed.Document);
        else
            diagnostics.AddRange(parsed.Diagnostics);
        var genericTypes = input.Text.IndexOf(":TypeArguments", StringComparison.Ordinal) >= 0 &&
            parsed.Document is { IsValid: true } genericDocument && capture.Document?.Root is { } genericRoot
            ? new WpfNativeGenericTypes(genericRoot, capture.IgnoredNamespaces, genericDocument, diagnostics, cancellationToken)
            : null;
        if (genericTypes is not null && HasErrors(diagnostics)) return Failure(diagnostics);
        if (parsed.Document is not { IsValid: true } document ||
            capture.Document?.Root is null || compilation.Language != LanguageNames.CSharp ||
            (!namespaceOnly && !document.IsClassBacked))
        {
            if (!namespaceOnly && options.ImplicitProjectNamespacesEnabled &&
                parsed.Document is { IsValid: true, IsClassBacked: false } unbound && WpfCompactViewClass.Supports(unbound.RootObject))
                diagnostics.Add(WpfCompactViewClass.MissingClass(unbound));
            else
                Report(diagnostics, input, 1, 1, namespaceOnly
                    ? "Namespace-only native preparation requires a valid C# classless ResourceDictionary document."
                    : "Native binding preparation requires a valid C# class-backed XAML document.");
            return Failure(diagnostics);
        }

        if (HasErrors(diagnostics)) return Failure(diagnostics);

        var controlFlow = false;
        if (!namespaceOnly)
        {
            var propertyElementLocations = new HashSet<(int Line, int Column)>();
            CollectPropertyElementLocations(document.RootObject);
            foreach (var attribute in capture.Document.Root.DescendantsAndSelf().Attributes(XamlNamespace + "DataType"))
            {
                var owner = (IXmlLineInfo)attribute.Parent!;
                if (!owner.HasLineInfo() ||
                    !propertyElementLocations.Contains((owner.LineNumber, owner.LinePosition))) continue;
                var location = Location(attribute);
                Report(diagnostics, input, location.Line, location.Column,
                    "x:DataType is not supported on property elements; declare the type on an object element instead.");
            }
            if (HasErrors(diagnostics)) return Failure(diagnostics);

            void CollectPropertyElementLocations(XamlObjectNode node)
            {
                controlFlow = controlFlow || WpfNativeControlFlow.IsDeclaration(node);
                foreach (var property in node.PropertyElements)
                {
                    propertyElementLocations.Add((property.Line, property.Column));
                    foreach (var value in property.ObjectValues) CollectPropertyElementLocations(value);
                }
                foreach (var child in node.ConstructorArguments) CollectPropertyElementLocations(child);
                foreach (var child in node.ChildObjects) CollectPropertyElementLocations(child);
            }
        }

        if (namespaceOnly)
        {
            foreach (var attribute in capture.Document.Root.DescendantsAndSelf().Attributes().Where(attribute =>
                         (attribute.Name.NamespaceName is "http://schemas.microsoft.com/winfx/2006/xaml" or
                             "http://schemas.microsoft.com/winfx/2009/xaml") &&
                         (attribute.Name.LocalName is "Class" or "CompileBindings" or "Precompile" ||
                          attribute.Name.LocalName == "DataType" && attribute.Name.Namespace != XamlNamespace)))
            {
                var location = Location(attribute);
                Report(diagnostics, input, location.Line, location.Column,
                    "This compiler directive is not supported by namespace-only resource dictionary preparation.");
            }
            if (HasErrors(diagnostics)) return Failure(diagnostics);
        }

        var bindingDefaults = ReadBindingDefaults(capture.Document.Root, capture.IgnoredNamespaces, input, diagnostics, namespaceOnly);
        if (HasErrors(diagnostics)) return Failure(diagnostics);
        WpfNativeControlFlow? flow = null;
        if (controlFlow || namespaceOnly && capture.Document.Root.Descendants().Any(e =>
                e.Name.NamespaceName == WpfXmlNamespaces.TypedXaml && e.Name.LocalName is "If" or "For" or "Switch" or "Await" or "Match"))
        {
            flow = new WpfNativeControlFlow();
            document = flow.Normalize(document, capture.Document.Root, capture.IgnoredNamespaces,
                compilation, implicitProperties, diagnostics, cancellationToken);
            if (HasErrors(diagnostics)) return Failure(diagnostics);
        }
        var declarativeTriggers = new WpfNativeDeclarativeTriggers(capture.Document.Root, capture.IgnoredNamespaces, cancellationToken);
        var compactStyles = new WpfNativeCompactStyles(capture.Document.Root, capture.IgnoredNamespaces, implicitProperties, cancellationToken);
        document = declarativeTriggers.Normalize(document, compactStyles);
        var stateMatches = new WpfNativeMatch(capture.Document.Root, capture.IgnoredNamespaces, cancellationToken);
        document = stateMatches.Normalize(document, cancellationToken);

        WpfNativeDetails? details = null;
        if (input.Text.IndexOf("DetailOf", StringComparison.Ordinal) >= 0 ||
            input.Text.IndexOf("EmptyText", StringComparison.Ordinal) >= 0)
        {
            details = new WpfNativeDetails();
            document = details.Normalize(document, capture.Document.Root, capture.IgnoredNamespaces,
                implicitProperties, diagnostics, cancellationToken);
            if (HasErrors(diagnostics)) return Failure(diagnostics);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var checkNotifications = (pathQuery is null && CompactPreviewLine is null || pathQuery?.RecordMissingNotification is not null) &&
            WpfNotificationAnalysis.Supports(compilation);
        compilation = validationSession is null
            ? profile.PrepareCompilation(compilation, ImmutableArray.Create(document), cancellationToken)
            : validationSession.PrepareCompilation(compilation, () => profile.PrepareCompilation(compilation, ImmutableArray.Create(document), cancellationToken));
        var factoryOwner = namespaceOnly ? "__WXSG_NativeResource_" + Identity(document) : null;
        var nativeBindingArguments = new Dictionary<(int Line, int Column), ImmutableArray<(string Name, string Value)>>();
        var nativeStockBindings = preferStockBindings ? new Dictionary<(int Line, int Column), string>() : null;
        ImmutableDictionary<DiagnosticInfo, TextSpan>.Builder? diagnosticSpans = null;
        WpfBindingMigrationEdits? authoredValues = null;
        var viewType = namespaceOnly ? null : compilation.GetTypeByMetadataName(document.ClassFullName!);
        var sharedDescriptors = sharedSupportOwner is not null && !includeDiagnosticSpans
            ? new PropertyDescriptorEmitter.SharedScope(sharedSupportOwner, viewType)
            : null;
        WpfNativeDirectBindingPlanner? directPlanner = null;
        var notifications = checkNotifications ? new WpfNotificationAnalysis(compilation, cancellationToken) : null;
        var context = new BindingContext(document, compilation,
            XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation), diagnostics,
            options.StrictMode, options.CSharpExpressionsEnabled, options.ImplicitCSharpExpressionsEnabled,
            nativeTemplateFactoryOwner: factoryOwner, validationSession: validationSession, nativeBindingArguments: nativeBindingArguments,
            nativeStockBindings: nativeStockBindings, nativePathQuery: pathQuery,
            recordMissingBindingMember: includeDiagnosticSpans ? RecordMissingBindingMember : null, sharedDescriptors: sharedDescriptors,
            recordAttributeValueSpan: RecordAttributeValueSpan, nativeBindingDefaults: bindingDefaults,
            implicitExtensions: implicitExtensions,
            recordRefresh: DirectBindingsReport && DirectBindings || pathQuery?.Explanations is not null
                ? (assignment, property) => directPlanner?.RecordRefresh(assignment, property) : null,
            notifications: notifications);
        if (compactStyles.HasDeclarations && context.NativePathQuery?.Members is not null)
            WpfBindingMemberCompletion.CollectStyleProperties(capture.Document.Root, context);
        stateMatches.ReportDeclarations(context);
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));
        var aliases = implicitProperties
            ? new WpfNativeImplicitProperties(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken)
            : null;
        if (!namespaceOnly && document.IsClassBacked && (details?.HasDetails == true || aliases?.HasLabelTarget == true || WpfElementSource.IsUsed(document.RootObject, context)))
            context = context.WithElementNames(genericTypes is not null && pathQuery?.SupportsEditor310 != false);
        var keyClass = capture.Document.Root.Attribute(XName.Get("ResourceKeys.Class", WpfXmlNamespaces.TypedXaml));
        if (keyClass is not null && !document.RootObject.PropertyAssignments.Any(WpfNativeResourceKeyClass.IsDeclaration))
        {
            var location = Location(keyClass);
            Report(diagnostics, input, location.Line, location.Column, "tx:ResourceKeys.Class cannot be in an ignored namespace.");
        }
        var resourceKeySource = WpfNativeResourceKeyClass.Emit(document, diagnostics, cancellationToken);
        var rowTypeDeclarations = ValidateRowTypeDeclarations(document, capture.Document.Root, context, namespaceOnly, cancellationToken);
        var gridShorthand = new WpfNativeGridShorthand(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken, aliases);
        var previewNeedsColumns = CompactPreviewLine is { } line && !compactStyles.HasDeclarationAt(line) && details?.HasDeclarationAt(line) != true &&
            (namespaceOnly || !gridShorthand.HasDeclarationAt(line));
        var spacing = input.Text.IndexOf("Spacing", StringComparison.Ordinal) >= 0
            ? new WpfNativeStackPanelSpacing(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken, aliases)
            : null;
        var inlineStates = WpfNativeInlineStateSetters.MayContainDeclaration(input.Text)
            ? new WpfNativeInlineStateSetters(capture.Document.Root, capture.IgnoredNamespaces, context, implicitProperties, cancellationToken)
            : null;
        // Every authored form contains the case-sensitive XML name Load, including
        // invalid property elements. tx:If can synthesize a host without that token.
        var deferredLoad = flow is not null || input.Text.IndexOf("Load", StringComparison.Ordinal) >= 0
            ? new WpfNativeDeferredLoad(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken, flow)
            : null;
        var focus = input.Text.IndexOf("Focus", StringComparison.Ordinal) >= 0
            ? new WpfNativeFocus(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken)
            : null;
        var localization = input.Text.IndexOf("Loc", StringComparison.Ordinal) >= 0
            ? new WpfNativeLocalization(capture.Document.Root, capture.IgnoredNamespaces, context, cancellationToken)
            : null;
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));
        if (namespaceOnly)
        {
            var rootNode = document.RootObject;
            var rootType = TypeResolver.ResolveTypeSymbol(rootNode.XmlNamespace, rootNode.XmlTypeName,
                rootNode.TypeArguments, context.WithXmlNamespaces(rootNode.XmlNamespaces));
            if (!WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", compilation, out var dictionaryType) ||
                dictionaryType is null || !SymbolEqualityComparer.Default.Equals(rootType, dictionaryType))
                Report(diagnostics, input, document.RootObject.Line, document.RootObject.Column,
                    "Namespace-only native preparation requires the canonical WPF ResourceDictionary root.");
            if (HasErrors(diagnostics)) return Failure(diagnostics);
            var annotations = ValidateDictionaryTypeAnnotations(document, capture.Document.Root, capture.IgnoredNamespaces,
                context, cancellationToken);
            if (HasErrors(diagnostics)) return Failure(diagnostics);
            // The model retains the type scope. Consume only the admitted original
            // annotations before native rewriting can replace their XML attributes.
            foreach (var annotation in annotations) annotation.Remove();
            capture.Document.Root.DescendantsAndSelf().Attributes()
                .Where(attribute => WpfNativeTypeScopeEnricher.IsDataType(attribute.Name)).Remove();
        }
        if (CompactPreviewLine is null)
            capture.Document.Root.Attributes().Where(attribute => WpfNativeTypeScopeEnricher.IsPreviewBindings(attribute.Name)).Remove();
        keyClass?.Remove();
        var eventReceivers = namespaceOnly ? null : new WpfNativeEventReceiverCollector(document, capture.Document);
        var eventCalls = new WpfNativeEventCalls();
        var owningViewBindings = new WpfNativeOwningViewBindings(context, genericTypes is not null && pathQuery?.SupportsEditor310 != false);
        var bindings = ImmutableArray.CreateBuilder<ResolvedPropertyAssignment>();
        var nativeValues = new Dictionary<(int Line, int Column), string>();
        Action<DiagnosticInfo, XamlPropertyAssignment, string>? recordMarkupArgument =
            includeDiagnosticSpans ? RecordMarkupArgument : null;
        var activeBranches = UseActiveBranches(compilation,
            PageBranchSettings?.TryGetValue(input.FilePath, out var enabled) == true ? enabled : null);
        var parseOptions = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var profiling = !namespaceOnly && sharedDescriptors is not null && WpfBindingProfileEmitter.Enabled(parseOptions);
        var planDirect = pathQuery is null ? DirectBindings : pathQuery.Explanations is not null ||
            activeBranches && pathQuery.RecordMissingNotification is not null;
        var nativeMarkup = new WpfNativeMarkupRewriter(capture.Document.Root, settings.GlobalXmlnsPrefixes.Keys)
        {
            IsDesignerPreview = CompactPreviewLine is not null,
            DirectBindings = planDirect && pathQuery?.SupportsEditor36 != false && !namespaceOnly &&
                document.IsClassBacked && CompactPreviewLine is null && !preferStockBindings,
            ImplicitProperties = aliases,
            TypedResources = new WpfNativeResourceLookup(context, resourceDocuments, referencedResources, resourceConstants)
            {
                RecordLiteralKey = recordMarkupArgument,
                TemplateQuery = TemplateQuery,
                CompactStyles = compactStyles,
                RequiresNonNullValue = stateMatches.RequiresNonNullResource
            }
        };
        var boundScopeTypes = ImmutableDictionary.CreateBuilder<(int Line, int Column), INamedTypeSymbol>();
        directPlanner = planDirect && !namespaceOnly && document.IsClassBacked && CompactPreviewLine is null &&
            !preferStockBindings
            ? new WpfNativeDirectBindingPlanner(capture.Document.Root, pathQuery?.DirectTwoWayBindings ?? DirectTwoWayBindings,
                collectDataTriggers: pathQuery?.SupportsEditor36 != false) { ActiveBranches = activeBranches, ProfileBranches = profiling }
            : null;
        var directDataTriggers = directPlanner?.DataTriggers;
        if (directDataTriggers is not null)
        {
            directDataTriggers.ActiveBranches = activeBranches;
            directDataTriggers.ProfileTargets = profiling;
        }
        var compiledTemplates = directPlanner is not null && !profiling && pathQuery is null &&
            compilation.Language == LanguageNames.CSharp
            ? directPlanner.CreateTemplatePlanner()
            : null;
        var visitor = new BindingVisitor(bindings, nativeMarkup, nativeValues, cancellationToken, namespaceOnly,
            eventReceivers, eventCalls, deferredLoad, focus, localization, owningViewBindings, declarativeTriggers, stateMatches,
            boundScopeTypes, recordMarkupArgument, details, compactStyles, implicitProperties, directPlanner, flow, directDataTriggers, genericTypes,
            compiledTemplates);
        visitor.Visit(document.RootObject, context);
        details?.Bind((template, scope, row) =>
        {
            boundScopeTypes[(template.Line, template.Column)] = row;
            visitor.Visit(template, scope, itemTemplateScope: new ItemTemplateScope(row, null), deferredCallScope: true);
        });
        if (previewNeedsColumns && !nativeMarkup.HasPreviewColumnsAt(CompactPreviewLine.GetValueOrDefault()) &&
            localization?.HasDeclarationAt(CompactPreviewLine.GetValueOrDefault()) != true)
            return Failure(diagnostics);

        // Corrections, completion and references collect their answers during traversal.
        // Editor diagnostics and previews still need the full lowering and emission pass.
        if (pathQuery is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasErrors(diagnostics)) notifications?.Report(context);
            if (directPlanner is not null && pathQuery.Explanations is { } queryExplanations)
                queryExplanations.AddRange(WpfBindingExplanation.Describe(directPlanner, bindings, input.Text, flow, directDataTriggers, nativeMarkup));
            return null;
        }
        if (validationSession?.HasPending == true)
            throw new WpfPendingBindingValidationException(validationSession);
        deferredLoad?.ReportUnbound();
        flow?.ReportUnbound(context);
        focus?.ReportUnbound();
        declarativeTriggers.ReportUnvisited(context);
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));
        notifications?.Report(context);

        WpfNativeBindingCompilation WithDiagnosticSpans(WpfNativeBindingCompilation result) =>
            diagnosticSpans is null ? result : result with { DiagnosticSpans = diagnosticSpans.ToImmutable() };

        void RecordMarkupArgument(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment, string token)
        {
            authoredValues ??= new WpfBindingMigrationEdits(input.Text, capture.Document.Root);
            if (authoredValues.FindSingleMarkupArgumentSpan(assignment, token) is { } span)
                (diagnosticSpans ??= ImmutableDictionary.CreateBuilder<DiagnosticInfo, TextSpan>())[diagnostic] = span;
        }

        void RecordAttributeValueSpan(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment, TextSpan decodedSpan)
        {
            authoredValues ??= new WpfBindingMigrationEdits(input.Text, capture.Document.Root);
            if (authoredValues.FindAttributeValueSpan(assignment, decodedSpan) is { } span)
                (diagnosticSpans ??= ImmutableDictionary.CreateBuilder<DiagnosticInfo, TextSpan>())[diagnostic] = span;
        }

        void RecordMissingBindingMember(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment, int segmentIndex,
            string member, Func<string?>? _)
        {
            authoredValues ??= new WpfBindingMigrationEdits(input.Text, capture.Document.Root);
            if (authoredValues.FindPathMemberSpan(assignment.Line, assignment.Column, assignment.Value, segmentIndex, member) is { } span)
                (diagnosticSpans ??= ImmutableDictionary.CreateBuilder<DiagnosticInfo, TextSpan>())[diagnostic] = span;
        }

        // The shared parser currently collects conditional mappings at the document root.
        // This native preparation boundary also guards local declarations before they
        // can escape into standard WPF XAML, using the shared namespace grammar.
        foreach (var declaration in capture.Document.Root.DescendantsAndSelf().Attributes()
                     .Where(attribute => attribute.IsNamespaceDeclaration))
        {
            if (!XamlConditionalNamespaceUtilities.TrySplitConditionalNamespaceUri(
                    declaration.Value, out _, out _)) continue;
            var location = Location(declaration);
            Report(diagnostics, input, location.Line, location.Column,
                "Conditional XML namespaces need a native preparation transform and are not yet supported by this backend.");
        }
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));

        // Keep design-time binding extensions and the user's PreviewBindings opt-in. The Designer
        // can't resolve generated CLR binding factories for an unsaved editor snapshot.
        var ordered = CompactPreviewLine is not null ? ImmutableArray<ResolvedPropertyAssignment>.Empty :
            bindings.OrderBy(binding => binding.Line).ThenBy(binding => binding.Column).ToImmutableArray();
        var xml = capture.Document;
        // Bindings and localization can share the index of original attributes.
        // Control flow can synthesize attributes with their own source locations.
        var attributes = flow is null || bindings.Count == 0 && nativeValues.Count == 0
            ? nativeMarkup.AttributeIndex
            : xml.Root!.DescendantsAndSelf().Attributes()
                .Where(attribute => !attribute.IsNamespaceDeclaration)
                .GroupBy(attribute => Location(attribute)).ToDictionary(group => group.Key, group => group.ToArray());
        XAttribute? FindAttribute((int Line, int Column) key) =>
            attributes.TryGetValue(key, out var matches) && matches.Length == 1 && matches[0].Document == xml
                ? matches[0] : null;
        var identity = Identity(document);
        var extensionName = "__WXSG_Binding_" + identity;
        var factoryName = "__WXSG_CreateNativeBinding_" + identity;
        var prefix = FindUnusedPrefix(xml.Root!, settings.GlobalXmlnsPrefixes.Keys);
        var targets = new List<XAttribute>(ordered.Length);
        var stockTargets = preferStockBindings ? new List<(XAttribute Attribute, string Markup)>() : null;
        var adapterAssignments = preferStockBindings ? ImmutableArray.CreateBuilder<ResolvedPropertyAssignment>(ordered.Length) : null;
        WpfBindingProfileEmitter? profiler = null;
        if (profiling)
        {
            profiler = new WpfBindingProfileEmitter(identity, input.TargetPath, input.Text);
            profiler.Describe(directPlanner, nativeMarkup, directDataTriggers, ordered);
        }
        var markupBindings = ImmutableArray.CreateBuilder<WpfNativeBindingEmitter.MarkupBinding>(ordered.Length);
        var support = WpfNativeBindingSupport.None;
        foreach (var binding in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindAttribute((binding.Line, binding.Column)) is not { } authored)
            {
                Report(diagnostics, input, binding.Line, binding.Column,
                    "Cannot identify exactly one original XAML attribute for this compiled binding.");
                continue;
            }
            if (authored.Parent is { } element && IsCompiledBindingObject(element.Name) &&
                (element.HasElements ||
                 element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) ||
                 element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration &&
                    (attribute.Name.NamespaceName.Length != 0 || !IsCompiledBindingObjectAttribute(attribute.Name.LocalName)))))
            {
                WpfCompiledBinding.Report(context, binding.Line, binding.Column,
                    CompiledBindingObjectShape);
                continue;
            }
            if (!WpfNativeBindingEmitter.TryLower(binding.ValueExpression, parseOptions, sharedDescriptors, out var markupBinding))
            {
                Report(diagnostics, input, binding.Line, binding.Column,
                    "Cannot lower the compiled binding to a native WPF binding object.");
                continue;
            }
            var target = nativeMarkup.BindingTarget(binding, authored);
            if (binding.FrameworkPayload is { BindingKind: WpfNativeSuggestions.DisplayKind })
            {
                // Keep the literal DisplayMemberPath in BAML for the WPF item containers.
                target = new XAttribute("CompiledDisplayMember", "");
                authored.Parent!.Add(target);
            }
            if (nativeStockBindings is not null && nativeStockBindings.TryGetValue((binding.Line, binding.Column), out var stockMarkup) &&
                target.Name.Namespace == XNamespace.None && target.Parent is { } targetElement &&
                !IsCompiledBindingObject(targetElement.Name) && targetElement.GetDefaultNamespace() == WpfXmlNamespaces.Presentation)
            {
                stockTargets!.Add((target, stockMarkup));
                continue;
            }
            targets.Add(target);
            adapterAssignments?.Add(binding);
            markupBindings.Add(markupBinding);
            support |= markupBinding.Support;
        }
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));

        // Namespace context supplied to the parser is semantic metadata, not physical xmlns declarations.
        XAttribute? implicitLocal = null;
        foreach (var mapping in document.XmlNamespaces.OrderBy(mapping => mapping.Key, StringComparer.Ordinal))
        {
            if (mapping.Key == "xml" || string.IsNullOrWhiteSpace(mapping.Value)) continue;
            var name = mapping.Key.Length == 0 ? XName.Get("xmlns") : XNamespace.Xmlns + mapping.Key;
            if (xml.Root.Attribute(name) is not null) continue;
            // Global defaults may name an SDK RootNamespace with no CLR symbols.
            // Native WPF emits a C# using for every physical CLR declaration, even
            // when unused. Track only the implicit local declaration for cleanup.
            if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(
                    mapping.Value, out var clrNamespace, out _) &&
                !ContainsNamespace(compilation.GlobalNamespace, clrNamespace)) continue;
            xml.Root.SetAttributeValue(name, mapping.Value);
            if (mapping.Key == "local" && mapping.Value.StartsWith("clr-namespace:", StringComparison.Ordinal) &&
                mapping.Value.IndexOf(';') < 0)
                implicitLocal = xml.Root.Attribute(name);
        }
        // Synthetic attributes have no authored line and column. Emit them only after
        // binding validation and indexing the original XML for editor spans.
        if (options.ImplicitProjectNamespacesEnabled && document.IsClassBacked && xml.Root.Attribute(XamlNamespace + "Class") is null)
        {
            EnsureRootNamespacePrefix(xml.Root, XamlNamespace, "x");
            xml.Root.SetAttributeValue(XamlNamespace + "Class", document.ClassFullName);
            if (document.ClassModifier is not null)
                xml.Root.SetAttributeValue(XamlNamespace + "ClassModifier", document.ClassModifier);
        }

        // The Designer loads a regular WPF document. Give implicit extensions their schema
        // prefix, but only for bindings we resolved. Never rewrite arbitrary markup or literals.
        if (CompactPreviewLine is not null && implicitExtensions)
        {
            var previewParser = new MarkupExpressionParser();
            foreach (var binding in bindings)
            {
                if (FindAttribute((binding.Line, binding.Column)) is not { Parent: { } owner } attribute ||
                    !previewParser.TryParseMarkupExtension(attribute.Value, out var markup) ||
                    !WpfMarkupExtensionSemantics.IsImplicitExtension(markup.Name, owner.GetDefaultNamespace().NamespaceName, compilation))
                    continue;
                var qualifier = owner.GetPrefixOfNamespace(WpfXmlNamespaces.TypedXaml);
                if (string.IsNullOrEmpty(qualifier))
                {
                    qualifier = prefix;
                    xml.Root.SetAttributeValue(XNamespace.Xmlns + qualifier, WpfXmlNamespaces.TypedXaml);
                }
                attribute.Value = attribute.Value.Insert(attribute.Value.IndexOf(markup.Name, StringComparison.Ordinal), qualifier + ":");
            }
        }

        foreach (var rewrite in nativeValues)
        {
            if (FindAttribute(rewrite.Key) is not { } attribute)
            {
                Report(diagnostics, input, rewrite.Key.Line, rewrite.Key.Column,
                    "Cannot identify exactly one original XAML attribute for this native markup value.");
                continue;
            }
            attribute.Value = rewrite.Value;
        }
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));
        if (stockTargets is not null)
            foreach (var (attribute, markup) in stockTargets)
                attribute.Value = markup;

        var adapters = adapterAssignments?.ToImmutable() ?? ordered;
        var liveExpressions = !namespaceOnly && HotReloadExpressionEmitter.IsEnabled(parseOptions)
            ? HotReloadExpressionEmitter.Lift(document, targets, markupBindings, adapters,
                parseOptions!.PreprocessorSymbolNames.Contains("TYPED_XAML_EXPRESSION_CHECK")) : string.Empty;
        if (adapters.Length != 0)
            xml.Root.SetAttributeValue(XNamespace.Xmlns + prefix, "clr-namespace:" + document.ClassNamespace);
        for (var index = 0; index < targets.Count; index++)
        {
            var extensionType = WpfNativeBindingEmitter.ExtensionTypeName(extensionName, markupBindings[index].BaseType);
            var target = targets[index];
            var hasArguments = nativeBindingArguments.TryGetValue((adapters[index].Line, adapters[index].Column), out var arguments);
            if (target.Parent is { } element && IsCompiledBindingObject(element.Name))
            {
                // The native collection receives the initialized Binding object.
                element.Name = XName.Get(extensionType, "clr-namespace:" + document.ClassNamespace);
                foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).ToArray())
                {
                    if (!hasArguments || !arguments.Any(argument => argument.Name == attribute.Name.LocalName))
                        attribute.Remove();
                }
                element.SetAttributeValue("Id", index);
                if (hasArguments)
                {
                    foreach (var argument in arguments)
                        element.SetAttributeValue(argument.Name, argument.Value);
                }
                continue;
            }

            var markup = "{" + prefix + ":" + extensionType + " Id=" + index;
            if (hasArguments)
                markup += ", " + string.Join(", ", arguments.Select(argument => argument.Name + "=" + argument.Value));
            if (owningViewBindings.UsesOwningViewSource(adapters[index].Line, adapters[index].Column))
                markup += ", Source={" + prefix + ":" + WpfNativeBindingEmitter.OwningViewSourceExtensionTypeName(extensionName) + "}";
            if (eventCalls.HasGuard(adapters[index].Line, adapters[index].Column))
                target.Parent!.SetAttributeValue("IsEnabled", markup + "}");
            else
                target.Value = markup + "}";
        }

        spacing?.Apply();
        localization?.Apply(prefix, CompactPreviewLine is not null, flow is null ? attributes : null);
        nativeMarkup.ApplyPropertyAttributeNames();
        inlineStates?.Apply();
        var genericSource = genericTypes?.Apply(xml.Root!, settings.GlobalXmlnsPrefixes.Keys.Append(prefix), context, cancellationToken);
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));

        // Structural lowering adds attributes only after all original-source
        // coordinate matching and binding/value replacements have completed.
        nativeMarkup.ApplyTargetTypeText();
        nativeMarkup.ApplyTypeTargetObjects();
        nativeMarkup.ApplyColumnSortPaths();
        nativeMarkup.ApplyColumnLists();
        nativeMarkup.ApplyVirtualization();
        gridShorthand.Apply(nativeMarkup);
        nativeMarkup.ApplyFormFields(context);
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));
        flow?.Apply(document, CompactPreviewLine);
        deferredLoad?.Apply(prefix + ":" + WpfNativeDirectBindingEmitter.RootClassName(identity) + ".When");
        focus?.Apply();
        declarativeTriggers.Apply();
        stateMatches.Apply();
        compactStyles.Apply(context);
        details?.Apply(context);
        if (HasErrors(diagnostics)) return WithDiagnosticSpans(Failure(diagnostics));

        (ImmutableDictionary<(int Line, int Column), INamedTypeSymbol>, Compilation)? preparedScopeTypes =
            boundScopeTypes.Count == 0 ? null : (boundScopeTypes.ToImmutable(), compilation);
        var sharedSupport = sharedDescriptors is null ? WpfNativeBindingSupport.None : support | sharedDescriptors.Usage;
        if (profiler is not null) sharedSupport |= WpfNativeBindingSupport.Profiler;
        var localizedFormats = localization is not null && CompactPreviewLine is null
            ? localization.GetFormatContracts() : ImmutableArray<(string, string, int)>.Empty;
        if (namespaceOnly)
        {
            if (adapters.Length == 0 && CompactPreviewLine is null)
                RemoveUnusedLocalPrefix(implicitLocal);
            var (prepared, sourceMap) = NativeXamlSourceMap.SerializeWithSourceMap(input.FilePath, input.Text, xml);
            var dictionarySource = WpfNativeBindingEmitter.Emit(document, extensionName, factoryName, adapters,
                markupBindings.ToImmutable(), support, factoryOwner, includeLocalSupport: sharedDescriptors is null) +
                (localization?.Emit(CompactPreviewLine is not null) ?? string.Empty) + resourceKeySource;
            var dictionaryHint = dictionarySource.Length == 0
                ? "dictionary_" + identity + ".native-dictionary.xaml"
                : factoryOwner + ".native-bindings.g.cs";
            return WithDiagnosticSpans(new WpfNativeBindingCompilation(true, prepared,
                dictionarySource, dictionaryHint, ordered.Length + (CompactPreviewLine is null ? localization?.Count ?? 0 : 0), diagnostics.ToImmutable())
            {
                SourceMap = sourceMap,
                LocalizedFormats = localizedFormats,
                BindingSupport = sharedSupport,
                ValidationDocument = CaptureValidationDocument ? parsed.Document : null,
                BoundScopeTypes = preparedScopeTypes
            });
        }

        // Keep Blend hints in package-free exports and Designer snapshots.
        var preserveDesign = preferStockBindings || CompactPreviewLine is not null;
        if (preserveDesign)
            PreserveStockDesignMetadata(xml.Root);

        foreach (var declaration in rowTypeDeclarations) declaration.Remove();

        foreach (var attribute in xml.Root.DescendantsAndSelf().Attributes().ToArray())
            if (attribute.Name.Namespace == XamlNamespace &&
                attribute.Name.LocalName is "DataType" or "CompileBindings" or "Precompile" ||
                !preserveDesign && attribute.Name.Namespace == DesignNamespace ||
                WpfNativeTypeScopeEnricher.IsDataType(attribute.Name))
                attribute.Remove();
        if (!preserveDesign)
            xml.Root.DescendantsAndSelf().Where(IsDesignElement).Remove();

        var directGenerated = string.Empty;
        var queueTargets = directPlanner is not null &&
            (nativeMarkup.DirectColumnCount > 0 || directDataTriggers is { HasEntries: true } || compiledTemplates is { HasLiveEntries: true }) &&
            parseOptions?.PreprocessorSymbolNames.Contains(WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol) == true;
        var targetQueue = !queueTargets ? null : sharedDescriptors is null
            ? "__TxObservation_" + identity : sharedDescriptors.Owner + ".DirectSession.__TxObservation";
        if (directPlanner is { HasEntries: true })
        {
            var directPrefix = prefix;
            var directNs = string.IsNullOrEmpty(document.ClassNamespace)
                ? "clr-namespace:"
                : "clr-namespace:" + document.ClassNamespace;
            if (xml.Root.GetNamespaceOfPrefix(directPrefix) is null)
                xml.Root.SetAttributeValue(XNamespace.Xmlns + directPrefix, directNs);
            directPlanner.Apply(xml.Root, directPrefix,
                WpfNativeDirectBindingEmitter.RootClassName(identity),
                idx => WpfNativeDirectBindingEmitter.TemplateClassName(identity, idx));
        }
        if (directPlanner is not null && (directPlanner.HasEntries || queueTargets))
        {
            directGenerated = WpfNativeDirectBindingEmitter.Emit(document, identity, directPlanner, sharedDescriptors?.Owner, queueTargets, out var directSupport);
            sharedSupport |= directSupport;
        }
        if (directDataTriggers is { HasEntries: true })
        {
            var triggerPrefix = prefix;
            var triggerNs = string.IsNullOrEmpty(document.ClassNamespace)
                ? "clr-namespace:"
                : "clr-namespace:" + document.ClassNamespace;
            if (xml.Root.GetNamespaceOfPrefix(triggerPrefix) is null)
                xml.Root.SetAttributeValue(XNamespace.Xmlns + triggerPrefix, triggerNs);
            directDataTriggers.Apply(xml.Root, triggerPrefix, identity);
            directGenerated += directDataTriggers.Emit(document, identity, targetQueue);
        }
        if (compiledTemplates is { HasEntries: true })
        {
            var templatePrefix = prefix;
            var templateNs = string.IsNullOrEmpty(document.ClassNamespace)
                ? "clr-namespace:"
                : "clr-namespace:" + document.ClassNamespace;
            if (xml.Root.GetNamespaceOfPrefix(templatePrefix) is null)
                xml.Root.SetAttributeValue(XNamespace.Xmlns + templatePrefix, templateNs);
            compiledTemplates.Apply(xml.Root, templatePrefix, identity);
            directGenerated += compiledTemplates.Emit(document, identity, targetQueue);
        }

        var explanations = ImmutableArray<WpfBindingExplanation>.Empty;
        if (DirectBindingsReport && directPlanner is not null)
        {
            var directColumnCount = nativeMarkup.DirectColumnCount;
            var directCount = directPlanner.TotalEntryCount + (directDataTriggers?.TotalBindingCount ?? 0) +
                (compiledTemplates?.TotalBindingCount ?? 0) + directColumnCount;
            var fallbackCount = Math.Max(0, ordered.Length - directColumnCount);
            var totalCount = directCount + fallbackCount;
            if (totalCount > 0)
            {
                var pct = (int)Math.Round(100.0 * directCount / totalCount);
                diagnostics.Add(new DiagnosticInfo("TX0241",
                    $"Direct bindings: {directCount}/{totalCount} ({pct}%)" +
                    (fallbackCount > 0 ? $" — {fallbackCount} fell back to stock WPF Binding." : "."),
                    input.FilePath, 1, 1, false));
                explanations = WpfBindingExplanation.Describe(directPlanner, ordered, input.Text, flow, directDataTriggers, nativeMarkup);
                if (compiledTemplates is { HasEntries: true })
                    explanations = explanations.AddRange(compiledTemplates.DescribeExplanations(input.Text))
                        .OrderBy(item => item.Span.Start).ToImmutableArray();
                foreach (var explanation in explanations)
                {
                    var start = explanation.Location.Start;
                    var diagnostic = new DiagnosticInfo("TX0241", explanation.Message,
                        input.FilePath, start.Line + 1, start.Character + 1, false);
                    diagnostics.Add(diagnostic);
                    (diagnosticSpans ??= ImmutableDictionary.CreateBuilder<DiagnosticInfo, TextSpan>())[diagnostic] = explanation.Span;
                }
            }
        }

        if (adapters.Length == 0 && directPlanner is not { HasEntries: true } &&
            directDataTriggers is not { HasEntries: true } &&
            compiledTemplates is not { HasEntries: true } && CompactPreviewLine is null)
            RemoveUnusedLocalPrefix(implicitLocal);

        var generated = WpfNativeBindingEmitter.Emit(document, extensionName, factoryName, adapters,
            markupBindings.ToImmutable(), support, includeLocalSupport: sharedDescriptors is null,
            includeOwningViewSource: owningViewBindings.HasBindings, exposeRunning: nativeMarkup.ShowsBusy, profiler: profiler) +
            eventCalls.Emit(document) + (focus?.Emit() ?? string.Empty) + (flow?.Emit(document, CompactPreviewLine is not null) ?? string.Empty) +
            (localization?.Emit(CompactPreviewLine is not null) ?? string.Empty) +
            nativeMarkup.EmitControlBehaviors(document.ClassNamespace) +
            nativeMarkup.EmitColumnEditors(document.ClassNamespace, targetQueue) +
            directGenerated + resourceKeySource + profiler?.EmitFields() + liveExpressions + genericSource;
        var hint = document.ClassFullName!.Replace('.', '_').Replace('+', '_') + ".native-bindings.g.cs";
        var (preparedXaml, preparedSourceMap) = NativeXamlSourceMap.SerializeWithSourceMap(input.FilePath, input.Text, xml);
        var survivingEvents = eventReceivers!.Surviving();
        var requiresEventProof = !survivingEvents.IsEmpty || eventReceivers.MayMapDirectHook(viewType);
        return WithDiagnosticSpans(new WpfNativeBindingCompilation(true, preparedXaml,
            generated, hint, ordered.Length + (directPlanner?.TotalEntryCount ?? 0) + (directDataTriggers?.TotalBindingCount ?? 0) + (compiledTemplates?.TotalBindingCount ?? 0) + (CompactPreviewLine is null ? localization?.Count ?? 0 : 0), diagnostics.ToImmutable())
        {
            BindingExplanations = explanations,
            SourceMap = preparedSourceMap,
            LocalizedFormats = localizedFormats,
            PreparedClassName = (string?)xml.Root.Attribute(XamlNamespace + "Class") ?? string.Empty,
            EventReceivers = survivingEvents,
            RequiresEventProof = requiresEventProof,
            EventProofImports = requiresEventProof ? GetEventProofImports(xml.Root) : ImmutableArray<string>.Empty,
            HasGenericChildren = !string.IsNullOrEmpty(genericSource),
            ImplicitExtensions = implicitExtensions,
            BindingSupport = sharedSupport,
            ValidationDocument = CaptureValidationDocument ? parsed.Document : null,
            BoundScopeTypes = preparedScopeTypes
        });
    }

    // WPF generates using directives from physical declarations, including nested ones.
    // A framework import such as System is not evidence of a project import.
    private static ImmutableArray<string> GetEventProofImports(XElement root)
    {
        var imports = ImmutableArray.CreateBuilder<string>();
        foreach (var element in root.DescendantsAndSelf())
        foreach (var attribute in element.Attributes())
            if (attribute.IsNamespaceDeclaration && XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(
                    attribute.Value, out var clrNamespace, out _))
                imports.Add(clrNamespace);
        return imports.ToImmutable();
    }

    // Even an unused same-assembly xmlns makes WPF compile a temporary assembly.
    // Inspect the lowered XML, where type annotations have already been consumed.
    // Keep the prefix for expanded names and for text such as x:Type or mc:Ignorable.
    private static void RemoveUnusedLocalPrefix(XAttribute? declaration)
    {
        if (declaration?.Parent is not { } root) return;
        XNamespace local = declaration.Value;
        foreach (var node in root.DescendantNodesAndSelf())
        {
            if (node is XElement element)
            {
                // Inline C# may rely on a using that WPF derives from xmlns:local.
                if (element.Name.Namespace == local || element.Name == XamlNamespace + "Code") return;
                foreach (var attribute in element.Attributes())
                    if (attribute.Name.Namespace == local ||
                        (!attribute.IsNamespaceDeclaration && attribute.Value.IndexOf("local", StringComparison.Ordinal) >= 0))
                        return;
            }
            else if (node is XText text && text.Value.IndexOf("local", StringComparison.Ordinal) >= 0)
                return;
        }
        declaration.Remove();
    }

    private static bool IsDesignElement(XElement element) => element.Name.Namespace == DesignNamespace;

    private static void PreserveStockDesignMetadata(XElement root)
    {
        XNamespace compatibility = WpfXmlNamespaces.MarkupCompatibility;
        var processContent = compatibility + "ProcessContent";
        var ignorable = compatibility + "Ignorable";

        // ProcessContent can make the children of an ignored element runtime
        // content. Preserve Native behavior for any such top-level Blend subtree.
        foreach (var element in root.Descendants().Where(IsDesignElement)
                     .Where(element => !element.Ancestors().Any(IsDesignElement)).ToArray())
        {
            if (ProcessesDesignContent(element, processContent))
                element.Remove();
        }

        var hasUnprotectedHints = root.DescendantsAndSelf()
            .Where(element => IsDesignElement(element) || element.Attributes().Any(attribute => attribute.Name.Namespace == DesignNamespace))
            .Any(element => !element.AncestorsAndSelf().Attributes(ignorable).Any(directive =>
                XamlWhitespaceTokenSemantics.SplitTokens(directive.Value).Any(prefix =>
                    directive.Parent!.GetNamespaceOfPrefix(prefix) == DesignNamespace)));
        if (!hasUnprotectedHints)
            return;

        // WPF resolves Ignorable aliases where the directive is declared and
        // inherits the resulting namespace URI through child scopes.
        var designPrefix = EnsureRootNamespacePrefix(root, DesignNamespace, "d");
        EnsureRootNamespacePrefix(root, compatibility, "mc");
        var existing = (string?)root.Attribute(ignorable);
        root.SetAttributeValue(ignorable, string.IsNullOrWhiteSpace(existing) ? designPrefix : existing + " " + designPrefix);
    }

    private static bool ProcessesDesignContent(XElement element, XName processContent)
    {
        foreach (var directive in element.AncestorsAndSelf().Attributes(processContent))
        {
            var hasDesignRule = false;
            foreach (var token in XamlWhitespaceTokenSemantics.SplitTokens(directive.Value))
            {
                var separator = token.IndexOf(':');
                if (separator <= 0 || directive.Parent!.GetNamespaceOfPrefix(token.Substring(0, separator)) != DesignNamespace)
                    continue;

                hasDesignRule = true;
                var localName = token.Substring(separator + 1);
                if (localName == element.Name.LocalName || localName == "*")
                    return true;
            }

            // WPF inherits the nearest rule set for this URI, even if that set
            // does not match the element. Other namespaces do not shadow it.
            if (hasDesignRule)
                return false;
        }

        return false;
    }

    private static string EnsureRootNamespacePrefix(XElement root, XNamespace xmlNamespace, string preferredPrefix)
    {
        var declaration = root.Attributes().FirstOrDefault(attribute =>
            attribute.Name.Namespace == XNamespace.Xmlns && attribute.Value == xmlNamespace.NamespaceName);
        if (declaration is not null)
            return declaration.Name.LocalName;

        var prefix = preferredPrefix;
        for (var suffix = 1; root.Attribute(XNamespace.Xmlns + prefix) is not null; suffix++)
            prefix = preferredPrefix + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        root.SetAttributeValue(XNamespace.Xmlns + prefix, xmlNamespace.NamespaceName);
        return prefix;
    }

    private static XAttribute[] ValidateRowTypeDeclarations(XamlDocumentModel document, XElement root,
        BindingContext context, bool namespaceOnly, CancellationToken cancellationToken)
    {
        var declarations = root.DescendantsAndSelf()
            .Attributes()
            .Where(attribute => WpfDataGridRowType.IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName))
            .ToArray();
        if (declarations.Length == 0) return declarations;
        var nodes = new List<XamlObjectNode>();
        var propertyLocations = new HashSet<(int Line, int Column)>();
        Collect(document.RootObject);
        var objects = nodes.ToLookup(node => (node.Line, node.Column));
        var admitted = new List<XAttribute>();
        foreach (var declaration in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = (IXmlLineInfo)declaration.Parent!;
            var ownerLocation = (owner.LineNumber, owner.LinePosition);
            var location = Location(declaration);
            if (propertyLocations.Contains(ownerLocation))
            {
                Report("tx:DataGrid.RowType is supported only on DataGrid objects, not property elements.");
                continue;
            }
            var owners = objects[ownerLocation].ToArray();
            // Markup ignored by the parser is not a compiler-owned declaration.
            if (owners.Length == 0) continue;
            if (owners.Length != 1)
            {
                Report("Cannot identify exactly one XAML object for tx:DataGrid.RowType.");
                continue;
            }
            if (namespaceOnly)
            {
                Report("tx:DataGrid.RowType requires a class-backed native view.");
                continue;
            }
            var node = owners[0];
            if (node.PropertyAssignments.Count(WpfDataGridRowType.IsDeclaration) > 1)
            {
                Report("Declare tx:DataGrid.RowType only once per DataGrid.");
                continue;
            }
            if (!node.PropertyAssignments.Any(assignment => WpfDataGridRowType.IsDeclaration(assignment) &&
                    assignment.Line == location.Line && assignment.Column == location.Column))
            {
                Report("tx:DataGrid.RowType cannot be ignored on a modeled XAML object.");
                continue;
            }
            var scoped = context.WithXmlNamespaces(node.XmlNamespaces);
            var nodeType = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, scoped);
            WpfDataGridRowType.ResolveDeclaredType(node, nodeType, scoped, reportDiagnostics: true);
            admitted.Add(declaration);

            void Report(string message) => context.Diagnostics.Add(new DiagnosticInfo("TX0218", message,
                document.FilePath, location.Line, location.Column, true));
        }
        return admitted.ToArray();

        void Collect(XamlObjectNode node)
        {
            nodes.Add(node);
            foreach (var child in node.ConstructorArguments) Collect(child);
            foreach (var child in node.ChildObjects) Collect(child);
            foreach (var property in node.PropertyElements)
            {
                propertyLocations.Add((property.Line, property.Column));
                foreach (var value in property.ObjectValues) Collect(value);
            }
        }
    }

    private static (string? Mode, string? UpdateSourceTrigger) ReadBindingDefaults(XElement root,
        ImmutableHashSet<string> ignoredNamespaces, XamlFileInput input,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics, bool namespaceOnly)
    {
        static string DefaultLocation(XName name) => "Use tx:" + name.LocalName +
            (name == WpfNativeTypeScopeEnricher.DefaultBindModeAttribute
                ? " on the root of a class-backed Native view or ResourceDictionary."
                : " as a root attribute on a class-backed Native view.");

        static bool IsDefault(XName name) => name == WpfNativeTypeScopeEnricher.DefaultBindModeAttribute ||
            name == WpfNativeTypeScopeEnricher.DefaultUpdateSourceTriggerAttribute;

        string? mode = null;
        string? trigger = null;
        foreach (var element in root.Descendants())
        {
            if (!IsDefault(element.Name)) continue;
            var location = (IXmlLineInfo)element;
            Report(diagnostics, input, location.LineNumber, location.LinePosition,
                DefaultLocation(element.Name));
        }
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(a => IsDefault(a.Name)).ToArray())
        {
            if (WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)) continue;
            var location = Location(attribute);
            if (attribute.Parent != root || namespaceOnly &&
                (root.Name.LocalName != "ResourceDictionary" || attribute.Name != WpfNativeTypeScopeEnricher.DefaultBindModeAttribute))
            {
                Report(diagnostics, input, location.Line, location.Column,
                    DefaultLocation(attribute.Name));
                continue;
            }

            if (attribute.Name == WpfNativeTypeScopeEnricher.DefaultBindModeAttribute)
            {
                mode = attribute.Value.Trim();
                if (mode is not ("OneTime" or "OneWay" or "TwoWay"))
                    Report(diagnostics, input, location.Line, location.Column,
                        "tx:Scope.DefaultBindMode requires OneTime, OneWay, or TwoWay.");
            }
            else
            {
                trigger = attribute.Value.Trim();
                if (!WpfBindingOptions.IsUpdateSourceTrigger(trigger))
                    Report(diagnostics, input, location.Line, location.Column,
                        "tx:Scope.DefaultUpdateSourceTrigger requires Default, PropertyChanged, LostFocus, or Explicit.");
            }
            attribute.Remove();
        }
        return (mode, trigger);
    }

    private static XAttribute[] ValidateDictionaryTypeAnnotations(XamlDocumentModel document, XElement root,
        ImmutableHashSet<string> ignoredNamespaces, BindingContext context, CancellationToken cancellationToken)
    {
        var annotations = root.DescendantsAndSelf().Attributes()
            .Where(attribute => attribute.Name == XamlNamespace + "DataType" ||
                WpfNativeTypeScopeEnricher.IsDataType(attribute.Name) &&
                !WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)).ToArray();
        if (annotations.Length == 0) return annotations;
        var nodes = Objects(document.RootObject).ToLookup(node => (node.Line, node.Column));
        var allowed = WpfNativeDictionaryTypeScopes.CollectAllowedDeclarations(document, context, cancellationToken);

        foreach (var annotation in annotations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ownerLocation = (IXmlLineInfo)annotation.Parent!;
            var owners = nodes[(ownerLocation.LineNumber, ownerLocation.LinePosition)].ToArray();
            var location = Location(annotation);
            var node = owners.Length == 1 ? owners[0] : null;
            var scoped = node is null ? context : context.WithXmlNamespaces(node.XmlNamespaces);
            if (node is null || !allowed.Contains(node))
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                    "x:DataType in a classless dictionary requires a template or Style with supported compiled reads, a DataContext-owning object inside a ControlTemplate visual body or a typed DataTemplate, or a direct non-shared Freezable or shared CollectionViewSource resource.",
                    document.FilePath, location.Line, location.Column, true));
                continue;
            }
            if (string.IsNullOrWhiteSpace(annotation.Value) ||
                TypeResolver.ResolveTypeToken(annotation.Value, scoped) is not INamedTypeSymbol)
                context.Diagnostics.Add(new DiagnosticInfo("TX0200", "Cannot resolve x:DataType '" + annotation.Value + "'.",
                    document.FilePath, location.Line, location.Column, true));
        }
        return annotations;

        static IEnumerable<XamlObjectNode> Objects(XamlObjectNode node)
        {
            yield return node;
            foreach (var child in node.ConstructorArguments.Concat(node.ChildObjects)
                         .Concat(node.PropertyElements.SelectMany(property => property.ObjectValues)))
                foreach (var descendant in Objects(child)) yield return descendant;
        }
    }

    private static bool ContainsNamespace(INamespaceSymbol root, string clrNamespace)
    {
        var current = root;
        foreach (var part in clrNamespace.Split('.'))
        {
            INamespaceSymbol? next = null;
            foreach (var member in current.GetNamespaceMembers())
                if (string.Equals(member.Name, part, StringComparison.Ordinal))
                {
                    next = member;
                    break;
                }
            if (next is null) return false;
            current = next;
        }
        return true;
    }

    private enum ResourcePlacement
    {
        None,
        SingleElementResourcesValue,
        DictionaryEntry
    }

    private readonly record struct TriggerBindingScope(string BindingOwner, INamedTypeSymbol? SourceType);
    private readonly record struct BindingCollectionTarget(INamedTypeSymbol? DeferredSourceType, bool AllowTwoWay,
        bool IsPrimaryColumn = false, ITypeSymbol? DeferredLiteralTarget = null, bool DefaultChildWritesSource = false);

    // The target comes from the property containing the collection. Only its immediate
    // children get that target, whether authored inline or in an explicit Bindings element.
    private readonly record struct BindingCollectionScope(string? Owner, BindingCollectionTarget? Target)
    {
        internal BindingCollectionScope ForChildren(INamedTypeSymbol? type, BindingContext context)
        {
            if (type is not { Name: "MultiBinding" or "PriorityBinding" } ||
                !WpfKnownTypeResolver.TryResolve("System.Windows.Data", type.Name, context.Compilation, out var collection) ||
                !SymbolEqualityComparer.Default.Equals(type, collection))
                return default;

            // A nested collection cannot forward the outer target to its own children.
            return new(type.Name, Owner is null ? Target : null);
        }

        internal BindingCollectionScope ForProperty(XamlObjectNode node, INamedTypeSymbol? type, XamlPropertyElement property,
            ref BindingContext valueContext, TriggerBindingScope? triggerScope, INamedTypeSymbol? rowType, bool namespaceOnly)
        {
            if (Owner is not null && WpfNativeMarkupRewriter.IsCanonicalProperty(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, type, valueContext, "System.Windows.Data", Owner, "Bindings"))
                return this;

            if (triggerScope is { } trigger && WpfNativeStyleScope.IsTriggerProperty(
                    property.PropertyName, property.XmlNamespace, node, type, valueContext, trigger.BindingOwner, "Binding"))
            {
                // Only the compiled child reads the deferred trigger source.
                var source = trigger.SourceType is not null && property.ObjectValues.Length == 1 ? valueContext.DataType : null;
                valueContext = valueContext.WithoutCompiledBindings();
                return source is null ? default : new(null, new BindingCollectionTarget(source, AllowTwoWay: false));
            }

            if (!namespaceOnly && rowType is not null && property.ObjectValues.Length == 1 &&
                WpfDataGridRowType.GetPrimaryBindingMember(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, type, valueContext) is { } columnMember)
                return new(null, new BindingCollectionTarget(rowType, AllowTwoWay: true, IsPrimaryColumn: true,
                    DeferredLiteralTarget: WpfDataGridRowType.GetCheckBoxCellLiteralTarget(node, type, columnMember, valueContext)));

            return new(null, ResolveDirectBindingCollectionTarget(node, type, property, valueContext, namespaceOnly));
        }
    }

    private readonly record struct ItemTemplateScope(INamedTypeSymbol? ItemType, WpfNativeCommandCalls.ItemScope? Commands);

    // Shared across one tree walk. Only lexical scope and the current node change during recursion.
    private sealed class BindingVisitor(
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, WpfNativeMarkupRewriter nativeMarkup,
        Dictionary<(int Line, int Column), string> nativeValues, CancellationToken cancellationToken, bool namespaceOnly,
        WpfNativeEventReceiverCollector? eventReceivers, WpfNativeEventCalls eventCalls, WpfNativeDeferredLoad? deferredLoad,
        WpfNativeFocus? focus, WpfNativeLocalization? localization,
        WpfNativeOwningViewBindings owningViewBindings, WpfNativeDeclarativeTriggers declarativeTriggers, WpfNativeMatch stateMatches,
        ImmutableDictionary<(int Line, int Column), INamedTypeSymbol>.Builder boundScopeTypes,
        Action<DiagnosticInfo, XamlPropertyAssignment, string>? recordMarkupArgument,
        WpfNativeDetails? details, WpfNativeCompactStyles compactStyles, bool implicitProperties, WpfNativeDirectBindingPlanner? directPlanner = null,
        WpfNativeControlFlow? flow = null, WpfNativeDirectDataTriggers? directDataTriggers = null,
        WpfNativeGenericTypes? genericTypes = null, WpfNativeCompiledTemplates? compiledTemplates = null)
    {
        internal void Visit(XamlObjectNode node, BindingContext inherited,
            WpfNativeStyleScope? setterScope = null, WpfNativeStyleScope? styleScope = null,
            bool inlineStyle = false, INamedTypeSymbol? columnRowType = null, TriggerBindingScope? triggerScope = null,
            ResourcePlacement resourcePlacement = ResourcePlacement.None, BindingCollectionScope collection = default,
            ItemTemplateScope itemTemplateScope = default, INamedTypeSymbol? gridViewRowType = null,
            bool deferredCallScope = false, INamedTypeSymbol? templateParentType = null, bool directInputBinding = false,
            WpfNativeTemplateParts? parts = null, bool inDataTemplate = false, bool inlineTemplateStyle = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WpfNativeOwningViewBindings.IsObject(node))
            {
                WpfCompiledBinding.Report(inherited, node.Line, node.Column, "Use tx:Control directly on a writable dependency-property attribute.");
                return;
            }
            if (WpfNativeMatch.IsBranchObject(node))
            {
                inherited.Diagnostics.Add(new DiagnosticInfo("TX0218", "Use tx:Case or tx:Default directly inside tx:Match.Cases.",
                    inherited.Document.FilePath, node.Line, node.Column, true));
                return;
            }
            if (WpfNativeTemplateBindings.IsObject(node))
            {
                WpfCompiledBinding.Report(inherited, node.Line, node.Column, "Use tx:TemplateBind directly on a writable dependency-property attribute.");
                return;
            }
            if (node.XmlTypeName is "Handler" or "HandlerExtension" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace))
            {
                inherited.Diagnostics.Add(new DiagnosticInfo(WpfNativeEventCalls.DiagnosticId, WpfNativeFormHandlers.Usage,
                    inherited.Document.FilePath, node.Line, node.Column, IsError: true));
                return;
            }
            if (node.XmlTypeName == "Call" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace))
            {
                inherited.Diagnostics.Add(new DiagnosticInfo(WpfNativeEventCalls.DiagnosticId, "Use tx:Call directly on a WPF event or Command attribute.",
                    inherited.Document.FilePath, node.Line, node.Column, IsError: true));
                return;
            }
            if (node.XmlTypeName == "Resource" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace))
            {
                inherited.Diagnostics.Add(new DiagnosticInfo("TX0227", "Use Typed XAML Resource as an attribute markup extension.",
                    inherited.Document.FilePath, node.Line, node.Column, true));
                return;
            }
            if (WpfNativeLocalization.IsObject(node))
            {
                inherited.Diagnostics.Add(new DiagnosticInfo(WpfNativeLocalization.DiagnosticId, "Use tx:Loc as an attribute markup extension.",
                    inherited.Document.FilePath, node.Line, node.Column, true));
                return;
            }
            // Compiler-only markup has no native CLR object type. Reject modeled object
            // forms before unresolved types can pass through to WPF; text stays literal.
            if (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) &&
                (node.XmlTypeName == "Bind" || WpfExpressionOptions.IsExpressionName(node.XmlTypeName)))
            {
                if (collection.Owner is { } parentBindingCollection && node.XmlTypeName == "Bind")
                {
                    var bindingCollectionScope = collection.Target;
                    var bindingContext = bindingCollectionScope?.DeferredSourceType is { } sourceType
                        ? inherited.WithDataType(sourceType).WithCompiledBindings()
                        : inherited;
                    BindBindingCollectionChild(node, bindingContext.WithXmlNamespaces(node.XmlNamespaces), bindings,
                        parentBindingCollection, nativeMarkup,
                        allowTwoWay: bindingCollectionScope?.AllowTwoWay ?? !namespaceOnly,
                        retainClipboardWriter: bindingCollectionScope is { IsPrimaryColumn: true } &&
                            parentBindingCollection == "MultiBinding",
                        deferredLiteralTarget: bindingCollectionScope?.DeferredLiteralTarget,
                        defaultChildWritesSource: bindingCollectionScope?.DefaultChildWritesSource == true);
                    return;
                }
                var message = "Compiler-only " + node.XmlTypeName +
                    " object elements are not supported; use attribute markup on a supported target.";
                if (node.XmlTypeName == "Bind") WpfCompiledBinding.Report(inherited, node.Line, node.Column, message);
                else WpfExpressionBinding.Report(inherited, node.Line, node.Column, message);
                return;
            }
            var nodeContext = inherited.WithXmlNamespaces(node.XmlNamespaces);
            INamedTypeSymbol? genericType = null;
            if (genericTypes is not null && node.PropertyAssignments.FirstOrDefault(WpfNativeGenericTypes.IsDirective) is { } directive)
            {
                genericType = genericTypes.Bind(node, directive, nodeContext, nativeMarkup.TypedResources);
                if (genericType is null) return;
            }
            var nodeType = genericType ?? TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, nodeContext);
            // A column receives an eventual row, never the containing view's model.
            // ResolveObjectScope can then apply an authoritative own annotation.
            if (WpfDataGridRowType.IsDataGridColumn(nodeType, nodeContext))
                inherited = inherited.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            // Classless ControlTemplate properties keep their separate trigger rules.
            var isControlTemplate = WpfNativeDictionaryTypeScopes.IsControlTemplate(nodeType, nodeContext);
            if (namespaceOnly && isControlTemplate)
                inherited = inherited.WithoutCompiledBindings();
            var scope = WpfSemanticBinder.ResolveObjectScope(node, inherited, inferNativeDataTemplate: true,
                nativeItemsSourceType: itemTemplateScope.ItemType, nativeObjectType: genericType, cancellationToken: cancellationToken);
            var context = nativeMarkup.ApplyLiveEditing(node, scope.Context);
            if (isControlTemplate && deferredLoad?.InheritsSource(node) == true)
                context = context.WithDataType(inherited.DataType, inherited.MissingTypeReason);
            else if (flow?.TryGetMatchBranchScope(node, inherited, context, out var matchScope, out var matchBranchType) == true)
            {
                context = matchScope;
                if (matchBranchType is not null)
                    boundScopeTypes[(node.Line, node.Column)] = matchBranchType;
            }
            // Resource bindings declare their own source contract. Depending on the
            // resource, WPF resolves it from the consumer or the dictionary owner.
            var typedResource = resourcePlacement != ResourcePlacement.None &&
                !string.IsNullOrWhiteSpace(node.DataType) && context.DataType is not null;
            if (!inlineStyle && context.NativeElementNamesAllowed &&
                WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var styleTypeForNames) &&
                styleTypeForNames is not null && scope.Type is not null &&
                TypeMemberFinder.IsSameOrDerivedFrom(scope.Type, styleTypeForNames))
                context = context.WithoutElementNames();
            eventReceivers?.Collect(node, scope.Type, context, cancellationToken);
            if (genericType is null) nativeMarkup.RewriteObject(node, scope.Type, context);
            var allowStyleScope = !namespaceOnly || !string.IsNullOrWhiteSpace(node.DataType);
            nativeMarkup.QueueTargetTypeText(node, scope.Type, context, includeStyleTargets: allowStyleScope);
            var objectStyleTarget = nativeMarkup.QueueTypeTargetObjects(node, scope.Type, context);
            var inTemplate = scope.Type is not null &&
                WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkTemplate", context.Compilation, out var templateType) &&
                templateType is not null && TypeMemberFinder.IsSameOrDerivedFrom(scope.Type, templateType);
            var isDataTemplate = inTemplate && scope.Type is not null &&
                WpfKnownTypeResolver.TryResolve("System.Windows", "DataTemplate", context.Compilation, out var dataTemplateType) &&
                dataTemplateType is not null && TypeMemberFinder.IsSameOrDerivedFrom(scope.Type, dataTemplateType);
            var itemScope = itemTemplateScope.Commands;
            if (itemScope is not null && !itemScope.Contains(node, scope.Type, context, inherited, inTemplate))
                itemScope = null;
            // A nested list still reads its ItemsSource from this row. Its children belong to a new scope.
            var nestedList = itemScope is not null && scope.Type is not null &&
                WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ItemsControl", context.Compilation, out var listType) &&
                listType is not null && TypeMemberFinder.IsSameOrDerivedFrom(scope.Type, listType);
            var activeTemplateParent = templateParentType is not null && !inTemplate &&
                node is { Condition: null, FactoryMethod: null } && node.ConstructorArguments.IsDefaultOrEmpty &&
                WpfNativeTemplateBindings.IsVisualElement(scope.Type, context) ? templateParentType : null;
            var deferredScope = inTemplate || WpfCompiledBinding.IsDeferredScope(scope.Type, context);
            var deferredCalls = deferredCallScope || resourcePlacement != ResourcePlacement.None || deferredScope;
            var sourceStyleScope = allowStyleScope ? WpfNativeStyleScope.Create(node, scope.Type, context, objectStyleTarget) : null;
            var ownStyleScope = sourceStyleScope;
            var childInDataTemplate = (inDataTemplate || isDataTemplate) && !isControlTemplate &&
                sourceStyleScope is null;
            if (inDataTemplate && !inTemplate && sourceStyleScope is null)
                directDataTriggers?.ObserveTarget(node, scope.Type, context);
            if (sourceStyleScope is not null) styleScope = sourceStyleScope;
            else if (deferredScope) styleScope = null;
            var itemsSourceType = WpfNativeItemsSourceType.Infer(node, scope.Type, context, out var itemsSourceCapture, out var collectionType);
            var useColumnHint = columnRowType is not null && node.DataType is null &&
                WpfDataGridRowType.IsDataGridColumn(scope.Type, context);
            var gridViewColumnRowType = WpfNativeGridViewRowType.GetColumnRowType(node, scope.Type, gridViewRowType, context);
            var setterValueContext = string.IsNullOrWhiteSpace(node.DataType) &&
                WpfNativeStyleScope.IsSetterProperty("Value", string.Empty, node, scope.Type, context, "Value") &&
                WpfNativeStyleScope.UsesInheritedDataContext(node, scope.Type, context, styleScope) is not false
                ? context.WithDataType(null, MissingDataTypeReason.ScopeBoundary) : context;
            if (node.Condition is not null)
                context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                    "Conditional XML namespaces need a native preparation transform and are not yet supported by this backend.",
                    context.Document.FilePath, node.Line, node.Column, true));
            var firstAttributeDiagnostic = context.Diagnostics.Count;
            var attributesEvaluated = stateMatches.Bind(node, context, bindings);
            try
            {
                compactStyles.BindInline(node, scope.Type, context, bindings);
                if (deferredLoad?.Bind(node, scope.Type, context, deferredCalls ? null : directPlanner) is { } guard)
                    bindings.Add(guard);
                if (flow?.BindMatch(node, scope.Type, context) is { } matchBinding)
                    bindings.Add(matchBinding);
                if (focus?.Bind(node, scope.Type, context, eager: !namespaceOnly && !deferredCalls) is { } focusGuard)
                    bindings.Add(focusGuard);
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                attributesEvaluated = false;
            }
            var isDeclarativeTrigger = declarativeTriggers.IsDeclared(node);
            if (isDeclarativeTrigger)
            {
                try
                {
                    if (declarativeTriggers.Bind(node, context, triggerScope is { BindingOwner: "DataTrigger" },
                            triggerScope?.SourceType) is { } conditionBinding)
                        bindings.Add(conditionBinding);
                }
                catch (WpfPendingBindingValidationException pending) when (
                    ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                {
                    attributesEvaluated = false;
                }
            }
            var commandBindings = WpfNativeCommandParameterValidation.TryCreateCapture(node, scope.Type, context);
            void RewriteBehavior(XamlPropertyAssignment assignment, INamedTypeSymbol? rowType)
            {
                try
                {
                    nativeMarkup.RewriteControlBehavior(node, assignment, scope.Type, context, bindings,
                        !namespaceOnly && context.CompiledBindingsAllowed && resourcePlacement == ResourcePlacement.None,
                        itemScope?.Parent, rowType);
                }
                catch (WpfPendingBindingValidationException pending) when (
                    ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                {
                    attributesEvaluated = false;
                }
            }

            XamlPropertyAssignment? selectedColumns = null;
            var templates = new WpfNativeResourceLookup.TemplateUses();
            WpfCompiledBinding.BoundValueType? boundContent = null, boundHeader = null, inspectedObject = null;
            var optionalControl = node.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
                scope.Type?.ContainingAssembly.Name == "TypedXaml.Wpf.Controls";
            var propertyGrid = optionalControl && node.XmlTypeName == "PropertyGrid";
            var editForm = optionalControl && node.XmlTypeName == "Form";
            var suggestions = optionalControl && node.XmlTypeName is "AutoCompleteBox" or "MultiSelectComboBox" &&
                context.NativePathQuery is not { SupportsEditor311: false }
                ? new WpfNativeSuggestions(node, scope.Type!) : null;
            List<XamlPropertyAssignment>? rowBehaviors = null, collectionQuery = null, formHandlers = null;
            // Decide ItemsSource ownership before planning direct selection, regardless of XAML order.
            var assignments = node.PropertyAssignments;
            var usesFormHandler = editForm && assignments.Any(a => WpfNativeFormHandlers.UsesHandler(a, context));
            if (directPlanner is not null && assignments.Any(a => a.PropertyName is "SelectedItem" or "SelectedValue" or "SelectedIndex"))
            {
                var items = assignments.FirstOrDefault(a => a.PropertyName == "ItemsSource");
                if (items is not null && items != assignments[0])
                    assignments = assignments.Remove(items).Insert(0, items);
            }
            foreach (var authored in assignments)
            {
                if (isDeclarativeTrigger) continue;
                if (genericType is not null && WpfNativeGenericTypes.IsDirective(authored)) continue;
                var assignment = nativeMarkup.ImplicitProperties?.Resolve(authored, node, scope.Type, context) ?? authored;
                if (assignment.Value.IndexOf(context.ImplicitExtensions ? "Handler" : ":Handler", StringComparison.Ordinal) >= 0 &&
                    WpfNativeFormHandlers.TryCapture(node, assignment, context,
                        (editForm && assignment.PropertyName is "Validator" or "SaveHandler" ||
                         suggestions is not null && assignment.PropertyName == "SuggestAsync") &&
                        !namespaceOnly && resourcePlacement == ResourcePlacement.None, ref formHandlers))
                    continue;
                if (assignment is { PropertyName: "Bind", XmlNamespace.Length: 0 } &&
                    optionalControl && node.XmlTypeName == "Field")
                    WpfCompiledBinding.ValidateFieldPath(assignment, context);
                if (WpfNativeMarkupRewriter.IsColumnList(assignment.XmlNamespace, assignment.PropertyName))
                {
                    selectedColumns = assignment;
                    continue;
                }
                if (WpfDataGridRowType.IsDeclaration(assignment))
                {
                    if (assignment.Condition is not null)
                        context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Conditional tx:DataGrid.RowType declarations are not supported.",
                            context.Document.FilePath, assignment.Line, assignment.Column, true));
                    continue;
                }
                if (WpfNativeResourceKeyClass.IsDeclaration(assignment))
                {
                    if (!ReferenceEquals(node, context.Document.RootObject))
                        context.Diagnostics.Add(new DiagnosticInfo("TX0218", "tx:ResourceKeys.Class belongs on the root ResourceDictionary.",
                            context.Document.FilePath, assignment.Line, assignment.Column, true));
                    continue;
                }
                if (WpfNativeGridShorthand.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) ||
                    WpfNativeStackPanelSpacing.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) ||
                    WpfNativeInlineStateSetters.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName, implicitProperties) ||
                    WpfNativeDeferredLoad.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) ||
                    WpfNativeFocus.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) ||
                    WpfNativeLocalization.IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) ||
                    assignment.PropertyName is (WpfNativeTypeScopeEnricher.DefaultBindModeName or WpfNativeTypeScopeEnricher.DefaultUpdateSourceTriggerName or "Scope.LiveEditing" or "Grid.LiveEditing") &&
                    WpfXmlNamespaces.IsTypedXaml(assignment.XmlNamespace)) continue;
                if (WpfElementSource.IsLabelTarget(assignment.XmlNamespace, assignment.PropertyName))
                {
                    var receiver = WpfSemanticBinder.ResolveMemberReceiverType(node, scope.Type, context);
                    if (nativeMarkup.RewriteLabelTarget(node, receiver, assignment, context, deferredCalls) is { } target)
                        nativeValues.Add((assignment.Line, assignment.Column), target);
                    continue;
                }
                if (assignment.PropertyName == WpfNativeMarkupRewriter.Virtualize &&
                    WpfXmlNamespaces.IsTypedXaml(assignment.XmlNamespace))
                {
                    nativeMarkup.QueueVirtualization(assignment, scope.Type, context);
                    continue;
                }
                if (assignment.PropertyName == WpfNativeMarkupRewriter.InheritContext &&
                    WpfXmlNamespaces.IsTypedXaml(assignment.XmlNamespace))
                {
                    if (nativeMarkup.RewriteMenuContext(node, assignment, scope.Type, context) is { } menuContext)
                        nativeValues.Add((assignment.Line, assignment.Column), menuContext);
                    continue;
                }
                if (WpfNativeMarkupRewriter.IsControlBehavior(assignment.XmlNamespace, assignment.PropertyName))
                {
                    // Indexers and named sources can prove the row type only after ItemsSource has been bound.
                    if (WpfNativeMarkupRewriter.IsCollectionQuery(assignment.PropertyName))
                        (collectionQuery ??= new()).Add(assignment);
                    else if (assignment.PropertyName is "DataGrid.RowDoubleClick" or "ListBox.DoubleClick" or
                        "DataGrid.SelectedItems" or "ListBox.SelectedItems")
                        (rowBehaviors ??= new()).Add(assignment);
                    else
                        RewriteBehavior(assignment, itemsSourceType);
                    continue;
                }
                if (assignment.XmlNamespace.Length == 0 && assignment.Condition is null && !assignment.IsAttached)
                {
                    templates.Record(assignment);
                }
                if (assignment.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace && authored.XmlNamespace.Length == 0)
                    nativeMarkup.RewriteControlsAlias(assignment, context);
                else
                    nativeMarkup.RewritePropertyAttribute(assignment, node.XmlNamespace, context);
                var valueContext = WpfSemanticBinder.ResolvePropertyValueContext(assignment.PropertyName, assignment.XmlNamespace,
                    node.XmlNamespace, scope.Type, context, scope.InheritedContext);
                if (WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
                        node, scope.Type, context, "Value"))
                    valueContext = setterValueContext;
                if (useColumnHint && WpfDataGridRowType.CanUseInferredRowType(assignment.PropertyName,
                        assignment.XmlNamespace, node.XmlNamespace, scope.Type, context))
                {
                    valueContext = valueContext.WithDataType(columnRowType);
                    if (namespaceOnly) valueContext = valueContext.WithCompiledBindings();
                }
                if (assignment.Value.IndexOf(context.ImplicitExtensions ? "Call" : ":Call", StringComparison.Ordinal) >= 0)
                {
                    try
                    {
                        var receiver = WpfSemanticBinder.ResolveMemberReceiverType(node, scope.Type, context);
                        // Commands are bindings. Unlike event handlers, each template instance gets its own target.
                        if (WpfNativeCommandCalls.TryBind(node, receiver, assignment, context,
                                !namespaceOnly && context.CompiledBindingsAllowed && resourcePlacement == ResourcePlacement.None,
                                directInputBinding, itemScope?.Parent, out var command))
                        {
                            if (command is not null) bindings.Add(command);
                            continue;
                        }
                        if (eventCalls.TryBind(node, receiver, assignment, context,
                                !namespaceOnly && !deferredCalls && node.Condition is null, out var handler, out var guard))
                        {
                            if (handler is not null)
                            {
                                nativeValues.Add((assignment.Line, assignment.Column), handler);
                                if (guard is not null)
                                    bindings.Add(new ResolvedPropertyAssignment("IsEnabled", guard, null, null, assignment.Line, assignment.Column));
                            }
                            continue;
                        }
                    }
                    catch (WpfPendingBindingValidationException pending) when (
                        ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                    {
                        attributesEvaluated = false;
                        continue;
                    }
                }
                if (owningViewBindings.TryBind(node, scope.Type, assignment, valueContext,
                        !namespaceOnly && !deferredCalls && assignment.Condition is null, out var owningViewBinding))
                {
                    if (owningViewBinding is not null)
                    {
                        bindings.Add(owningViewBinding);
                        RewriteNativeBindingArguments(valueContext, (assignment.Line, assignment.Column), nativeMarkup);
                    }
                    continue;
                }
                if (assignment.Value.IndexOf(":TemplateBind", StringComparison.Ordinal) >= 0)
                {
                    try
                    {
                        if (WpfNativeTemplateBindings.TryBind(node, scope.Type, assignment, valueContext,
                                activeTemplateParent, out var templateBinding))
                        {
                            if (templateBinding is not null)
                            {
                                bindings.Add(templateBinding);
                                RewriteNativeBindingArguments(valueContext, (assignment.Line, assignment.Column), nativeMarkup);
                            }
                            continue;
                        }
                    }
                    catch (WpfPendingBindingValidationException pending) when (
                        ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                    {
                        attributesEvaluated = false;
                        continue;
                    }
                }
                if (nativeMarkup.TryRewriteTypedResource(node, scope.Type, assignment, valueContext, setterScope, out var resourceValue))
                {
                    if (resourceValue is not null) nativeValues.Add((assignment.Line, assignment.Column), resourceValue);
                    continue;
                }
                if (localization is not null)
                {
                    try
                    {
                        if (localization.TryRewrite(assignment, valueContext, bindings)) continue;
                    }
                    catch (WpfPendingBindingValidationException pending) when (
                        ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                    {
                        attributesEvaluated = false;
                        continue;
                    }
                }
                var count = bindings.Count;
                Action<WpfCompiledBinding.BoundValueType>? captureValueType =
                    itemsSourceCapture is not null && ReferenceEquals(assignment, itemsSourceCapture.Assignment)
                        ? itemsSourceCapture.Record : commandBindings?.For(assignment) ?? suggestions?.Capture(assignment, context);
                if (assignment is { PropertyName: "Content", XmlNamespace.Length: 0, Condition: null, IsAttached: false } &&
                    (node.PropertyAssignments.Any(a => a.PropertyName == "ContentTemplate") ||
                     node.PropertyElements.Any(p => p.PropertyName.EndsWith("ContentTemplate", StringComparison.Ordinal))))
                    captureValueType = value => boundContent = value;
                if (assignment is { PropertyName: "Header", XmlNamespace.Length: 0, Condition: null, IsAttached: false } &&
                    node.PropertyAssignments.Any(a => a.PropertyName == "HeaderTemplate"))
                    captureValueType = value => boundHeader = value;
                if (assignment is { XmlNamespace.Length: 0, Condition: null, IsAttached: false } &&
                    ((propertyGrid && assignment.PropertyName == "SelectedObject") || (editForm && assignment.PropertyName == "Edit")))
                    captureValueType = value => inspectedObject = value;
                // List Members needs the probe and any bindings supplying a downstream type
                // (notably ItemsSource). Unrelated values need no Roslyn validation for this query.
                if (context.NativePathQuery?.ProbeMember is { } probe && captureValueType is null &&
                    assignment.Value.IndexOf(probe, StringComparison.Ordinal) < 0) continue;
                // A form's draft, command and delegates must follow the same owner
                // even when two different DataContexts compare equal.
                var followFormOwner = usesFormHandler &&
                    assignment is { PropertyName: "Edit" or "SaveCommand" or "Validator" or "SaveHandler", XmlNamespace: "" } &&
                    WpfCompiledBinding.IsDirectMarker(assignment.Value, valueContext);
                if (directPlanner is not null && !followFormOwner && captureValueType is null && scope.Type is not null &&
                    setterScope is null && styleScope is null && triggerScope is null)
                {
                    try
                    {
                        if (directPlanner.TryPlan(node, scope.Type, assignment, valueContext, isControlTemplate, deferredCalls))
                            continue;
                    }
                    catch (WpfPendingBindingValidationException pending) when (
                        ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                    {
                        // Collect the rest of this wave, just like BindAttribute.
                        attributesEvaluated = false;
                        continue;
                    }
                }
                var evaluated = BindAttribute(node, scope.Type, assignment, valueContext, bindings, namespaceOnly,
                    setterScope, nativeMarkup, triggerScope, typedResource, captureValueType, gridViewColumnRowType,
                    followFormOwner || nestedList && WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace,
                        node.XmlNamespace, scope.Type, context, "System.Windows.Controls", "ItemsControl", "ItemsSource"));
                attributesEvaluated &= evaluated;
                var location = (assignment.Line, assignment.Column);
                if (evaluated && assignment.PropertyName == "Text" && bindings.Count > count &&
                    context.Diagnostics.Count == firstAttributeDiagnostic)
                    deferredLoad?.CheckPendingEdit(node, assignment, scope.Type, valueContext, nativeMarkup);
                if (evaluated)
                    RewriteNativeBindingArguments(valueContext, location, nativeMarkup);
                if (evaluated && bindings.Count == count)
                {
                    var nativeValue = nativeMarkup.RewriteAssignment(node, scope.Type, assignment, valueContext);
                    if (nativeValue != assignment.Value)
                        nativeValues.Add((assignment.Line, assignment.Column), nativeValue);
                }
            }
            if (attributesEvaluated)
                WpfNativeCommandParameterValidation.Validate(commandBindings, context, firstAttributeDiagnostic, recordMarkupArgument);
            if (attributesEvaluated && suggestions is not null)
            {
                try
                {
                    suggestions.Bind(context, formHandlers?.FirstOrDefault(), bindings, nativeMarkup.IsDesignerPreview);
                }
                catch (WpfPendingBindingValidationException pending) when (
                    ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                {
                    attributesEvaluated = false;
                }
            }
            if (itemsSourceCapture?.ItemType is { } boundItemType)
            {
                itemsSourceType = boundItemType;
                boundScopeTypes[(node.Line, node.Column)] = boundItemType;
            }
            var boundCollection = itemsSourceCapture?.CollectionType ?? collectionType;
            var pagedRows = WpfNativePaging.IsPagedRows(boundCollection);
            if (context.NativePathQuery?.Members is not null)
                WpfBindingMemberCompletion.CollectPagingProperties(node, context, pagedRows);
            if (pagedRows && context.NativePathQuery?.SupportsEditor310 == false) itemsSourceType = null;
            details?.RecordMaster(node, scope.Type, context, itemsSourceType);
            if (attributesEvaluated && propertyGrid)
                WpfCompiledBinding.ValidateEditors(node, context, inspectedObject?.Type as INamedTypeSymbol);
            if (attributesEvaluated && templates.Any)
                nativeMarkup.TypedResources?.ValidateTemplateConsumer(node, scope.Type, context, templates, itemsSourceType,
                    boundContent, boundHeader, columnRowType ?? gridViewColumnRowType);
            var effectiveRowType = WpfDataGridRowType.ResolveEffectiveType(node, scope.Type, context, itemsSourceType);
            if (pagedRows && WpfDataGridRowType.IsStockGrid(scope.Type, context))
                WpfNativePaging.ValidateGrid(node, scope.Type, itemsSourceType, effectiveRowType, context);
            else if (node.XmlTypeName == "DataGrid" && itemsSourceType is not null &&
                boundCollection is IArrayTypeSymbol or INamedTypeSymbol { TypeKind: TypeKind.Class } &&
                WpfDataGridRowType.IsStockGrid(scope.Type, context))
                WpfNativePaging.ValidateLocalSource(node, context);
            if (node is { XmlNamespace: WpfXmlNamespaces.Presentation, XmlTypeName: "DataGrid" } &&
                scope.Type is { ContainingAssembly.Name: "PresentationFramework" } gridType)
                nativeMarkup.ValidateGuardSelection(node, gridType, effectiveRowType, context);
            var columnQueries = nativeMarkup.ReadColumnQueries(node, scope.Type, context,
                collectionQuery?.FirstOrDefault(option => option.PropertyName == "DataGrid.FilterHeaders"));
            if (collectionQuery is not null || columnQueries is not null)
            {
                try
                {
                    nativeMarkup.RewriteCollectionQuery(node, collectionQuery ?? new(), columnQueries, scope.Type, context, bindings,
                        itemsSourceType, boundCollection);
                }
                catch (WpfPendingBindingValidationException pending) when (
                    ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                {
                    attributesEvaluated = false;
                }
            }
            if (rowBehaviors is not null)
                foreach (var behavior in rowBehaviors)
                    RewriteBehavior(behavior, effectiveRowType ?? itemsSourceType);
            if (selectedColumns is not null)
                nativeMarkup.QueueColumnList(node, scope.Type, selectedColumns, effectiveRowType, context, bindings, pagedRows);
            nativeMarkup.RewriteKey(node, context, nativeValues);
            foreach (var argument in node.ConstructorArguments)
                Visit(argument, context, deferredCallScope: true);
            var implicitSetterScope = ownStyleScope is not null && scope.Type is not null &&
                TypeMemberFinder.FindContentPropertyName(scope.Type) == "Setters" && WpfNativeStyleScope.IsStyleProperty(
                    "Setters", string.Empty, node, scope.Type, context, "Setters") ? ownStyleScope : null;
            // The sole unkeyed dictionary value of Resources is the resource owner.
            // A keyed dictionary stored as an entry does not open a second resource scope.
            var isElementResourcesDictionary = resourcePlacement == ResourcePlacement.SingleElementResourcesValue && node.Key is null &&
                WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", context.Compilation, out var dictionaryType) &&
                dictionaryType is not null && SymbolEqualityComparer.Default.Equals(scope.Type, dictionaryType);
            var childResourcePlacement = isElementResourcesDictionary || namespaceOnly && ReferenceEquals(node, context.Document.RootObject)
                ? ResourcePlacement.DictionaryEntry : ResourcePlacement.None;
            var collectionChildren = collection.ForChildren(scope.Type, context);
            var childTemplate = new ItemTemplateScope(null, nestedList ? null : itemScope);
            // WPF creates a fresh ControlTemplate visual body for each control.
            // Its bindings still need a source contract at the template or inside it.
            var childContext = isControlTemplate
                ? context.WithCompiledBindings() : context;
            // Form.Edit supplies the data context of the content only. An ordinary
            // Binding has no statically known model, so never guess the parent VM.
            if (editForm)
            {
                childContext = context.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
                if (inspectedObject is { } draft &&
                    WpfValidationTargetTypes.TryMap(draft.Type, draft.Compilation, context.Compilation, out var mappedDraft) &&
                    mappedDraft is INamedTypeSymbol { SpecialType: not SpecialType.System_Object } model)
                {
                    boundScopeTypes[(node.Line, node.Column)] = model;
                    childContext = context.WithDataType(model);
                }
                // The order of Edit and the method attributes is irrelevant. Only the draft
                // argument comes from Edit. The method receiver is the form's own DataContext.
                if (attributesEvaluated && formHandlers is not null)
                {
                    foreach (var handler in formHandlers)
                    {
                        try
                        {
                            if (WpfNativeFormHandlers.Bind(handler, scope.Type!, context, childContext.DataType) is { } binding)
                                bindings.Add(binding);
                        }
                        catch (WpfPendingBindingValidationException pending) when (
                            ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
                        {
                            attributesEvaluated = false;
                        }
                    }
                }
            }
            var visualBodyParent = isControlTemplate
                ? WpfNativeTemplateBindings.ResolveParent(node, scope.Type, context) : activeTemplateParent;
            if (isControlTemplate && visualBodyParent is not null && node.Condition is null && context.NativePathQuery is null)
            {
                parts = WpfNativeTemplateParts.Create(visualBodyParent);
                WpfNativeVisualStates.Validate(node, visualBodyParent, nativeMarkup, context);
            }
            else if (deferredScope)
                parts = null;
            else
                parts?.Observe(node, scope.Type, context);
            var directGridViewChildRow = gridViewRowType is not null && WpfNativeGridViewRowType.HasDirectColumns(node, scope.Type, context)
                ? gridViewRowType : null;
            if (isDataTemplate && compiledTemplates is not null &&
                compiledTemplates.TryCollect(node, scope.Type, context))
                return;
            foreach (var child in node.ChildObjects)
            {
                if (nativeMarkup.IsCompactColumn(child, childContext))
                {
                    nativeMarkup.QueueCompactColumn(node, scope.Type, child, null, effectiveRowType, context, bindings, pagedRows);
                    continue;
                }
                Visit(child, childContext, setterScope: implicitSetterScope, styleScope: styleScope,
                    resourcePlacement: childResourcePlacement, collection: collectionChildren,
                    itemTemplateScope: childTemplate, gridViewRowType: directGridViewChildRow,
                    deferredCallScope: deferredCalls, templateParentType: visualBodyParent, parts: parts,
                    inDataTemplate: childInDataTemplate);
            }
            foreach (var property in node.PropertyElements)
            {
                if (details?.Defer(property, context, deferredCalls) == true) continue;
                if (WpfNativeMarkupRewriter.IsColumnList(property.XmlNamespace, property.PropertyName))
                {
                    context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Use tx:DataGrid.Columns as an attribute.",
                        context.Document.FilePath, property.Line, property.Column, true));
                    continue;
                }
                if (genericType is null || property.XmlNamespace != node.XmlNamespace ||
                    !property.PropertyName.StartsWith(node.XmlTypeName + ".", StringComparison.Ordinal))
                    nativeMarkup.RewritePropertyElement(property, node.XmlNamespace, context.WithXmlNamespaces(property.XmlNamespaces));
                if (property.Condition is not null)
                    context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                        "Conditional property elements are not yet supported by native preparation.",
                        context.Document.FilePath, property.Line, property.Column, true));
                var valueContext = WpfSemanticBinder.ResolvePropertyValueContext(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, scope.Type, context.WithXmlNamespaces(property.XmlNamespaces),
                    scope.InheritedContext.WithXmlNamespaces(property.XmlNamespaces));
                if (editForm && property.PropertyName is "Children" or "Form.Children")
                    valueContext = childContext.WithXmlNamespaces(property.XmlNamespaces);
                var nestedStyleScope = styleScope;
                if (WpfNativeStyleScope.IsSetterProperty(property.PropertyName, property.XmlNamespace,
                        node, scope.Type, valueContext, "Value"))
                {
                    valueContext = setterValueContext.WithXmlNamespaces(property.XmlNamespaces);
                    nestedStyleScope = null;
                }
                var isElementResources = WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, scope.Type, valueContext);
                var isTemplateResources = WpfNativeDictionaryTypeScopes.IsTemplateResources(property.PropertyName,
                    property.XmlNamespace, node.XmlNamespace, scope.Type, valueContext);
                if (isTemplateResources)
                    valueContext = valueContext.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
                if (isElementResources || isTemplateResources ||
                    WpfNativeStyleScope.IsStyleProperty(property.PropertyName, property.XmlNamespace,
                        node, scope.Type, valueContext, "Resources"))
                {
                    valueContext = valueContext.WithoutCompiledBindings().WithoutElementNames();
                    nestedStyleScope = null;
                }
                var directSetterScope = ownStyleScope is not null && WpfNativeStyleScope.IsStyleProperty(
                    property.PropertyName, property.XmlNamespace, node, scope.Type, valueContext, "Setters") ? ownStyleScope : null;
                var isInlineStyleProperty = WpfNativeMarkupRewriter.IsInlineStyleProperty(
                    property.PropertyName, property.XmlNamespace, node.XmlNamespace, scope.Type, valueContext);
                var isInlineStyle = valueContext.NativeElementNamesAllowed && isInlineStyleProperty;
                var isInlineTemplateStyle = !namespaceOnly && (childInDataTemplate || context.SnapshotSource && !deferredCalls) && isInlineStyleProperty &&
                    !isElementResources && !isTemplateResources;
                var directColumnHint = effectiveRowType is not null && WpfDataGridRowType.IsColumnsProperty(
                    property, node.XmlNamespace, scope.Type, valueContext) ? effectiveRowType : null;
                var directGridViewRowType = itemsSourceType is not null &&
                    WpfNativeGridViewRowType.IsInlineView(property, node, scope.Type, valueContext) ? itemsSourceType
                    : gridViewRowType is not null && WpfNativeGridViewRowType.IsColumnsProperty(property, node, scope.Type, valueContext)
                        ? gridViewRowType : null;
                var propertyTemplate = ResolveItemTemplate(property, valueContext,
                    isElementResources || isTemplateResources ? null : childTemplate.Commands);
                TriggerBindingScope? directTriggerScope = null;
                if (ownStyleScope is not null && WpfNativeStyleScope.IsStyleProperty(
                        property.PropertyName, property.XmlNamespace, node, scope.Type, valueContext, "Triggers"))
                    directTriggerScope = new TriggerBindingScope("DataTrigger",
                        ownStyleScope.HasOwnSourceContract || inlineTemplateStyle ? valueContext.DataType : null);
                else if (WpfNativeMarkupRewriter.IsCanonicalProperty(property.PropertyName, property.XmlNamespace,
                             node.XmlNamespace, scope.Type, valueContext, "System.Windows", "DataTemplate", "Triggers"))
                {
                    directTriggerScope = new TriggerBindingScope("DataTrigger", valueContext.DataType);
                    if (isDataTemplate)
                        directDataTriggers?.TryCollectTemplate(node, property, valueContext);
                }
                else if (WpfNativeMarkupRewriter.IsCanonicalProperty(property.PropertyName, property.XmlNamespace,
                             node.XmlNamespace, scope.Type, valueContext, "System.Windows.Controls", "ControlTemplate", "Triggers"))
                    directTriggerScope = new TriggerBindingScope("DataTrigger",
                        !string.IsNullOrWhiteSpace(node.DataType) ? valueContext.DataType : null);
                else if (triggerScope is { BindingOwner: "DataTrigger" } owningTrigger && WpfNativeStyleScope.IsTriggerProperty(
                             property.PropertyName, property.XmlNamespace, node, scope.Type, valueContext, "MultiDataTrigger", "Conditions"))
                {
                    directTriggerScope = owningTrigger with { BindingOwner = "Condition" };
                    // The trigger owner supplies the default source past the condition container.
                    valueContext = valueContext.WithDataType(owningTrigger.SourceType);
                }
                var valueResourcePlacement = ResourcePlacement.None;
                if (isElementResources && !namespaceOnly)
                    valueResourcePlacement = property.ObjectValues.Length == 1
                        ? ResourcePlacement.SingleElementResourcesValue : ResourcePlacement.DictionaryEntry;
                var propertyCollection = collectionChildren.ForProperty(node, scope.Type, property, ref valueContext,
                    triggerScope, useColumnHint ? columnRowType : context.DataType, namespaceOnly);
                var propertyTemplateParent = activeTemplateParent is not null && !isElementResources && !isTemplateResources &&
                    WpfNativeTemplateBindings.IsContentProperty(node, scope.Type, property, valueContext)
                    ? activeTemplateParent : null;
                var inputBindings = !namespaceOnly && !deferredCalls &&
                    WpfNativeCommandCalls.IsCollection(node, scope.Type, property, context.WithXmlNamespaces(property.XmlNamespaces));
                if (inputBindings)
                    valueContext = valueContext.WithDataType(context.DataType, context.MissingTypeReason);
                if (directDataTriggers is not null && styleScope is null && triggerScope is null && !isControlTemplate &&
                    isInlineTemplateStyle)
                    directDataTriggers.TryCollect(node, scope.Type, property, context);
                if (context.NativePathQuery is null && directDataTriggers?.IsClaimedTriggers(property) == true)
                    continue;
                var propertyInDataTemplate = childInDataTemplate && !isElementResources && !isTemplateResources &&
                    !isInlineStyleProperty &&
                    !WpfNativeStyleScope.IsStyleProperty(property.PropertyName, property.XmlNamespace, node, scope.Type, valueContext, "Resources");
                foreach (var value in property.ObjectValues)
                {
                    if (nativeMarkup.IsCompactColumn(value, valueContext))
                    {
                        nativeMarkup.QueueCompactColumn(node, scope.Type, value, property, effectiveRowType, context, bindings, pagedRows);
                        continue;
                    }
                    Visit(value, valueContext, setterScope: directSetterScope, styleScope: nestedStyleScope,
                        inlineStyle: isInlineStyle, columnRowType: directColumnHint, triggerScope: directTriggerScope,
                        resourcePlacement: valueResourcePlacement, collection: propertyCollection, itemTemplateScope: propertyTemplate,
                        gridViewRowType: directGridViewRowType,
                        deferredCallScope: deferredCalls || isElementResources || isTemplateResources || directSetterScope is not null,
                        templateParentType: propertyTemplateParent, directInputBinding: inputBindings,
                        parts: isElementResources || isTemplateResources || directTriggerScope is not null ? null : parts,
                        inDataTemplate: propertyInDataTemplate, inlineTemplateStyle: isInlineTemplateStyle);
                }
            }
            if (isControlTemplate) parts?.Complete(node, context);

            ItemTemplateScope ResolveItemTemplate(XamlPropertyElement property, BindingContext valueContext,
                WpfNativeCommandCalls.ItemScope? commands)
            {
                if (property.PropertyName.EndsWith("ItemTemplate", StringComparison.Ordinal) &&
                    WpfNativeItemsSourceType.IsInlineItemTemplate(property, node, scope.Type, valueContext, nativeMarkup.TypedResources))
                {
                    // An explicit DataType can supply the row even when ItemsSource inference fails.
                    commands = scope.Type is not null &&
                        !WpfNativeItemsSourceType.HasHierarchicalContainers(scope.Type, context) &&
                        WpfNativeTemplateSourceType.IsDirectStockTemplateValue(property, valueContext)
                        ? new WpfNativeCommandCalls.ItemScope(property.ObjectValues[0],
                            context.DataType is { IsReferenceType: true } parent ? parent : null) : null;
                    return new(itemsSourceType, commands);
                }

                if (property.PropertyName.EndsWith("ContentTemplate", StringComparison.Ordinal) &&
                    boundContent is { } contentResult &&
                    WpfValidationTargetTypes.TryMap(contentResult.Type, contentResult.Compilation, context.Compilation, out var mappedContent) &&
                    mappedContent is INamedTypeSymbol { SpecialType: not SpecialType.System_Object } contentNamed)
                {
                    return new(contentNamed, commands);
                }

                var row = WpfDataGridRowType.InferInlineRowDetailsTemplate(property, node, scope.Type, valueContext, effectiveRowType) ??
                    WpfDataGridRowType.InferInlineCellTemplate(property, node, scope.Type, valueContext, columnRowType) ??
                    WpfNativeGridViewRowType.InferInlineCellTemplate(property, node, scope.Type, valueContext, gridViewColumnRowType);
                return new(row, commands);
            }
        }
    }

    private static BindingCollectionTarget? ResolveDirectBindingCollectionTarget(XamlObjectNode node, INamedTypeSymbol? targetType,
        XamlPropertyElement property, BindingContext context, bool namespaceOnly)
    {
        if (property.ObjectValues.Length != 1) return null;
        var collection = property.ObjectValues[0];
        if (collection.XmlTypeName is not ("MultiBinding" or "PriorityBinding") ||
            namespaceOnly && (!context.CompiledBindingsAllowed || context.DataType is null))
            return null;

        if (targetType is null ||
            context.Compilation.GetTypeByMetadataName("System.Windows.DependencyObject") is not { } dependencyObject ||
            !TypeMemberFinder.IsSameOrDerivedFrom(targetType, dependencyObject) ||
            !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(property.PropertyName, out var ownerToken, out _) ||
            TypeResolver.ResolveTypeSymbol(property.XmlNamespace, ownerToken, ImmutableArray<string>.Empty, context) is not { } authoredOwner ||
            !TryResolveTarget(node, targetType, property.PropertyName, property.XmlNamespace, context,
                out _, out var propertyName, out _, out var attached, out var lookupType) ||
            !SymbolEqualityComparer.Default.Equals(authoredOwner, lookupType) ||
            !WpfCompiledBinding.HasWritableDependencyProperty(authoredOwner, propertyName, attached, context))
            return null;

        // WPF applies each immediate child to the direct dependency property, including
        // children whose contributions go through a parent IMultiValueConverter.
        var literalTarget = WpfBindingLiteral.ResolveTargetType(authoredOwner, propertyName, context);
        // An x:Class root or a factory can provide another receiver with different metadata.
        var stockTargetWrites = !attached && node is { Condition: null, FactoryMethod: null } &&
            (!context.Document.IsClassBacked || !ReferenceEquals(node, context.Document.RootObject)) &&
            WpfCompiledBinding.IsStockEditableTarget(targetType, propertyName, context.Compilation);
        return new BindingCollectionTarget(DeferredSourceType: null, AllowTwoWay: true, DeferredLiteralTarget: literalTarget,
            DefaultChildWritesSource: stockTargetWrites && UsesCollectionDefaultWriter(collection, context));
    }

    private static bool UsesCollectionDefaultWriter(XamlObjectNode collection,
        BindingContext context)
    {
        if (collection is not { Condition: null, FactoryMethod: null } || !collection.ConstructorArguments.IsDefaultOrEmpty)
            return false;
        if (collection.XmlTypeName == "PriorityBinding") return true;

        // Visit forwards this scope only for a canonical WPF binding collection.
        // Let WPF interpret object-form, conditional, or markup-extension mode values.
        if (collection.PropertyElements.Any(property => XamlPropertyTokenSemantics.IsPropertyElementName(property.PropertyName, "Mode")))
            return false;
        var modes = collection.PropertyAssignments
            .Where(assignment => XamlPropertyTokenSemantics.IsPropertyElementName(assignment.PropertyName, "Mode")).Take(2).ToArray();
        if (modes.Length == 0) return true;
        if (modes.Length != 1 || modes[0] is not { Condition: null } mode ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Data", "MultiBinding", context.Compilation, out var multiBinding) ||
            multiBinding is null ||
            !WpfNativeMarkupRewriter.IsCanonicalProperty(mode.PropertyName, mode.XmlNamespace, collection.XmlNamespace,
                multiBinding, context.WithXmlNamespaces(collection.XmlNamespaces), "System.Windows.Data", "MultiBinding", "Mode",
                respectExplicitOwner: true))
            return false;

        var modeType = TypeMemberFinder.FindProperty(multiBinding, "Mode")?.Type as INamedTypeSymbol;
        return WpfBindingEnumLiteral.GetDefinedInt32Member(mode.Value, modeType) switch
        {
            "Default" or "TwoWay" or "OneWayToSource" => true,
            _ => false
        };
    }

    private static void RewriteNativeBindingArguments(BindingContext context, (int Line, int Column) location,
        WpfNativeMarkupRewriter nativeMarkup)
    {
        if (context.NativeBindingArguments is { } nativeArguments &&
            nativeArguments.TryGetValue(location, out var arguments))
            nativeArguments[location] = arguments.Select(argument => (argument.Name,
                nativeMarkup.Rewrite(argument.Value, context, location.Line, location.Column))).ToImmutableArray();
    }

    private static void BindBindingCollectionChild(XamlObjectNode node, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, string collectionOwner,
        WpfNativeMarkupRewriter nativeMarkup, bool allowTwoWay, bool retainClipboardWriter, ITypeSymbol? deferredLiteralTarget,
        bool defaultChildWritesSource)
    {
        var path = node.PropertyAssignments.FirstOrDefault(assignment => assignment.PropertyName == "Path");
        if (path is null || node.Condition is not null || !string.IsNullOrWhiteSpace(node.TextContent) ||
            !node.PropertyElements.IsDefaultOrEmpty || !node.ChildObjects.IsDefaultOrEmpty ||
            !node.ConstructorArguments.IsDefaultOrEmpty || node.PropertyAssignments.Any(assignment =>
                assignment.XmlNamespace.Length != 0 || assignment.Condition is not null ||
                !IsCompiledBindingObjectAttribute(assignment.PropertyName)))
        {
            WpfCompiledBinding.Report(context, node.Line, node.Column,
                CompiledBindingObjectShape);
            return;
        }

        if (collectionOwner == "MultiBinding")
        {
            foreach (var option in node.PropertyAssignments)
            {
                var message = option.PropertyName switch
                {
                    "Delay" or "Debounce" => "Set Delay on the parent MultiBinding.",
                    "UpdateSourceTrigger" when XamlQuotedValueSemantics.TrimAndUnquote(option.Value) is "LostFocus" or "Explicit"
                        => "MultiBinding children accept only Default or PropertyChanged for UpdateSourceTrigger. Set LostFocus or Explicit on the parent MultiBinding.",
                    _ => null
                };
                if (message is null)
                    continue;

                WpfCompiledBinding.Report(context, option.Line, option.Column, message);
                return;
            }
        }

        try
        {
            WpfCompiledBinding.BindNativeCollectionChild(path, node.PropertyAssignments, context, allowTwoWay,
                retainClipboardWriter, deferredLiteralTarget, defaultChildWritesSource, out var expression, out var bindingKind);
            RewriteNativeBindingArguments(context, (path.Line, path.Column), nativeMarkup);
            bindings.Add(new ResolvedPropertyAssignment("Bindings", expression, null, null, path.Line, path.Column,
                FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: bindingKind)));
        }
        catch (WpfPendingBindingValidationException pending) when (
            ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
        {
            // Discovery records the query and emits no binding or native rewrite.
        }
    }

    private static bool BindAttribute(XamlObjectNode node, INamedTypeSymbol? objectType,
        XamlPropertyAssignment assignment, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool namespaceOnly, WpfNativeStyleScope? setterScope,
        WpfNativeMarkupRewriter nativeMarkup, TriggerBindingScope? triggerScope, bool typedResource,
        Action<WpfCompiledBinding.BoundValueType>? captureValueType, INamedTypeSymbol? gridViewColumnRowType,
        bool followDataContext)
    {
        try
        {
            BindAttributeCore(node, objectType, assignment, context, bindings, namespaceOnly, setterScope, nativeMarkup,
                triggerScope, typedResource, captureValueType, gridViewColumnRowType, followDataContext);
            return true;
        }
        catch (WpfPendingBindingValidationException pending) when (
            ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
        {
            // Discovery records the query and emits no binding or native rewrite.
            return false;
        }
    }

    private static void BindAttributeCore(XamlObjectNode node, INamedTypeSymbol? objectType,
        XamlPropertyAssignment assignment, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool namespaceOnly, WpfNativeStyleScope? setterScope,
        WpfNativeMarkupRewriter nativeMarkup, TriggerBindingScope? triggerScope, bool typedResource,
        Action<WpfCompiledBinding.BoundValueType>? captureValueType, INamedTypeSymbol? gridViewColumnRowType,
        bool followDataContext)
    {
        if (assignment.Condition is not null)
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Conditional compiled attributes are not yet supported by native preparation.",
                context.Document.FilePath, assignment.Line, assignment.Column, true));
            return;
        }
        if (MarkupExtensionResolver.TryParseCsPrefixExpression(assignment.Value, out _) &&
            !WpfExpressionOptions.IsMarker(assignment.Value, context) &&
            !IsNativeMarkupExtension(assignment.Value, context))
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                "Legacy cs:/csharp: values are not yet lowered by native binding preparation; use a typed expression.",
                context.Document.FilePath, assignment.Line, assignment.Column, true));
            return;
        }
        var hasMarker = WpfCompiledBinding.ContainsMarker(assignment.Value, context);
        var hasExplicitExpression = WpfExpressionOptions.ContainsMarker(assignment.Value, context);
        var isExpression = WpfExpressionBinding.IsCandidate(assignment, context);
        if (!hasMarker && !isExpression && !hasExplicitExpression) return;
        // A classless Style declares the context of its eventual styled element.
        // Reopen only this direct value attribute; descendants and resources
        // must not inherit permission to emit compiler bindings.
        if (namespaceOnly && setterScope is not null &&
            WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
                node, objectType, context, "Value"))
            context = context.WithCompiledBindings();
        var triggerBindingScope = triggerScope is { } trigger && WpfNativeStyleScope.IsTriggerProperty(
            assignment.PropertyName, assignment.XmlNamespace, node, objectType, context, trigger.BindingOwner, "Binding")
            ? triggerScope : null;
        if (triggerBindingScope is { SourceType: not null })
            context = context.WithCompiledBindings();
        var isResourceRead = typedResource && hasMarker && WpfCompiledBinding.IsDirectMarker(assignment.Value, context) &&
            (WpfNativeDictionaryTypeScopes.IsNonSharedFreezable(node, objectType, context) ||
             IsSharedCollectionViewSourceBinding(node, objectType, assignment, context));
        if (namespaceOnly && !context.CompiledBindingsAllowed && !isResourceRead)
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                "Classless dictionaries support bindings/expressions in typed DataTemplate or ControlTemplate bodies and direct typed Style setters, typed reads/expressions in direct data trigger bindings of a typed Style, DataTemplate or ControlTemplate, and direct typed reads on non-shared Freezable or shared CollectionViewSource resources; use Binding in other scopes.",
                context.Document.FilePath, assignment.Line, assignment.Column, true));
            return;
        }
        if (hasExplicitExpression && !WpfExpressionOptions.IsMarker(assignment.Value, context))
        {
            WpfExpressionBinding.Report(context, assignment.Line, assignment.Column,
                "Use the expression directly on a supported property, not inside another value or binding option.");
            return;
        }
        if (!TryResolveTarget(node, objectType, assignment.PropertyName, assignment.XmlNamespace, context, out var owner, out var propertyName,
                out var propertyType, out var attached, out var lookupType))
        {
            context.AddUnknownPropertyDiagnostic(assignment.PropertyName,
                objectType?.ToDisplayString() ?? node.XmlTypeName, assignment.Line, assignment.Column);
            return;
        }
        if (hasMarker && !attached &&
            WpfCompiledBinding.TryBindNativeDeferredRead(assignment, node, owner!, propertyName, propertyType!, lookupType,
                context, gridViewColumnRowType, out var deferredRead))
        {
            AddBindingValue(deferredRead, WpfCompiledBinding.BindingKind);
            return;
        }
        if (triggerBindingScope is { } admittedTrigger)
        {
            var bindingMember = owner!.Name + ".Binding";
            if (admittedTrigger.SourceType is null)
            {
                if (hasMarker)
                    WpfCompiledBinding.Report(context, assignment.Line, assignment.Column,
                        "A compiled data trigger read requires a resolvable x:DataType on its owning Style or template.");
                else
                    WpfExpressionBinding.Report(context, assignment.Line, assignment.Column,
                        "A data trigger expression requires a resolvable x:DataType on its owning Style or template.");
                return;
            }
            string triggerBinding;
            if (hasMarker)
            {
                if (!WpfCompiledBinding.TryBindNativeTrigger(assignment, owner,
                        context.WithCompiledBindings(), out triggerBinding))
                {
                    WpfCompiledBinding.Report(context, assignment.Line, assignment.Column,
                        "Use the marker directly on " + bindingMember + ".");
                    return;
                }
            }
            // BindingBase is the transport, not the expression result type.
            // WPF evaluates this untargeted binding against an object-valued slot
            // and owns comparison/conversion against the trigger or condition Value.
            else if (!WpfExpressionBinding.TryBind(assignment,
                         context.Compilation.GetSpecialType(SpecialType.System_Object),
                         context.WithCompiledBindings(), out triggerBinding))
            {
                WpfExpressionBinding.Report(context, assignment.Line, assignment.Column,
                    "Use an observed expression directly on " + bindingMember + ".");
                return;
            }
            // Retain the native trigger and comparison Value. WPF creates the
            // per-target binding expression and owns setter/action precedence.
            AddBindingValue(triggerBinding, hasMarker ? WpfCompiledBinding.BindingKind : null);
            return;
        }
        if (hasMarker && WpfCompiledBinding.TryBindNativeColumn(assignment, node, objectType,
                namespaceOnly ? context : context.WithCompiledBindings(),
                out var columnBinding, out var columnSortPath, out var columnBindingKind))
        {
            // WPF stores BindingBase on the column and applies it to each cell.
            // Preserve its inferred plain sort path before typed descriptors replace Binding.Path.
            nativeMarkup.QueueColumnSortPath(node, objectType, assignment, context, columnSortPath);
            AddBindingValue(columnBinding, columnBindingKind);
            return;
        }
        ResolvedFrameworkPropertyPayload? targetPayload = null;
        ITypeSymbol? effectivePropertyType = null;
        if (!attached)
        {
            WpfSemanticBinder.TryResolveInstanceDependencyPropertyTarget(propertyName, objectType, lookupType, context,
                out targetPayload, out effectivePropertyType, out _, out var reason, allowCollectionValueType: true);
            if (reason is not null)
            {
                // Native WPF owns target assignment. Retain the existing wrapper-based
                // validation when an effective registered type cannot be proven.
                targetPayload = null;
                effectivePropertyType = null;
            }
        }
        if (hasMarker && setterScope is not null && WpfNativeStyleScope.IsSetterProperty(
                assignment.PropertyName, assignment.XmlNamespace, node, objectType, context, "Value"))
        {
            if (WpfCompiledBinding.HasExplicitSource(assignment.Value, context))
            {
                WpfCompiledBinding.Report(context, assignment.Line, assignment.Column,
                    "Use Binding for explicit sources in Style Setter.Value.");
                return;
            }
            if (!setterScope.TryResolveBindingTarget(node, objectType, assignment, context,
                    out var styledOwner, out var styledProperty, out var styledReceiver, out var styledAttached)) return;
            if (!WpfCompiledBinding.TryBind(assignment, styledOwner!, styledProperty, styledAttached, styledReceiver,
                    context.WithCompiledBindings(), out var binding, out _))
            {
                WpfCompiledBinding.Report(context, assignment.Line, assignment.Column,
                    "Use the marker directly on a supported Style Setter.Value, not inside another value or binding option.");
                return;
            }
            // The actual styled DP is validated above. WPF still receives this
            // BindingBase through the original Setter.Value and owns its lifetime.
            AddBindingValue(binding, WpfCompiledBinding.BindingKind);
            return;
        }
        ITypeSymbol? expressionTargetType = null;
        ITypeSymbol? registeredStyleTargetType = null;
        if (!hasMarker && setterScope is not null && WpfNativeStyleScope.IsSetterProperty(
                assignment.PropertyName, assignment.XmlNamespace, node, objectType, context, "Value") &&
            !setterScope.TryResolveValueType(node, objectType, assignment, context, out expressionTargetType,
                out registeredStyleTargetType)) return;
        var count = bindings.Count;
        var bindingTargetType = hasMarker ? WpfSemanticBinder.ResolveMemberReceiverType(node, objectType, context) : objectType;
        if (!WpfSemanticBinder.TryBindExpressionAssignment(assignment, propertyName, propertyType!, owner!,
                bindingTargetType, isResourceRead ? context.WithCompiledBindings() : context, bindings, attached,
                expressionTargetType, targetPayload, effectivePropertyType, allowNativeWrites: !isResourceRead,
                registeredStyleTargetType: registeredStyleTargetType, captureValueType: captureValueType,
                followDataContext: followDataContext))
        {
            if (hasMarker)
                WpfCompiledBinding.Report(context, assignment.Line, assignment.Column,
                    "Use the marker directly on a supported dependency property, not inside another value or binding option.");
            else
                context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                    "This expression cannot be lowered to an observed native binding; no compiler syntax was emitted.",
                    context.Document.FilePath, assignment.Line, assignment.Column, true));
        }
        if (bindings.Count != count && !hasMarker)
        {
            var isSetterValue = (!namespaceOnly || setterScope is not null) && owner!.ToDisplayString() == "System.Windows.Setter" && propertyName == "Value";
            var dependencyObject = context.Compilation.GetTypeByMetadataName("System.Windows.DependencyObject");
            var bindingOwner = targetPayload?.PropertyOwnerTypeName is { } boundOwner
                ? context.Compilation.GetTypeByMetadataName(boundOwner.Replace("global::", string.Empty)) ?? owner! : owner!;
            if (!isSetterValue && (dependencyObject is null || objectType is null ||
                !TypeMemberFinder.IsSameOrDerivedFrom(objectType, dependencyObject) ||
                !WpfCompiledBinding.HasWritableDependencyProperty(bindingOwner, propertyName, attached, context)))
                context.Diagnostics.Add(new DiagnosticInfo("TX0201",
                    "Reactive expressions require a writable dependency property or a native Setter.Value binding sink.",
                    context.Document.FilePath, assignment.Line, assignment.Column, true));
        }

        void AddBindingValue(string expression, string? bindingKind)
        {
            var ownerType = owner!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            bindings.Add(new ResolvedPropertyAssignment(
                PropertyName: propertyName, ValueExpression: expression,
                ClrPropertyOwnerTypeName: ownerType,
                ClrPropertyTypeName: propertyType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                Line: assignment.Line, Column: assignment.Column, Condition: assignment.Condition,
                ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF",
                    PropertyOwnerTypeName: ownerType, PropertyFieldName: null, BindingKind: bindingKind)));
        }
    }

    private static bool IsSharedCollectionViewSourceBinding(XamlObjectNode node, INamedTypeSymbol? objectType,
        XamlPropertyAssignment assignment, BindingContext context)
    {
        var member = XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(assignment.PropertyName, out _, out var qualifiedMember)
            ? qualifiedMember : assignment.PropertyName;
        return member is ("Source" or "IsLiveSortingRequested" or "IsLiveGroupingRequested" or "IsLiveFilteringRequested") &&
            WpfNativeDictionaryTypeScopes.IsSharedCollectionViewSource(node, objectType, context) &&
            WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace,
                objectType, context, "System.Windows.Data", "CollectionViewSource", member);
    }

    private static bool IsNativeMarkupExtension(string value, BindingContext context)
    {
        var parser = new MarkupExpressionParser();
        return parser.TryParseMarkupExtension(value, out var markup) &&
            (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Unknown ||
             WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context).Found);
    }

    internal static bool TryResolveTarget(XamlObjectNode node, INamedTypeSymbol? objectType,
        string authoredProperty, string propertyXmlNamespace, BindingContext context, out INamedTypeSymbol? owner,
        out string propertyName, out ITypeSymbol? propertyType, out bool attached, out INamedTypeSymbol? lookupType)
    {
        owner = objectType;
        lookupType = objectType;
        propertyName = authoredProperty;
        propertyType = null;
        attached = false;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(authoredProperty, out var ownerToken, out var member))
        {
            owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, node.XmlNamespace, context);
            propertyName = member;
            if (owner is null) return false;
            lookupType = owner;
            var conversion = objectType is null ? default : context.Compilation.ClassifyCommonConversion(objectType, owner);
            var instance = conversion.IsIdentity || conversion.IsImplicit && conversion.IsReference
                ? TypeMemberFinder.FindProperty(owner, member) : null;
            if (instance is { IsStatic: false })
            {
                owner = instance.ContainingType;
                propertyType = instance.Type;
                return true;
            }
            attached = true;
            propertyType = TypeResolver.ResolveAttachedPropertyType(owner, member, context);
            return propertyType is not null;
        }
        var property = TypeMemberFinder.FindProperty(objectType, propertyName);
        if (property is { IsStatic: false })
        {
            owner = property.ContainingType;
            propertyType = property.Type;
            return true;
        }
        if (owner is null) return false;
        attached = true;
        propertyType = TypeResolver.ResolveAttachedPropertyType(owner, propertyName, context);
        return propertyType is not null;
    }

    private static (int Line, int Column) Location(XAttribute attribute)
    {
        if (attribute.Annotation<WpfNativeControlFlow.SyntheticLocation>() is { } synthetic)
            return (synthetic.Line, synthetic.Column);
        var info = (IXmlLineInfo)attribute;
        return (info.HasLineInfo() ? info.LineNumber : 1, info.HasLineInfo() ? info.LinePosition : 1);
    }

    internal static string FindUnusedPrefix(XElement root, IEnumerable<string> globals)
    {
        var used = new HashSet<string>(globals, StringComparer.Ordinal);
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
            used.Add(attribute.Name.LocalName == "xmlns" ? string.Empty : attribute.Name.LocalName);
        var prefix = "__wxsg";
        for (var suffix = 1; used.Contains(prefix); suffix++) prefix = "__wxsg" + suffix;
        return prefix;
    }

    internal static string Identity(XamlDocumentModel document)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
            document.TargetPath.Replace('\\', '/') + "|" + document.ClassFullName))).Replace("-", "").Substring(0, 24);
    }

    private static bool HasErrors(ImmutableArray<DiagnosticInfo>.Builder diagnostics) =>
        diagnostics.Any(diagnostic => diagnostic.IsError ||
            WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error);

    private static WpfNativeBindingCompilation Failure(ImmutableArray<DiagnosticInfo>.Builder diagnostics) =>
        new(false, string.Empty, string.Empty, string.Empty, 0, diagnostics.ToImmutable());

    private static void Report(ImmutableArray<DiagnosticInfo>.Builder diagnostics, XamlFileInput input,
        int line, int column, string message) =>
        diagnostics.Add(new DiagnosticInfo("TX0218", message, input.FilePath, line, column, true));

    internal sealed class CaptureDocument : IXamlDocumentEnricher
    {
        internal XDocument? Document { get; private set; }
        internal ImmutableHashSet<string> IgnoredNamespaces { get; private set; } = ImmutableHashSet<string>.Empty;

        public (XamlDocumentModel Document, ImmutableArray<DiagnosticInfo> Diagnostics) Enrich(
            XamlDocumentModel document, XamlDocumentParseContext parseContext)
        {
            Document = parseContext.RootElement.Document;
            IgnoredNamespaces = parseContext.IgnoredNamespaces;
            return (document, ImmutableArray<DiagnosticInfo>.Empty);
        }
    }

    private sealed class EmptyOptions : AnalyzerConfigOptions
    {
        internal static readonly EmptyOptions Instance = new();
        public override bool TryGetValue(string key, out string value) { value = string.Empty; return false; }
    }
}

[Flags]
internal enum WpfNativeBindingSupport
{
    None = 0,
    ReadOnly = 1,
    Writable = 2,
    Validation = 4,
    Async = 8,
    FormValidation = 16,
    Expression = 32,
    DirectSession = 64,
    DirectObservation = 128,
    DirectLanguage = 256,
    DirectWrite = 512,
    DirectEditor = 1024,
    DirectIndex = 2048,
    DirectRange = 4096,
    DirectEditorTransfer = 8192,
    Profiler = 16384
}

/// <summary>The fail-closed output of native XAML binding preparation.</summary>
/// <param name="Success">Whether semantic preparation completed without effective error diagnostics.</param>
/// <param name="PreparedXaml">Standard WPF XAML; empty when preparation fails.</param>
/// <param name="GeneratedSource">Typed binding factories and public extension facade; empty on failure or with no owned bindings.</param>
/// <param name="HintName">Stable output identity; a generated C# filename for class-backed preparations.</param>
/// <param name="BindingCount">Number of compiler-owned attribute bindings lowered.</param>
/// <param name="Diagnostics">Diagnostics using original source file and attribute locations.</param>
public sealed record WpfNativeBindingCompilation(bool Success, string PreparedXaml, string GeneratedSource,
    string HintName, int BindingCount, ImmutableArray<DiagnosticInfo> Diagnostics)
{
    internal WpfNativeBindingSupport BindingSupport { get; init; }
    internal ImmutableArray<(string BaseName, string Key, int Arguments)> LocalizedFormats { get; init; } =
        ImmutableArray<(string, string, int)>.Empty;
    internal ImmutableArray<WpfBindingExplanation> BindingExplanations { get; init; } = ImmutableArray<WpfBindingExplanation>.Empty;

    // Event proofs need the final x:Class attribute, not an inferred model name.
    internal string PreparedClassName { get; init; } = string.Empty;
    internal ImmutableArray<string> EventProofImports { get; init; } = ImmutableArray<string>.Empty;

    // Preserve the original model, before style and trigger normalization, only for ordinary path validation.
    internal XamlDocumentModel? ValidationDocument { get; init; }

    // Advisory validation shares the row and draft scopes proved by native preparation.
    internal (ImmutableDictionary<(int Line, int Column), INamedTypeSymbol> Types, Compilation Compilation)? BoundScopeTypes { get; init; }
    internal bool HasGenericChildren { get; init; }
    internal bool ImplicitExtensions { get; init; }

    /// <summary>Exact authored UTF-16 spans for editor diagnostics whose original token was verified.</summary>
    public ImmutableDictionary<DiagnosticInfo, TextSpan> DiagnosticSpans { get; init; } =
        ImmutableDictionary<DiagnosticInfo, TextSpan>.Empty;

    /// <summary>Versioned lexical provenance for surviving authored tokens; empty on failure or legacy construction.</summary>
    public string SourceMap { get; init; } = string.Empty;

    /// <summary>False when the prepared page has no potential WPF event hook to map.</summary>
    public bool RequiresEventProof { get; init; } = true;

    /// <summary>Resolved evidence for surviving ordinary event attributes; empty for classless, failed, or legacy outputs.</summary>
    public ImmutableArray<WpfNativeEventReceiver> EventReceivers { get; init; } = ImmutableArray<WpfNativeEventReceiver>.Empty;
}
