using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>The WPF role and logical path of one design-time AdditionalFile.</summary>
internal readonly struct WpfNativeDesignTimeItem
{
    private WpfNativeDesignTimeItem(bool selected, bool application, bool dictionary, string? targetPath)
    {
        Selected = selected;
        Application = application;
        Dictionary = dictionary;
        TargetPath = targetPath;
    }

    internal bool Selected { get; }
    internal bool Application { get; }
    internal bool Dictionary { get; }
    internal string? TargetPath { get; }

    internal static WpfNativeDesignTimeItem? Read(AnalyzerConfigOptions metadata, bool includeMigration)
    {
        metadata.TryGetValue("build_metadata.AdditionalFiles.SourceItemGroup", out var group);
        var application = Is(group, "WxsgNativeApplicationDefinition");
        var dictionary = Is(group, "WxsgNativeResourceDictionary");
        var selected = application || dictionary || Is(group, "WxsgNativePage");
        var targetKey = "build_metadata.AdditionalFiles.TargetPath";
        if (!selected)
        {
            if (!includeMigration) return null;
            // An existing AdditionalFile keeps its owner's role and path. The WPF
            // target publishes its eligible Page or ApplicationDefinition separately.
            if (metadata.TryGetValue("build_metadata._TypedXamlMigrationContext.SourceItemGroup", out var migrationGroup) &&
                !string.IsNullOrWhiteSpace(migrationGroup))
            {
                group = migrationGroup;
                targetKey = "build_metadata._TypedXamlMigrationContext.TargetPath";
            }
            application = Is(group, "TypedXamlMigrationApplicationDefinition");
            dictionary = Is(group, "TypedXamlMigrationResourceDictionary");
            if (!application && !dictionary && !Is(group, "TypedXamlMigrationPage")) return null;
        }
        metadata.TryGetValue(targetKey, out var targetPath);
        return new WpfNativeDesignTimeItem(selected, application, dictionary, targetPath);
    }

    private static bool Is(string? group, string expected) =>
        string.Equals(group, expected, StringComparison.OrdinalIgnoreCase);
}
