using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Diagnostics;

namespace TypedXaml.Wpf.Core.Diagnostics;

/// <summary>Stable build-time descriptors owned by the WPF compiler adapter.</summary>
/// <remarks>
/// Naming problems are errors even in non-strict mode because generation may
/// otherwise omit controls or assignments. Usage advice can be a warning.
/// </remarks>
public static class WpfDiagnosticCatalog
{
    /// <summary>The descriptor shared by typed native-binding validation and the compiler catalog.</summary>
    public static DiagnosticDescriptor InvalidTypedBindingPath { get; } =
        Create("TX0210", "Invalid typed WPF binding path", DiagnosticSeverity.Warning);

    /// <summary>Reports an unavailable XAML input supplied by the compiler host.</summary>
    public static DiagnosticDescriptor XamlInputReadFailed { get; } =
        Create("TX0313", "Cannot read WPF XAML input");

    /// <summary>Reports an unexpected failure in a WPF compiler callback.</summary>
    public static DiagnosticDescriptor CompilerCallbackFailed { get; } =
        Create("TX0314", "WPF compiler callback failed");

    private const string DiagnosticHelp = "https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Diagnostics.md#";
    private static readonly ImmutableDictionary<string, DiagnosticDescriptor> Descriptors = CreateDescriptors();
    private static readonly ImmutableArray<DiagnosticDescriptor> MappedSharedDescriptors =
        DiagnosticCatalog.GetKnownDescriptors().Select(MapDiagnosticDescriptor).ToImmutableArray();

    /// <summary>Returns a known WPF descriptor, or null to retain the host's fallback for an unknown ID.</summary>
    public static DiagnosticDescriptor? GetDescriptor(string diagnosticId) =>
        !string.IsNullOrEmpty(diagnosticId) && Descriptors.TryGetValue(diagnosticId, out var descriptor) ? descriptor : null;

    /// <summary>Returns all stable WPF diagnostic descriptors.</summary>
    public static ImmutableArray<DiagnosticDescriptor> GetKnownDescriptors() => Descriptors.Values.ToImmutableArray();

    /// <summary>Returns shared compiler descriptors as presented by the WPF analyzer.</summary>
    public static ImmutableArray<DiagnosticDescriptor> GetMappedSharedDescriptors() => MappedSharedDescriptors;

