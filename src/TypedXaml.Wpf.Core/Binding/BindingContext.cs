using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

internal enum MissingDataTypeReason { None, ScopeBoundary, InvalidDeclaration }

internal delegate void MissingBindingMemberReporter(DiagnosticInfo diagnostic, XamlPropertyAssignment assignment,
    int index, string member, Func<string?>? suggestReplacement = null);

internal sealed class BindingContext
{
    private const string WxsgUnknownTypeDiagnosticId = "TX0101";
    private const string WxsgUnknownPropertyDiagnosticId = "TX0102";
    private const string WxsgInvalidEventHandlerDiagnosticId = "TX0103";

    public BindingContext(
        XamlDocumentModel document,
        Compilation compilation,
        XmlnsDefinitionCacheEntry xmlnsMap,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics,
        bool strictMode,
        bool csharpExpressionsEnabled,
        bool implicitCSharpExpressionsEnabled,
        INamedTypeSymbol? dataType = null,
        MissingDataTypeReason missingTypeReason = MissingDataTypeReason.None,
        ImmutableDictionary<string, string>? xmlNamespaces = null,
        bool compiledBindingsAllowed = true,
        string? nativeTemplateFactoryOwner = null,
        WpfBindingValidationSession? validationSession = null,
        WpfElementSource.PageScope? nativeElementNames = null,
        Dictionary<(int Line, int Column), ImmutableArray<(string Name, string Value)>>? nativeBindingArguments = null,
        Dictionary<(int Line, int Column), string>? nativeStockBindings = null,
        WpfNativePathQuery? nativePathQuery = null,
        MissingBindingMemberReporter? recordMissingBindingMember = null,
        PropertyDescriptorEmitter.SharedScope? sharedDescriptors = null,
        Action<DiagnosticInfo, XamlPropertyAssignment, TextSpan>? recordAttributeValueSpan = null,
        (string? Mode, string? UpdateSourceTrigger) nativeBindingDefaults = default,
        bool implicitExtensions = false,
        Action<XamlPropertyAssignment, IPropertySymbol>? recordRefresh = null,
        WpfNotificationAnalysis? notifications = null,
        bool snapshotSource = false)
    {
        SnapshotSource = snapshotSource;
        Notifications = notifications;
        RecordRefresh = recordRefresh;
        ImplicitExtensions = implicitExtensions;
        NativeBindingDefaults = nativeBindingDefaults;
        NativeElementNames = nativeElementNames;
        NativeBindingArguments = nativeBindingArguments;
        NativeStockBindings = nativeStockBindings;
        NativePathQuery = nativePathQuery;
        RecordMissingBindingMember = recordMissingBindingMember;
        RecordAttributeValueSpan = recordAttributeValueSpan;
        SharedDescriptors = sharedDescriptors;
        NativeTemplateFactoryOwner = nativeTemplateFactoryOwner;
        ValidationSession = validationSession;
        CompiledBindingsAllowed = compiledBindingsAllowed;
        DataType = dataType;
        MissingTypeReason = missingTypeReason;
        Document = document;
        XmlNamespaces = xmlNamespaces ?? document.XmlNamespaces;
        Compilation = compilation;
        XmlnsMap = xmlnsMap;
        Diagnostics = diagnostics;
        StrictMode = strictMode;
        CSharpExpressionsEnabled = csharpExpressionsEnabled;
        ImplicitCSharpExpressionsEnabled = implicitCSharpExpressionsEnabled;
    }

    // Compiler-owned helper name in Document.ClassNamespace; never an authored x:Class.
    public string? NativeTemplateFactoryOwner { get; }

    public WpfBindingValidationSession? ValidationSession { get; }

    public bool CompiledBindingsAllowed { get; }
    public bool SnapshotSource { get; }
    public bool ImplicitExtensions { get; }
    public Action<XamlPropertyAssignment, IPropertySymbol>? RecordRefresh { get; }
    public WpfNotificationAnalysis? Notifications { get; }

    public (string? Mode, string? UpdateSourceTrigger) NativeBindingDefaults { get; }

    public bool NativeElementNamesAllowed => NativeElementNames is not null;
    public WpfElementSource.PageScope? NativeElementNames { get; }

    // Native preparation retains validated resource arguments for BAML to resolve.
    public Dictionary<(int Line, int Column), ImmutableArray<(string Name, string Value)>>? NativeBindingArguments { get; }

    // Populated only when Native preparation is exporting stock markup for ejection.
    public Dictionary<(int Line, int Column), string>? NativeStockBindings { get; }

