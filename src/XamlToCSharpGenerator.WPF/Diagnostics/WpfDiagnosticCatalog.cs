using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Diagnostics;

/// <summary>Stable build-time descriptors owned by the WPF compiler adapter.</summary>
/// <remarks>
/// All current WPF compiler diagnostics remain errors, including naming failures
/// in non-strict mode. The previous host fallback made those build-blocking;
/// naming diagnostics must not silently enable omitted assignments or controls.
/// </remarks>
public static class WpfDiagnosticCatalog
{
    /// <summary>The descriptor shared by typed native-binding validation and the compiler catalog.</summary>
    public static DiagnosticDescriptor InvalidTypedBindingPath { get; } =
        Create("WXSG0210", "Invalid typed WPF binding path");

    private static readonly ImmutableDictionary<string, DiagnosticDescriptor> Descriptors = CreateDescriptors();

    /// <summary>Returns a known WPF descriptor, or null to retain the host's fallback for an unknown ID.</summary>
    public static DiagnosticDescriptor? GetDescriptor(string diagnosticId) =>
        !string.IsNullOrEmpty(diagnosticId) && Descriptors.TryGetValue(diagnosticId, out var descriptor) ? descriptor : null;

    /// <summary>Returns all stable WPF diagnostic descriptors.</summary>
    public static ImmutableArray<DiagnosticDescriptor> GetKnownDescriptors() => Descriptors.Values.ToImmutableArray();

    private static ImmutableDictionary<string, DiagnosticDescriptor> CreateDescriptors()
    {
        var descriptors = new[]
        {
            Create("WXSG0001", "x:Code requires a class-backed root"),
            Create("WXSG0101", "Unknown WPF XAML type"),
            Create("WXSG0102", "Unknown WPF XAML property or event"),
            Create("WXSG0103", "Invalid WPF XAML event handler"),
            Create("WXSG0200", "Unresolved x:DataType"),
            Create("WXSG0201", "Invalid WPF reactive expression"),
            Create("WXSG0202", "Invalid WPF binding option"),
            Create("WXSG0204", "Unresolved WPF XAML type value"),
            Create("WXSG0205", "Ambiguous custom markup extension"),
            InvalidTypedBindingPath,
            Create("WXSG0212", "Invalid property TypeConverter"),
            Create("WXSG0213", "Invalid WPF resource key"),
            Create("WXSG0214", "Unsupported WPF template property element"),
            Create("WXSG0215", "Invalid compiled WPF binding"),
            Create("WXSG0216", "Invalid x:Static directive"),
            Create("WXSG0217", "Invalid WPF runtime name"),
            Create("WXSG0218", "Invalid native WPF preparation"),
            Create("WXSG0220", "Invalid WPF text content"),
            Create("WXSG0221", "Unsupported WPF scalar object target"),
            Create("WXSG0222", "Unsupported WPF member access"),
            Create("WXSG0223", "Unsupported WPF dependency-property assignment")
        };
        return descriptors.ToImmutableDictionary(descriptor => descriptor.Id, StringComparer.Ordinal);
    }

    private static DiagnosticDescriptor Create(string id, string title) =>
        new(id, title, "{0}", "WPF XAML", DiagnosticSeverity.Error, isEnabledByDefault: true);
}
