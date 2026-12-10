using System;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

public sealed class WxsgRecoverBamlPublication : Task
{
    private const string MarkerName = "baml-injection.pending";
    private const string StampName = "baml-injected.stamp";

    [Required] public string ProjectFile { get; set; } = string.Empty;
    [Required] public string IntermediateDirectory { get; set; } = string.Empty;
    public ITaskItem[] IntermediateAssembly { get; set; } = Array.Empty<ITaskItem>();
    public ITaskItem[] IntermediateSymbols { get; set; } = Array.Empty<ITaskItem>();

    internal static void MarkPending(string projectFile, string assemblyPath, bool sidecarSymbols)
    {
        var assembly = Path.GetFullPath(assemblyPath);
        var directory = GetControlDirectory(Path.GetDirectoryName(assembly)!);
        Directory.CreateDirectory(directory);
        RefuseReparsePoint(directory);
        var marker = Path.Combine(directory, MarkerName);
        var stagedMarker = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(stagedMarker, new[] { Path.GetFullPath(projectFile), assembly, sidecarSymbols ? "1" : "0" });
            File.Move(stagedMarker, marker);
        }
        finally
        {
            File.Delete(stagedMarker);
        }
    }

    public override bool Execute()
    {
        try
        {
            var intermediate = Path.GetFullPath(IntermediateDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var directory = GetControlDirectory(intermediate);
            RefuseReparsePoint(directory);
            var marker = Path.Combine(directory, MarkerName);
            RefuseReparsePoint(marker);
            if (Directory.Exists(marker))
                throw new InvalidDataException("Expected a recovery record file.");
            if (!File.Exists(marker))
                return true;

            var assembly = GetSdkOutput(IntermediateAssembly, intermediate);
            var receipt = new FileInfo(marker).Length <= 32 * 1024 ? File.ReadAllLines(marker) : Array.Empty<string>();
            if (receipt.Length != 3 ||
                !SamePath(receipt[0], Path.GetFullPath(ProjectFile)) ||
                !SamePath(receipt[1], assembly) ||
                receipt[2] is not ("0" or "1"))
                throw new InvalidDataException("The recovery record does not match this project's SDK intermediate assembly.");

            string? pdb = null;
            if (receipt[2] == "1")
            {
                // A build that now disables symbols may no longer declare the previous
                // intermediate PDB. The record can only name the proven assembly's sidecar.
                pdb = Path.ChangeExtension(assembly, ".pdb");
                if (IntermediateSymbols.Length != 0 && !SamePath(GetSdkOutput(IntermediateSymbols, intermediate), pdb))
                    throw new InvalidDataException("The recovery record's sidecar does not match this project's SDK intermediate PDB.");
                RefuseReparsePoint(pdb);
            }

            var stamp = Path.Combine(directory, StampName);
            RefuseReparsePoint(assembly);
            RefuseReparsePoint(stamp);
            // Drop the compiler's assembly first. If recovery itself is interrupted the record
            // remains, and a subsequent incremental build cannot accept a partial DLL or PDB.
            File.Delete(assembly);
            if (pdb is not null)
                File.Delete(pdb);
            File.Delete(stamp);
            File.Delete(marker);
            Log.LogMessage(MessageImportance.Normal, "Recovered interrupted SourceGen BAML publication in '{0}'.", intermediate);
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.LogError(null, "TX0316", null, ProjectFile, 0, 0, 0, 0,
                "Could not recover interrupted SourceGen BAML publication. Check this project's intermediate output and remove its intermediate directory before rebuilding if necessary. {0}", error.Message);
            return false;
        }
    }

    private static string GetSdkOutput(ITaskItem[] items, string intermediate)
    {
        if (items.Length == 1)
        {
            var path = Path.GetFullPath(items[0].GetMetadata("FullPath"));
            if (SamePath(Path.GetDirectoryName(path), intermediate))
                return path;
        }
        throw new InvalidDataException("Expected one SDK output directly in this project's intermediate directory.");
    }

    private static string GetControlDirectory(string intermediate) => Path.Combine(intermediate, "wxsg");

    private static bool SamePath(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static void RefuseReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Refusing to recover through the reparse point '" + path + "'.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
