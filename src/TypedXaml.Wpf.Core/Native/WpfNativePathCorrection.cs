using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>One semantically verified replacement for a missing member in authored Native binding markup.</summary>
internal readonly record struct WpfNativePathCorrection(int Line, int Column, string OriginalValue,
    int SegmentIndex, string OldMember, string NewMember, bool IsPrefixCompletion);

/// <summary>Optional editor collection for a single pass over one immutable buffer snapshot.</summary>
internal sealed class WpfNativePathQuery
{
    internal ImmutableArray<WpfNativePathCorrection>.Builder? Corrections { get; init; }
    internal ImmutableArray<WpfBindingExplanation>.Builder? Explanations { get; init; }
    internal bool DirectTwoWayBindings { get; init; }
    internal bool SupportsGrid35 { get; init; } = true;
    internal string? ProbeMember { get; init; }
    internal string Prefix { get; init; } = "";
    internal ImmutableSortedSet<string>.Builder? Members { get; init; }
    internal Action<XamlPropertyAssignment, int, int, IPropertySymbol>? RecordPathProperty { get; init; }
    internal Action<XamlPropertyAssignment, IPropertySymbol>? RecordImageProperty { get; init; }
    internal Action<XamlPropertyAssignment, TextSpan, IPropertySymbol>? RecordExpressionProperty { get; init; }
}
