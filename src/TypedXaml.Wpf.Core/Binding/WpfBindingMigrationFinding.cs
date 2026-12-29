using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Describes which parts of an authored binding can be established from its declared source.</summary>
public enum WpfBindingMigrationKind
{
    /// <summary>The path resolves, but is outside the automatic conversion criteria.</summary>
    Valid,
    /// <summary>The path conflicts with the declared source type or an accessor required by the binding mode.</summary>
    Broken,
    /// <summary>The path and stock target match the automatic conversion criteria.</summary>
    Convertible,
    /// <summary>The source type, path shape, or binding options cannot be verified statically.</summary>
    Unverified
}

/// <summary>One ordinary binding assessment at its authored XAML source location.</summary>
/// <param name="Kind">The result of inspecting the supported path and options.</param>
/// <param name="FilePath">The source XAML file.</param>
/// <param name="Line">The one-based source line.</param>
/// <param name="Column">The one-based source column.</param>
/// <param name="Path">The binding path, if present.</param>
/// <param name="Message">The evidence or limitation behind the assessment.</param>
public sealed record WpfBindingMigrationFinding(WpfBindingMigrationKind Kind, string FilePath, int Line, int Column,
    string Path, string Message)
{
    /// <summary>Exact authored edits for a verified automatic conversion.</summary>
    public ImmutableArray<WpfBindingMigrationEdit> Edits { get; init; } = ImmutableArray<WpfBindingMigrationEdit>.Empty;

    internal TextSpan? AttributeSpan { get; init; }
    internal string? ReviewReason { get; init; }
    internal string? SourceType { get; init; }
    internal string? TargetMember { get; init; }
}

/// <summary>One replacement in the analyzed UTF-16 source snapshot.</summary>
/// <param name="Start">Zero-based offset in the snapshot.</param>
/// <param name="OldText">The exact original text at the offset, empty for an insertion.</param>
/// <param name="NewText">Text to place at the offset.</param>
public sealed record WpfBindingMigrationEdit(int Start, string OldText, string NewText);
