using System;
using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>One semantically verified replacement for a missing member in authored Native binding markup.</summary>
internal readonly record struct WpfNativePathCorrection(int Line, int Column, string OriginalValue,
    int SegmentIndex, string OldMember, string NewMember, bool IsPrefixCompletion);

/// <summary>One semantically verified replacement for an unknown {tx:Loc}/{Loc} key.</summary>
internal readonly record struct WpfNativeLocalizationCorrection(int Line, int Column, string OriginalValue,
    string RawToken, string OldKey, string NewKey, bool IsPrefixCompletion);

/// <summary>A verified {tx:Loc}/{Loc} reference in authored XAML.</summary>
public sealed record WpfLocalizationReference(TextSpan ValueSpan, TextSpan KeySpan,
    INamedTypeSymbol SourceType, IPropertySymbol Property, string Key, string? DefaultValue);

/// <summary>Optional editor collection for a single pass over one immutable buffer snapshot.</summary>
internal sealed class WpfNativePathQuery
{
    internal ImmutableArray<WpfNativePathCorrection>.Builder? Corrections { get; init; }
    internal ImmutableArray<WpfNativeLocalizationCorrection>.Builder? LocalizationCorrections { get; init; }
    internal ImmutableArray<WpfBindingExplanation>.Builder? Explanations { get; init; }
    internal bool DirectTwoWayBindings { get; init; }
    internal bool SupportsGrid35 { get; init; } = true;
    internal bool SupportsEditor36 { get; init; } = true;
    internal bool SupportsGrid37 { get; init; } = true;
    internal bool SupportsGrid38 { get; init; } = true;
    internal bool SupportsGrid39 { get; init; } = true;
    internal XElement? FilterHeaderDelayGrid { get; set; }
    internal bool SupportsEditor37 { get; init; } = true;
    internal bool SupportsEditor38 { get; init; } = true;
    internal bool SupportsEditor39 { get; init; } = true;
    internal bool SupportsEditor310 { get; init; } = true;
    internal bool SupportsEditor311 { get; init; } = true;
    internal string? ProbeMember { get; init; }
    internal string Prefix { get; init; } = "";
    internal ImmutableSortedSet<string>.Builder? Members { get; init; }
    internal Action<XamlPropertyAssignment, int, int, IPropertySymbol>? RecordPathProperty { get; init; }
    internal Action<XamlPropertyAssignment, XamlNameDeclaration>? RecordNamedElement { get; init; }
    internal Action<XamlPropertyAssignment, IPropertySymbol>? RecordImageProperty { get; init; }
    internal Action<XamlPropertyAssignment, TextSpan, IPropertySymbol>? RecordExpressionProperty { get; init; }
    internal Action<XamlPropertyAssignment, TextSpan, IPropertySymbol>? RecordLiteralProperty { get; init; }
    internal Action<XamlPropertyAssignment, string, IMethodSymbol>? RecordHandler { get; init; }
    internal Action<XamlPropertyAssignment, string, INamedTypeSymbol, IPropertySymbol>? RecordLocalization { get; init; }
    internal Action<int, int, INamedTypeSymbol, ImmutableArray<IFieldSymbol>>? RecordMissingCases { get; init; }
    internal Action<int, int, ISymbol, IPropertySymbol>? RecordMissingNotification { get; init; }
    internal Action<int, int, INamedTypeSymbol>? RecordGenericType { get; init; }
}
