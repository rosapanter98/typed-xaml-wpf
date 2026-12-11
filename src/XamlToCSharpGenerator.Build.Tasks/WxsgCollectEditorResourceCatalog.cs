using System;
using System.Text;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

public sealed class WxsgCollectEditorResourceCatalog : Task, ICancelableTask
{
    private const int MaxCatalogLength = 1024 * 1024;
    private readonly CancellationTokenSource cancellation = new();

    public ITaskItem[] ProjectReferences { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] ResolvedAssemblies { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] Satellites { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] DirectProjects { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] CopyLocalFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public string Constants { get; private set; } = string.Empty;
    [Output] public string Catalog { get; private set; } = string.Empty;

    public override bool Execute()
    {
        try
        {
            var snapshot = new StringBuilder();
            var constants = new NativeProjectResourceConstants(DirectProjects, CopyLocalFiles);
            var dictionaries = NativeProjectResourceCatalog.Read(ProjectReferences, ResolvedAssemblies,
                Satellites, cancellation.Token.ThrowIfCancellationRequested, constants);
            Constants = constants.Snapshot;
            foreach (var dictionary in dictionaries)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                // Base64 fields stay single-line and avoid MSBuild list and editorconfig syntax.
                var entry = string.Join(":", Encode(dictionary.GetMetadata("FullPath")),
                    Encode(dictionary.GetMetadata("TargetPath")), Encode(dictionary.GetMetadata("AssemblyIdentity")),
                    dictionary.GetMetadata("CatalogContent"));
                // Omit the full snapshot on overflow so lookup cannot mistake a partial catalog for proof.
                if (entry.Length + snapshot.Length + 1 > MaxCatalogLength) return true;
                if (snapshot.Length != 0) snapshot.Append(',');
                snapshot.Append(entry);
            }
            Catalog = snapshot.ToString();
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Cancel() => cancellation.Cancel();

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
