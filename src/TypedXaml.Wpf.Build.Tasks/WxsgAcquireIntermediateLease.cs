using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Keeps competing WPF build and clean requests out of one intermediate directory.</summary>
public sealed class WxsgAcquireIntermediateLease : Microsoft.Build.Utilities.Task
{
    private const RegisteredTaskObjectLifetime Lifetime = RegisteredTaskObjectLifetime.Build;
    private static readonly TimeSpan ContentionWait = TimeSpan.FromSeconds(3);

    [Required] public string ProjectFile { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool ReuseMarkup { get; set; }

    public override bool Execute()
    {
        if (BuildEngine is not IBuildEngine6 engine)
            return Error("This MSBuild host cannot reserve an intermediate output directory for the build.");
        if (string.IsNullOrWhiteSpace(IntermediateDirectory))
            return Error("A nonempty IntermediateOutputPath is required to reserve the intermediate output directory.");

        FileStream? handle = null;
        try
        {
            var project = Path.GetFullPath(ProjectFile);
            var intermediate = Path.GetFullPath(Path.IsPathRooted(IntermediateDirectory)
                ? IntermediateDirectory
                : Path.Combine(Path.GetDirectoryName(project)!, IntermediateDirectory));
            var key = LeaseKey(intermediate);
            var properties = engine.GetGlobalProperties();
            if (engine.GetRegisteredTaskObject(key, Lifetime) is Lease current)
            {
                return current.Conflict(project, properties) is not { } conflict ||
                    Error(NativePublicationStore.BuildLeaseContentionMessage + " " + intermediate + ". " + conflict);
            }

            // With Typed XAML disabled, only files from an enabled build need protection. An empty lock file
            // stays behind after those are gone. Open it once, in case an enabled build is running right now.
            if (!Enabled && !HasFiles(new NativePublicationStore(intermediate).WxsgRoot))
            {
                if (File.Exists(NativePublicationStore.BuildLeasePath(intermediate))) OpenLease(intermediate).Dispose();
                if (!HasFiles(new NativePublicationStore(intermediate).WxsgRoot)) return true;
            }

            // A junction to this directory contends on the same OS handle.
            handle = OpenLease(intermediate);

            // Check the last publication before the selector or SDK Clean can touch the directory.
            var store = new NativePublicationStore(intermediate);
            var owner = store.ReadOwner(Path.GetDirectoryName(project)!, Path.GetFileNameWithoutExtension(project));
            // Without a committed record, staging can be the only proof of ownership that Clean has.
            if (owner is not null) store.RemoveAbandonedStaging();

            // Keep the handle through failed builds, WPF temporary compilation, Csc,
            // and SDK cleanup. MSBuild disposes it when the build ends.
            engine.RegisterTaskObject(key, new Lease(handle, project, properties, owner, Enabled && ReuseMarkup), Lifetime, allowEarlyCollection: false);
            handle = null;
            return true;
        }
        catch (NativeBuildLeaseContentionException error)
        {
            return Error(error.Message);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or SecurityException)
        {
            return Error("Could not reserve the intermediate output directory. " + error.Message);
        }
        finally
        {
            handle?.Dispose();
        }
    }

    private static bool HasFiles(string directory) =>
        Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any();

    // Another process, such as Visual Studio, often releases the directory within moments.
    private static FileStream OpenLease(string intermediate)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return NativePublicationStore.OpenBuildLease(intermediate, sharedRead: false); }
            catch (NativeBuildLeaseContentionException) when (started.Elapsed < ContentionWait) { Thread.Sleep(100); }
        }
    }

    private bool Error(string message)
    {
        Log.LogError(null, NativePublicationStore.BuildLeaseDiagnosticCode, null, ProjectFile, 0, 0, 0, 0, message);
        return false;
    }

    private static (Type, string) LeaseKey(string intermediate) =>
        (typeof(WxsgAcquireIntermediateLease), NativePublicationStore.BuildLeasePath(intermediate).ToUpperInvariant());

    // Transfer the parsed inventory once. Its on-disk digest and dependencies are checked again in Prepare.
    internal static NativePublication? TakeOwner(IBuildEngine engine, string intermediate) =>
        engine is IBuildEngine6 host && host.GetRegisteredTaskObject(LeaseKey(intermediate), Lifetime) is Lease lease
            ? lease.TakeOwner() : null;

    internal static bool AllowsMarkupReuse(IBuildEngine engine, string intermediate) =>
        engine is IBuildEngine6 host && host.GetRegisteredTaskObject(LeaseKey(intermediate), Lifetime) is Lease { ReuseMarkup: true };

    private sealed class Lease(FileStream handle, string project, IReadOnlyDictionary<string, string> properties,
        NativePublication? owner, bool reuseMarkup) : IDisposable
    {
        internal bool ReuseMarkup { get; } = reuseMarkup;
        private NativePublication? snapshot = owner;

        internal NativePublication? TakeOwner() => System.Threading.Interlocked.Exchange(ref snapshot, null);

        internal string? Conflict(string candidate, IReadOnlyDictionary<string, string> candidateProperties)
        {
            if (!string.Equals(project, candidate, StringComparison.OrdinalIgnoreCase))
                return "This build already uses it for " + project + ".";
            // Name the properties only. Their values can contain credentials.
            var changed = properties.Keys.Union(candidateProperties.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(name => !properties.TryGetValue(name, out var first) ||
                    !candidateProperties.TryGetValue(name, out var second) || first != second)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            return changed.Length == 0 ? null :
                "This build also requested the same project with different global properties: " +
                string.Join(", ", changed) + ".";
        }

        public void Dispose() => handle.Dispose();
    }
}
