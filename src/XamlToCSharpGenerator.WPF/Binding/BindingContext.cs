using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;

namespace XamlToCSharpGenerator.WPF.Binding;

internal enum MissingDataTypeReason { None, ScopeBoundary, InvalidDeclaration }

internal sealed class BindingContext
{
    private const string WxsgUnknownTypeDiagnosticId = "WXSG0101";
    private const string WxsgUnknownPropertyDiagnosticId = "WXSG0102";
    private const string WxsgInvalidEventHandlerDiagnosticId = "WXSG0103";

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
        bool nativeElementNamesAllowed = false,
        Dictionary<(int Line, int Column), ImmutableArray<(string Name, string Value)>>? nativeBindingArguments = null)
    {
        NativeElementNamesAllowed = nativeElementNamesAllowed;
        NativeBindingArguments = nativeBindingArguments;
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

    public bool NativeElementNamesAllowed { get; }

    // Native preparation retains validated resource arguments for BAML to resolve.
    public Dictionary<(int Line, int Column), ImmutableArray<(string Name, string Value)>>? NativeBindingArguments { get; }

    public BindingContext WithoutElementNames() => !NativeElementNamesAllowed ? this : new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces,
        CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, false, NativeBindingArguments);

    public BindingContext WithoutCompiledBindings() => new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces, false, NativeTemplateFactoryOwner, ValidationSession, NativeElementNamesAllowed, NativeBindingArguments);

    // Reopen only a scope with an explicit context contract: a typed template
    // body or one proven direct Native Style setter value.
    public BindingContext WithCompiledBindings() => CompiledBindingsAllowed ? this : new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode, CSharpExpressionsEnabled,
        ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, XmlNamespaces, true, NativeTemplateFactoryOwner, ValidationSession, NativeElementNamesAllowed, NativeBindingArguments);

    public INamedTypeSymbol? DataType { get; }

    public MissingDataTypeReason MissingTypeReason { get; }

    public BindingContext WithDataType(INamedTypeSymbol? dataType, MissingDataTypeReason missingTypeReason = MissingDataTypeReason.None) => new(
        Document, Compilation, XmlnsMap, Diagnostics, StrictMode,
        CSharpExpressionsEnabled, ImplicitCSharpExpressionsEnabled, dataType, missingTypeReason, XmlNamespaces, CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, NativeElementNamesAllowed, NativeBindingArguments);

    public BindingContext WithXmlNamespaces(ImmutableDictionary<string, string>? xmlNamespaces) =>
        xmlNamespaces is null || ReferenceEquals(xmlNamespaces, XmlNamespaces) ? this : new(
            Document, Compilation, XmlnsMap, Diagnostics, StrictMode,
            CSharpExpressionsEnabled, ImplicitCSharpExpressionsEnabled, DataType, MissingTypeReason, xmlNamespaces, CompiledBindingsAllowed, NativeTemplateFactoryOwner, ValidationSession, NativeElementNamesAllowed, NativeBindingArguments);

    public ImmutableDictionary<string, string> XmlNamespaces { get; }

    public XamlDocumentModel Document { get; }

    public Compilation Compilation { get; }

    public XmlnsDefinitionCacheEntry XmlnsMap { get; }

    public ImmutableArray<DiagnosticInfo>.Builder Diagnostics { get; }

    public bool StrictMode { get; }

    public bool CSharpExpressionsEnabled { get; }

    public bool ImplicitCSharpExpressionsEnabled { get; }

    public void AddUnknownTypeDiagnostic(string xmlTypeName, int line, int column)
    {
        Diagnostics.Add(new DiagnosticInfo(
            WxsgUnknownTypeDiagnosticId,
            "Unknown XAML type '" + xmlTypeName + "'.",
            Document.FilePath,
            line,
            column,
            StrictMode));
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
