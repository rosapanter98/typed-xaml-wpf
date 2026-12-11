using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Build.Framework;
using Mono.Cecil;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

internal sealed class NativeProjectResourceConstants
{
    private readonly HashSet<string> directProjects;
    private readonly ILookup<string, ITaskItem> runtimeFiles;
    private readonly SortedSet<string> fingerprints = new(StringComparer.Ordinal);
    private int remainingMembers = 32768;

    internal NativeProjectResourceConstants(ITaskItem[] projects, ITaskItem[] copyLocal)
    {
        directProjects = new HashSet<string>(projects.Select(p => p.GetMetadata("FullPath")), StringComparer.OrdinalIgnoreCase);
        runtimeFiles = copyLocal.ToLookup(p => Path.GetFileName(p.ItemSpec), StringComparer.OrdinalIgnoreCase);
    }

    internal string Snapshot => string.Join(",", fingerprints);

    internal void Collect(AssemblyDefinition implementation, string project, string path, Action checkCancellation)
    {
        if (!directProjects.Contains(project) || remainingMembers <= 0 ||
            fingerprints.Count >= WpfResourceConstantFingerprint.MaxEntries ||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileNameWithoutExtension(path), implementation.Name.Name)) return;
        var copies = runtimeFiles[Path.GetFileName(path)];
        if (!copies.Any() || copies.Any(item =>
            !StringComparer.OrdinalIgnoreCase.Equals(path, item.GetMetadata("FullPath")) ||
            !StringComparer.OrdinalIgnoreCase.Equals(project, item.GetMetadata("MSBuildSourceProjectFile")) ||
            item.GetMetadata("ReferenceSourceTarget") != "ProjectReference" ||
            item.GetMetadata("DestinationSubDirectory").Length != 0)) return;

        if (implementation.CustomAttributes.Any(attribute => attribute.AttributeType.FullName ==
            "System.Runtime.CompilerServices.ReferenceAssemblyAttribute")) return;
        using var hash = SHA256.Create();
        var identity = implementation.Name.FullName;
        foreach (var type in implementation.MainModule.Types)
        {
            checkCancellation();
            if (--remainingMembers < 0) return;
            if (!type.IsPublic || type.HasGenericParameters) continue;
            foreach (var field in type.Fields)
            {
                if (--remainingMembers < 0 || fingerprints.Count >= WpfResourceConstantFingerprint.MaxEntries) return;
                if (field.IsPublic && field.IsStatic && field.IsLiteral && field.FieldType.MetadataType == MetadataType.String &&
                    field.Constant is string value &&
                    WpfResourceConstantFingerprint.Compute(hash, identity, type.FullName, field.Name, value) is { } fingerprint)
                    fingerprints.Add(fingerprint);
            }
        }
    }
}
