using System;
using System.Linq;
using Microsoft.Build.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Canonicalizes resource fingerprint tokens without changing resource input order.</summary>
public sealed class WxsgSortResourceMembership : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] Items { get; set; } = Array.Empty<ITaskItem>();

    [Output]
    public ITaskItem[] SortedItems { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        // Pass1/Pass2 and cached WPF builds enumerate the same resources differently.
        // Sort only a separate fingerprint sequence; keep duplicates and metadata.
        SortedItems = Items.OrderBy(item => item.ItemSpec, StringComparer.Ordinal).ToArray();
        return true;
    }
}
