using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.Framework.Abstractions;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Diagnostics;
using XamlToCSharpGenerator.WPF.Parsing;

namespace XamlToCSharpGenerator.WPF.Framework;

/// <summary>
/// Native WPF parser, diagnostics and configuration for the shared XAML compiler.
///
/// WPF namespace conventions:
///   xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"   (default)
///   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
///   xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
///   xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
///   xmlns:local="clr-namespace:MyApp"
///
/// Unlike Avalonia, WPF does not use global xmlns prefix attributes injected at the
/// assembly level. Type-to-namespace mappings are discovered at bind time via
/// <c>System.Windows.Markup.XmlnsDefinitionAttribute</c>.
/// </summary>
public sealed class WpfFrameworkProfile : IXamlFrameworkProfile, IXamlCompilationAugmenter, IXamlFrameworkDiagnosticProvider,
    IXamlFrameworkConfigurationOptionsProvider, IXamlFrameworkDiagnosticPresentation
{
    private const string AvaloniaImplicitDefaultXmlns =
        "https://github.com/avaloniaui";

    private const string WpfXmlnsPrefixAttributeMetadataName =
        "System.Windows.Markup.XmlnsPrefixAttribute";

    // Preparation and design-time passes can share the same immutable compilation across many views.
    private static readonly ConditionalWeakTable<Compilation, Lazy<ImmutableDictionary<string, string>>> AssemblyPrefixes = new();

    private static readonly IXamlFrameworkBuildContract BuildContractInstance =
        WpfFrameworkBuildContract.Instance;

    private static readonly IXamlFrameworkTransformProvider TransformProviderInstance =
        WpfFrameworkTransformProvider.Instance;

    public static WpfFrameworkProfile Instance { get; } = new();

    private WpfFrameworkProfile() { }

    /// <summary>
    /// WPF reference assemblies do not reliably expose enough XmlnsDefinitionAttribute metadata
    /// during a fast (Tier-1) language-service startup, so the WPF language server seeds a
    /// synthetic xmlns map for these namespaces to guarantee core control completions before the
    /// project's own packages load. Owned by the profile so the list belongs to the framework
    /// rather than to a single server's source.
    /// </summary>
    public ImmutableArray<string> Tier1SeedClrNamespaces { get; } = ImmutableArray.Create(
        "System.Windows",
        "System.Windows.Controls",
        "System.Windows.Controls.Primitives",
        "System.Windows.Data",
        "System.Windows.Documents",
        "System.Windows.Input",
        "System.Windows.Media",
        "System.Windows.Navigation",
        "System.Windows.Shapes");

    public string Id => "WPF";

    /// <inheritdoc />
    public DiagnosticDescriptor? GetDiagnosticDescriptor(string diagnosticId) => WpfDiagnosticCatalog.GetDescriptor(diagnosticId);

    DiagnosticDescriptor IXamlFrameworkDiagnosticPresentation.MapDiagnosticDescriptor(DiagnosticDescriptor descriptor) =>
        WpfDiagnosticCatalog.MapDiagnosticDescriptor(descriptor);

    string IXamlFrameworkDiagnosticPresentation.MapConfigurationMessage(XamlSourceGenConfigurationIssue issue) =>
        WpfDiagnosticCatalog.MapConfigurationMessage(issue);

    AnalyzerConfigOptions IXamlFrameworkConfigurationOptionsProvider.MapGlobalOptions(AnalyzerConfigOptions options) =>
        new WpfAnalyzerConfigOptions(options);

    public IXamlFrameworkBuildContract BuildContract => BuildContractInstance;

    public IXamlFrameworkTransformProvider TransformProvider => TransformProviderInstance;

    /// <summary>Completes XAML-declared C# base types before semantic member binding.</summary>
    public Compilation PrepareCompilation(Compilation compilation, ImmutableArray<XamlDocumentModel> documents,
        System.Threading.CancellationToken cancellationToken) =>
        WpfXamlCompilationAugmenter.Prepare(compilation, documents, cancellationToken);

    // Native leaves the object graph to WPF's markup compiler.
    IXamlFrameworkSemanticBinder IXamlFrameworkProfile.CreateSemanticBinder() =>
        throw new NotSupportedException("WPF handles object graph binding.");

    IXamlFrameworkEmitter IXamlFrameworkProfile.CreateEmitter() =>
        throw new NotSupportedException("WPF handles object graph generation.");

    /// <summary>
    /// WPF document enrichers extract features like x:Code blocks.
    /// </summary>
    public ImmutableArray<IXamlDocumentEnricher> CreateDocumentEnrichers() =>
        ImmutableArray.Create<IXamlDocumentEnricher>(
            WpfDocumentFeatureEnricher.Instance);

    /// <summary>Reads Native compiler annotations along with ordinary WPF document features.</summary>
    public ImmutableArray<IXamlDocumentEnricher> CreateNativeDocumentEnrichers() =>
        ImmutableArray.Create<IXamlDocumentEnricher>(
            WpfNativeTypeScopeEnricher.Instance,
            WpfDocumentFeatureEnricher.NativeInstance);

    // Compact scopes resolve types against the current compilation. Keep the parser local
    // to this pass and let migration or binding observers see the enriched document last.
    internal SimpleXamlDocumentParser CreateNativeParser(Compilation compilation, GeneratorOptions options,
        XamlFrameworkParserSettings? settings = null, IXamlDocumentEnricher? observer = null)
    {
        settings ??= BuildParserSettings(compilation, options);
        var enrichers = options.ImplicitProjectNamespacesEnabled
            ? ImmutableArray.Create<IXamlDocumentEnricher>(
                new WpfNativeTypeScopeEnricher(compilation), WpfDocumentFeatureEnricher.NativeInstance)
            : CreateNativeDocumentEnrichers();
        return new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, observer is null ? enrichers : enrichers.Add(observer));
    }

    /// <summary>
    /// MAUI-style "simpler XAML" support for WXSG:
    /// 1. Implicit default namespace points to WPF presentation.
    /// 2. Standard prefixes x:/d:/mc: can be globalized.
    /// 3. Global prefixes can come from assembly-level XmlnsPrefix attributes and
    ///    from GlobalXmlnsPrefixes options.
    /// </summary>
    public XamlFrameworkParserSettings BuildParserSettings(Compilation compilation, GeneratorOptions options) =>
        BuildSimplerXamlParserSettings(compilation, options);

    internal static ImmutableDictionary<string, string> GetAssemblyPrefixes(Compilation compilation) =>
        AssemblyPrefixes.GetValue(compilation, static key =>
            new Lazy<ImmutableDictionary<string, string>>(() => ReadAssemblyPrefixes(key))).Value;

    private static XamlFrameworkParserSettings BuildSimplerXamlParserSettings(
        Compilation compilation,
        GeneratorOptions options)
    {
        var globalPrefixes = GetAssemblyPrefixes(compilation).ToBuilder();
        var allowImplicitXmlns = true;

        foreach (var entry in WpfGlobalXmlnsPrefixes.Parse(options.GlobalXmlnsPrefixes))
        {
            globalPrefixes[entry.Key] = entry.Value;
        }

        if (options.ImplicitProjectNamespacesEnabled)
            AddImplicitPrefix(globalPrefixes, "tx", WpfXmlNamespaces.TypedXaml);

        if (allowImplicitXmlns &&
            options.ImplicitStandardXmlnsPrefixesEnabled)
        {
            AddImplicitPrefix(globalPrefixes, "x", WpfXmlNamespaces.Xaml);
            AddImplicitPrefix(globalPrefixes, "d", WpfXmlNamespaces.BlendDesign);
            AddImplicitPrefix(globalPrefixes, "mc", WpfXmlNamespaces.MarkupCompatibility);
        }

        var implicitDefaultXmlns = string.IsNullOrWhiteSpace(options.ImplicitDefaultXmlns) ||
                                   string.Equals(
                                       options.ImplicitDefaultXmlns,
                                       AvaloniaImplicitDefaultXmlns,
                                       StringComparison.Ordinal)
            ? WpfXmlNamespaces.Presentation
            : options.ImplicitDefaultXmlns;

        if (allowImplicitXmlns &&
            !globalPrefixes.ContainsKey(string.Empty))
        {
            globalPrefixes[string.Empty] = implicitDefaultXmlns;
        }

        return new XamlFrameworkParserSettings(
            globalPrefixes.ToImmutable(),
            allowImplicitXmlns,
            implicitDefaultXmlns);
    }

    private static ImmutableDictionary<string, string> ReadAssemblyPrefixes(Compilation compilation)
    {
        var globalPrefixes = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);

        foreach (var assembly in EnumerateAssemblies(compilation))
        {
            // The XAML editor's schema suggests a prefix but does not supply it to the app build.
            if (assembly.Name == "TypedXaml.Wpf.DesignTime" &&
                !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly))
                continue;

            foreach (var attribute in assembly.GetAttributes())
            {
                if (!IsXmlnsPrefixAttribute(attribute))
                {
                    continue;
                }

                if (attribute.ConstructorArguments.Length < 2 ||
                    attribute.ConstructorArguments[0].Value is not string xmlNamespace ||
                    attribute.ConstructorArguments[1].Value is not string prefix ||
                    string.IsNullOrWhiteSpace(prefix) ||
                    string.IsNullOrWhiteSpace(xmlNamespace))
                {
                    continue;
                }

                globalPrefixes[prefix.Trim()] = xmlNamespace.Trim();
            }
        }

        return globalPrefixes.ToImmutable();
    }

    private static void AddImplicitPrefix(
        ImmutableDictionary<string, string>.Builder globalPrefixes,
        string prefix,
        string xmlNamespace)
    {
        if (!globalPrefixes.ContainsKey(prefix))
        {
            globalPrefixes[prefix] = xmlNamespace;
        }
    }

    private static bool IsXmlnsPrefixAttribute(AttributeData attribute)
    {
        return attribute.AttributeClass is { Name: "XmlnsPrefixAttribute" } type &&
            string.Equals(type.ToDisplayString(), WpfXmlnsPrefixAttributeMetadataName, StringComparison.Ordinal);
    }

    private static IEnumerable<IAssemblySymbol> EnumerateAssemblies(Compilation compilation)
    {
        var visited = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        foreach (var referencedAssembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (referencedAssembly is not null && visited.Add(referencedAssembly))
            {
                yield return referencedAssembly;
            }
        }

        if (visited.Add(compilation.Assembly))
        {
            yield return compilation.Assembly;
        }
    }
}
