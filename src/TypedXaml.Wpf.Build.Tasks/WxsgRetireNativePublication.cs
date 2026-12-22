using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Xml;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Retires only project-owned Native publication storage for disable and clean.</summary>
public sealed class WxsgRetireNativePublication : Microsoft.Build.Utilities.Task
{
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    [Required] public string ProjectName { get; set; } = string.Empty;
    [Required] public string AssemblyName { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;

    public override bool Execute()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ProjectDirectory) || string.IsNullOrWhiteSpace(ProjectName) ||
                string.IsNullOrWhiteSpace(AssemblyName) || string.IsNullOrWhiteSpace(IntermediateDirectory))
                throw new InvalidDataException("Native retirement requires the actual project and intermediate identity.");
            var project = Path.GetFullPath(ProjectDirectory);
            var intermediate = Path.GetFullPath(Path.IsPathRooted(IntermediateDirectory)
                ? IntermediateDirectory : Path.Combine(project, IntermediateDirectory));
            var store = new NativePublicationStore(intermediate);
            // Nothing to retire. Taking the lease would create the directory.
            if (Attributes(store.WxsgRoot) is null) return true;
            // Leave no empty directory behind. Another build may have started to use it.
            using var cleanup = new RemoveWhenEmpty(store.WxsgRoot);
            using var mutation = store.AcquireMutation();
            var roots = new[]
            {
                PrivateRoot(store, store.Root, "native"),
                PrivateRoot(store, store.ContentRoot, "native-content"),
                PrivateRoot(store, store.StagingRoot, "native-staging")
            };
            CheckDirectory(intermediate, allowReparsePoint: true);
            CheckDirectory(store.WxsgRoot);
            var hasFiles = false;
            foreach (var root in roots) hasFiles |= InspectTree(root);
            var legacyInputs = Path.Combine(store.WxsgRoot, NativePublicationStore.ManifestFileName);
            if (!hasFiles && Attributes(legacyInputs) is null) return true;

            var recordWitness = store.FindOwnerRecord(project, ProjectName);
            string? inputWitness = null;
            string? contextWitness = null;
            if (recordWitness is null)
            {
                // A failed first publication can have a request but no committed record.
                if (Directory.Exists(store.StagingRoot))
                {
                    foreach (var staging in Directory.EnumerateDirectories(store.StagingRoot))
                    {
                        var name = Path.GetFileName(staging);
                        if (name.Length != 32 || !IsHex(name)) continue;
                        var inputs = Path.Combine(staging, NativePublicationStore.ManifestFileName);
                        if (ReadOwnership(inputs, project, intermediate)) inputWitness ??= inputs;
                    }
                }
                if (ReadOwnership(legacyInputs, project, intermediate)) inputWitness = legacyInputs;
            }
            if (recordWitness is null && inputWitness is null)
            {
                // A damaged record need not make its immutable, independently owned context uncleanable.
                var contexts = Path.Combine(store.ContentRoot, "contexts");
                if (Directory.Exists(contexts))
                {
                    foreach (var context in Directory.EnumerateDirectories(contexts))
                    {
                        if (!IsContextId(Path.GetFileName(context))) continue;
                        var folder = Path.Combine(context, "wxsg");
                        var inputs = Path.Combine(folder, NativePublicationStore.ManifestFileName);
                        var carrier = Path.Combine(folder, NativePublicationStore.SourceFileName);
                        if (ReadOwnership(inputs, project, intermediate, carrier)) contextWitness ??= inputs;
                    }
                }
            }
            if (recordWitness is null && inputWitness is null && contextWitness is null)
                throw new InvalidDataException("Native private files cannot be retired because their project ownership cannot be verified.");

            // Validate the entire fixed deletion set before deleting any file or directory.
            var siblings = new[]
            {
                PrivateSibling(store, "native.selection.inputs"),
                PrivateSibling(store, "resource-membership.hash"),
                PrivateSibling(store, "native.inputs.xml"),
                PrivateSibling(store, "native.context.g.cs")
            };
            foreach (var root in roots) InspectTree(root);
            var legacyWitness = inputWitness is not null && SamePath(inputWitness, legacyInputs);
            foreach (var sibling in siblings)
                if (!legacyWitness || !SamePath(sibling, inputWitness!)) File.Delete(sibling);
            if (contextWitness is not null)
            {
                RetireRoot(store.StagingRoot, null);
                RetireRoot(store.Root, null);
                RetireRoot(store.ContentRoot, contextWitness);
            }
            else
            {
                RetireRoot(store.ContentRoot, null);
                if (recordWitness is not null)
                {
                    RetireRoot(store.StagingRoot, null);
                    RetireRoot(store.Root, recordWitness);
                }
                else
                {
                    RetireRoot(store.Root, null);
                    // Keep first-publication staging ownership until all other private files are gone.
                    var stagedWitness = SamePath(Path.GetDirectoryName(inputWitness!)!, store.WxsgRoot)
                        ? null : inputWitness;
                    RetireRoot(store.StagingRoot, stagedWitness);
                }
            }
            if (legacyWitness) File.Delete(inputWitness!);
            Log.LogMessage(MessageImportance.Low, "Retired project-owned Native publication storage.");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or
            ArgumentException or InvalidDataException or InvalidOperationException or NotSupportedException or SecurityException)
        {
            Log.LogError(null, "TX0306", null, null, 0, 0, 0, 0, error.Message);
            return false;
        }
    }

    private sealed class RemoveWhenEmpty(string directory) : IDisposable
    {
        public void Dispose()
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private bool ReadOwnership(string path, string project, string intermediate, string? expectedContext = null)
    {
        var attributes = Attributes(path);
        if (attributes is null) return false;
        if ((attributes.Value & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Native ownership inputs must be ordinary files: " + path);
        var xml = new XmlDocument { XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(path,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            xml.Load(reader);
        }
        catch (XmlException) { return false; }
        var root = xml.DocumentElement;
        // Cleanup uses the input metadata as its witness; the carrier can already be retired on retry.
        if (expectedContext is not null && (root?.GetAttribute("PublicationSchemaVersion") != "2" ||
            !SamePath(root.GetAttribute("ContextSourcePath"), expectedContext))) return false;
        return OwnsRoot(root, "NativeCompilation", project, intermediate, path);
    }

    private bool OwnsRoot(XmlElement? root, string expectedName, string project, string intermediate, string path)
    {
        if (root?.Name != expectedName || root.NamespaceURI.Length != 0 ||
            !FullyQualified(root.GetAttribute("ProjectDirectory")) ||
            !FullyQualified(root.GetAttribute("IntermediateDirectory")) ||
            root.GetAttribute("ProjectName").Length == 0 || root.GetAttribute("AssemblyName").Length == 0)
            return false;
        if (!NativePublicationStore.OwnsStorage(root, project, ProjectName, intermediate))
            throw new InvalidDataException("Native ownership metadata belongs to a different project: " + path);
        return true;
    }

    private static void RetireRoot(string root, string? witness)
    {
        if (!CheckDirectory(root)) return;
        InspectTree(root);
        if (witness is null)
        {
            Directory.Delete(root, recursive: true);
            return;
        }
        NativePublicationStore.Confined(root, witness);
        DeleteContentsExceptWitness(root, witness);
        File.Delete(witness);
        var directory = Path.GetDirectoryName(witness)!;
        while (true)
        {
            Directory.Delete(directory);
            if (SamePath(directory, root)) break;
            directory = Path.GetDirectoryName(directory)!;
        }
    }

    private static void DeleteContentsExceptWitness(string directory, string witness)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Native retirement cannot traverse private reparse points: " + entry);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                var prefix = Path.GetFullPath(entry).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                if (witness.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    DeleteContentsExceptWitness(entry, witness);
                else Directory.Delete(entry, recursive: true);
            }
            else if (!SamePath(entry, witness)) File.Delete(entry);
        }
    }

    private static string PrivateSibling(NativePublicationStore store, string name)
    {
        var full = NativePublicationStore.Confined(store.WxsgRoot, Path.Combine(store.WxsgRoot, name));
        if (!SamePath(Path.GetDirectoryName(full)!, store.WxsgRoot) ||
            !string.Equals(Path.GetFileName(full), name, StringComparison.Ordinal))
            throw new InvalidDataException("Native retirement target is not an exact private sibling file.");
        var attributes = Attributes(full);
        if (attributes is not null &&
            (attributes.Value & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Native retirement requires ordinary private sibling files: " + full);
        return full;
    }

    private static string PrivateRoot(NativePublicationStore store, string path, string name)
    {
        var full = NativePublicationStore.Confined(store.WxsgRoot, path);
        if (!SamePath(Path.GetDirectoryName(full)!, store.WxsgRoot) ||
            !string.Equals(Path.GetFileName(full), name, StringComparison.Ordinal))
            throw new InvalidDataException("Native retirement target is not an exact private publication root.");
        return full;
    }

    private static bool InspectTree(string root)
    {
        if (!CheckDirectory(root)) return false;
        var hasFiles = false;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count != 0)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                NativePublicationStore.Confined(root, entry);
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Native retirement cannot traverse private reparse points: " + entry);
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else hasFiles = true;
            }
        }
        return hasFiles;
    }

    private static bool CheckDirectory(string path, bool allowReparsePoint = false)
    {
        var attributes = Attributes(path);
        if (attributes is null) return false;
        if ((!allowReparsePoint && (attributes.Value & FileAttributes.ReparsePoint) != 0) ||
            (attributes.Value & FileAttributes.Directory) == 0)
            throw new InvalidDataException("Native retirement requires ordinary private directories: " + path);
        return true;
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool FullyQualified(string path) =>
        Path.IsPathRooted(path) && (Path.GetPathRoot(path)?.Length ?? 0) >= 3;

    private static bool SamePath(string left, string right) => FullyQualified(left) && FullyQualified(right) &&
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsContextId(string name) =>
        name.Length == 24 && IsHex(name) ||
        name.Length == 57 && name[24] == '_' && IsHex(name.Substring(0, 24)) && IsHex(name.Substring(25));

    private static bool IsHex(string text)
    {
        foreach (var character in text) if (!Uri.IsHexDigit(character)) return false;
        return true;
    }
}