    /// <summary>Converts a shared compiler ID at the WPF reporting boundary.</summary>
    public static string MapDiagnosticId(string diagnosticId)
    {
        if (diagnosticId.Length != 8 || !diagnosticId.StartsWith("AXSG", StringComparison.Ordinal) ||
            !int.TryParse(diagnosticId.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return diagnosticId;

        // Keep the shared compiler in separate ranges from the existing WPF rules.
        var mapped = number switch
        {
            >= 1 and <= 4 => number + 800,
            >= 100 and <= 120 => number + 710,
            >= 200 and <= 201 => number + 640,
            >= 300 and <= 306 => number + 550,
            >= 400 and <= 404 => number + 460,
            >= 500 and <= 506 => number + 370,
            >= 600 and <= 601 => number + 280,
            >= 700 and <= 701 => number + 190,
            >= 800 and <= 801 => number + 94,
            >= 900 and <= 933 => number,
            9000 => 999,
            _ => -1
        };

        return mapped < 0 ? diagnosticId : "TX" + mapped.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>Presents a shared descriptor without changing its template or severity.</summary>
    public static DiagnosticDescriptor MapDiagnosticDescriptor(DiagnosticDescriptor descriptor)
    {
        var id = MapDiagnosticId(descriptor.Id);
        if (id == descriptor.Id)
            return descriptor;

        var category = descriptor.Category == "AXSG" || descriptor.Category.StartsWith("AXSG.", StringComparison.Ordinal)
            ? "WPF XAML" + descriptor.Category.Substring(4)
            : descriptor.Category;
        return new DiagnosticDescriptor(id, descriptor.Title, descriptor.MessageFormat, category,
            descriptor.DefaultSeverity, descriptor.IsEnabledByDefault, descriptor.Description,
            DiagnosticHelp + "shared-compiler-diagnostics", descriptor.CustomTags.ToArray());
    }

    /// <summary>Names WPF's project properties in shared configuration warnings.</summary>
    public static string MapConfigurationMessage(XamlSourceGenConfigurationIssue issue)
    {
        if (issue.Code != "AXSG0911" || issue.SourceName != "MsBuild")
            return issue.Message;

        const string propertyMarker = " for MSBuild property '";
        var marker = issue.Message.LastIndexOf(propertyMarker, StringComparison.Ordinal);
        if (marker < 0)
            return issue.Message;

        var propertyStart = marker + propertyMarker.Length;
        var typedProperty = issue.Message.Substring(propertyStart) switch
        {
            "XamlSourceGenEnabled'." => "TypedXamlEnabled'.",
            _ => null
        };
        return typedProperty is null ? issue.Message : issue.Message.Substring(0, propertyStart) + typedProperty;
    }

    private static ImmutableDictionary<string, DiagnosticDescriptor> CreateDescriptors()
    {
        var descriptors = new[]
        {
            Create("TX0001", "x:Code requires a class-backed root"),
            Create("TX0101", "Unknown WPF XAML type"),
            Create("TX0102", "Unknown WPF XAML property or event"),
            Create("TX0103", "Invalid WPF XAML event handler"),
            Create("TX0200", "Unresolved x:DataType"),
            Create("TX0201", "Invalid WPF reactive expression"),
            Create("TX0202", "Invalid WPF binding option"),
            Create("TX0204", "Unresolved WPF XAML type value"),
            Create("TX0205", "Ambiguous custom markup extension"),
            InvalidTypedBindingPath,
            XamlInputReadFailed,
            CompilerCallbackFailed,
            Create("TX0212", "Invalid property TypeConverter"),
            Create("TX0213", "Invalid WPF resource key"),
            Create("TX0214", "Unsupported WPF template property element"),
            Create("TX0215", "Invalid compiled WPF binding"),
            Create("TX0216", "Invalid x:Static directive"),
            Create("TX0217", "Invalid WPF runtime name"),
            Create("TX0218", "Invalid native WPF preparation"),
            Create("TX0219", "Unrecognized WPF element binding path", DiagnosticSeverity.Warning),
            Create("TX0220", "Invalid WPF text content"),
            Create("TX0221", "Unsupported WPF scalar object target"),
            Create("TX0222", "Unsupported WPF member access"),
            Create("TX0223", "Unsupported WPF dependency-property assignment"),
            Create("TX0224", "Read-only source for default two-way WPF binding", DiagnosticSeverity.Warning),
            Create("TX0226", "Invalid StackPanel spacing"),
            Create("TX0227", "Invalid typed resource lookup"),
            Create("TX0228", "Resource lookup could not be verified", DiagnosticSeverity.Warning),
            Create("TX0225", "Incompatible command parameter"),
            Create("TX0229", "Retired Typed XAML namespace"),
            Create("TX0230", "Unrecognized WPF selector item path", DiagnosticSeverity.Warning),
            Create("TX0231", "Resource key appears in merged WPF dictionaries", DiagnosticSeverity.Warning),
            Create("TX0232", "Duplicate WPF resource key"),
            Create("TX0233", "Invalid typed WPF event, command or form handler"),
            Create("TX0234", "Incompatible WPF data template model"),
            Create("TX0235", "Compact XAML name conflict", DiagnosticSeverity.Warning),
            Create("TX0236", "Cannot infer WPF view class"),
            Create("TX0237", "Conflicting keyboard shortcut", DiagnosticSeverity.Warning),
            Create("TX0238", "Invalid WPF control template part"),
            Create("TX0239", "Incompatible WPF static resource"),
            Create("TX0240", "Invalid WPF visual state pair"),
            Create("TX0241", "Direct binding coverage report", DiagnosticSeverity.Info),
            Create("TX0242", "Inconsistent WPF theme resources"),
            Create("TX0243", "Invalid WPF localization"),
            Create("TX0244", "Incomplete WPF translations", DiagnosticSeverity.Warning),
            Create("TX0245", "Missing WPF enum switch cases", DiagnosticSeverity.Warning),
            Create("TX0246", "Conditional content can discard a pending text edit", DiagnosticSeverity.Warning),
            Create("TX0247", "Missing dependent property notification", DiagnosticSeverity.Warning),
            Create("TX0248", "Incompatible compiled binding source and target types"),
            Create("TX0249", "Invalid generic WPF child control"),
            Create("TX0250", "Unsupported local operation on paged rows")
        };
        return descriptors.ToImmutableDictionary(descriptor => descriptor.Id, StringComparer.Ordinal);
    }

    private static DiagnosticDescriptor Create(string id, string title, DiagnosticSeverity severity = DiagnosticSeverity.Error) =>
        new(id, title, "{0}", "WPF XAML", severity, isEnabledByDefault: true,
            helpLinkUri: DiagnosticHelp + id.ToLowerInvariant());
}
