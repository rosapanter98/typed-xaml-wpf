using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Build.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Keeps competing WPF build and clean requests out of one intermediate directory.</summary>
public sealed class WxsgAcquireIntermediateLease : Microsoft.Build.Utilities.Task
{
    private const RegisteredTaskObjectLifetime Lifetime = RegisteredTaskObjectLifetime.Build;

    [Required] public string ProjectFile { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;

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
                return current.Owns(project, properties) ||
                    Error(NativePublicationStore.BuildLeaseContentionMessage + " " + intermediate);
            }

            // A junction to this directory contends on the same OS handle.
            handle = NativePublicationStore.OpenBuildLease(intermediate, sharedRead: false);

            // Check the last publication before the selector or SDK Clean can touch the directory.
            var store = new NativePublicationStore(intermediate);
            var owner = store.ReadOwner(Path.GetDirectoryName(project)!, Path.GetFileNameWithoutExtension(project));

            // Keep the handle through failed builds, WPF temporary compilation, Csc,
            // and SDK cleanup. MSBuild disposes it when the build ends.
            engine.RegisterTaskObject(key, new Lease(handle, project, properties, owner), Lifetime, allowEarlyCollection: false);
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

    private sealed class Lease(FileStream handle, string project, IReadOnlyDictionary<string, string> properties,
        NativePublication? owner) : IDisposable
    {
        private NativePublication? snapshot = owner;

        internal NativePublication? TakeOwner() => System.Threading.Interlocked.Exchange(ref snapshot, null);

        internal bool Owns(string candidate, IReadOnlyDictionary<string, string> candidateProperties) =>
            string.Equals(project, candidate, StringComparison.OrdinalIgnoreCase) &&
            properties.Count == candidateProperties.Count &&
            properties.All(pair => candidateProperties.TryGetValue(pair.Key, out var value) && pair.Value == value);

        public void Dispose() => handle.Dispose();
    }
}