    // The editor collects corrections in a separate serial Native pass.
    public WpfNativePathQuery? NativePathQuery { get; }
    public MissingBindingMemberReporter? RecordMissingBindingMember { get; }
    public Action<DiagnosticInfo, XamlPropertyAssignment, TextSpan>? RecordAttributeValueSpan { get; }
    public PropertyDescriptorEmitter.SharedScope? SharedDescriptors { get; }

    public BindingContext WithElementNames(bool genericChildren = false) => NativeElementNamesAllowed ? this : new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces,
        CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, new WpfElementSource.PageScope(this, genericChildren),
        NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors,
        RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    public BindingContext WithoutElementNames() => !NativeElementNamesAllowed ? this : new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces,
        CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, null, NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    public BindingContext WithoutCompiledBindings() => new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces, false, NativeTemplateFactoryOwner, ValidationSession, NativeElementNames, NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    public BindingContext WithLiveEditing(bool enabled) => new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces, CompiledBindingsAllowed,
        NativeTemplateFactoryOwner, ValidationSession, NativeElementNames, NativeBindingArguments, NativeStockBindings,
        NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan,
        (NativeBindingDefaults.Mode, enabled ? "PropertyChanged" : null), ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    // Reopen only a scope with an explicit context contract: a typed template
    // body or one proven direct Native Style setter value.
    public BindingContext WithCompiledBindings() => CompiledBindingsAllowed ? this : new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces, true, NativeTemplateFactoryOwner, ValidationSession, NativeElementNames, NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    public INamedTypeSymbol? DataType { get; }

    public MissingDataTypeReason MissingTypeReason { get; }

    public BindingContext WithDataType(INamedTypeSymbol? dataType, MissingDataTypeReason missingTypeReason = MissingDataTypeReason.None,
        bool snapshotSource = false) => new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode,
        CSharpExpressionsEnabled, ImplicitCSharpExpressionsEnabled, dataType, missingTypeReason, XmlNamespaces, CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, NativeElementNames, NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, snapshotSource);

    public BindingContext WithXmlNamespaces(ImmutableDictionary<string, string>? xmlNamespaces) =>
        xmlNamespaces is null || ReferenceEquals(xmlNamespaces, XmlNamespaces) ? this : new(
            Document, Compilation, XmlnsMap, Diagnostics, StrictMode,
            CSharpExpressionsEnabled, ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, xmlNamespaces, CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, NativeElementNames, NativeBindingArguments, NativeStockBindings, NativePathQuery, RecordMissingBindingMember, SharedDescriptors, RecordAttributeValueSpan, NativeBindingDefaults, ImplicitExtensions, RecordRefresh, Notifications, SnapshotSource);

    public ImmutableDictionary<string, string> XmlNamespaces { get; }

    public XamlDocumentModel Document { get; }

    public Compilation Compilation { get; }

    public XmlnsDefinitionCacheEntry XmlnsMap { get; }

    public ImmutableArray<DiagnosticInfo>.Builder Diagnostics { get; }

    public bool StrictMode { get; }

    public bool CSharpExpressionsEnabled { get; }

    public bool ImplicitCSharpExpressionsEnabled { get; }

    public void AddUnknownTypeDiagnostic(string xmlTypeName, int line, int column, string? unresolvedTypeArgument = null)
    {
        Diagnostics.Add(new DiagnosticInfo(
            WxsgUnknownTypeDiagnosticId,
            unresolvedTypeArgument is null
                ? "Unknown XAML type '" + xmlTypeName + "'."
                : "Cannot resolve x:TypeArguments type '" + unresolvedTypeArgument + "' on '" + xmlTypeName + "'.",
            Document.FilePath,
            line,
            column,
            StrictMode || unresolvedTypeArgument is not null));
    }

    public void AddUnknownPropertyDiagnostic(string propertyName, string ownerTypeName, int line, int column)
    {
        Diagnostics.Add(new DiagnosticInfo(
            WxsgUnknownPropertyDiagnosticId,
            "Unknown property or event '" + propertyName + "' on '" + ownerTypeName + "'.",
            Document.FilePath,
            line,
            column,
            StrictMode));
    }

    public void AddInvalidEventHandlerDiagnostic(string eventName, int line, int column)
    {
        Diagnostics.Add(new DiagnosticInfo(
            WxsgInvalidEventHandlerDiagnosticId,
            "Event '" + eventName + "' requires a valid handler method name.",
            Document.FilePath,
            line,
            column,
            StrictMode));
    }
}
