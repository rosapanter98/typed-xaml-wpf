using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Mono.Cecil;

namespace TypedXaml.Wpf.Build.Tasks;

internal static class NativeProjectResourceCatalog
{
    internal static ITaskItem[] Read(IEnumerable<ITaskItem> references, IEnumerable<ITaskItem> resolvedAssemblies,
        IEnumerable<ITaskItem> satellites, Action checkCancellation, NativeProjectResourceConstants? constants = null)
    {
        const string satelliteSuffix = ".resources.dll";
        var localized = new HashSet<string>(satellites.Select(item => Path.GetFileName(item.ItemSpec))
            .Where(name => name.EndsWith(satelliteSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(name => name.Substring(0, name.Length - satelliteSuffix.Length)), StringComparer.OrdinalIgnoreCase);
        var ambiguous = FindAmbiguousNames(resolvedAssemblies);
        var dictionaries = new List<ITaskItem>();
        foreach (var reference in references.OrderBy(item => item.ItemSpec, StringComparer.OrdinalIgnoreCase))
        {
            checkCancellation();
            try
            {
                AddDictionaries(reference, localized, ambiguous, dictionaries, checkCancellation, constants);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                FormatException or BadImageFormatException or NotSupportedException or InvalidOperationException)
            {
                // Unavailable and unrecognized reference resources remain opaque.
            }
        }
        return dictionaries.ToArray();
    }

    private static HashSet<string> FindAmbiguousNames(IEnumerable<ITaskItem> references)
    {
        var firstReferences = new Dictionary<string, (string Path, string Identity)>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in references)
        {
            string path = reference.GetMetadata("FullPath");
            string identity = reference.GetMetadata("FusionName");
            // GetAssemblyName is unnecessary here. Missing metadata can only
            // exclude a colliding file name, never establish a positive catalog.
            string name = Path.GetFileNameWithoutExtension(path);
            try
            {
                if (identity.Length != 0) name = new System.Reflection.AssemblyName(identity).Name ?? name;
            }
            catch (Exception error) when (error is ArgumentException or FileLoadException) { }
            if (!firstReferences.TryGetValue(name, out var first))
                firstReferences.Add(name, (path, identity));
            else if (!StringComparer.OrdinalIgnoreCase.Equals(first.Path, path) ||
                !StringComparer.OrdinalIgnoreCase.Equals(first.Identity, identity))
                ambiguous.Add(name);
        }
        return ambiguous;
    }

    private static void AddDictionaries(ITaskItem reference, HashSet<string> localized, HashSet<string> ambiguous,
        List<ITaskItem> dictionaries, Action checkCancellation, NativeProjectResourceConstants? constants)
    {
        if (reference.GetMetadata("ReferenceSourceTarget") != "ProjectReference") return;
        string project = reference.GetMetadata("MSBuildSourceProjectFile");
        string assemblyFile = reference.GetMetadata("FullPath");
        if (!Path.IsPathRooted(project) || !File.Exists(project) ||
            !Path.IsPathRooted(assemblyFile) || !File.Exists(assemblyFile))
            return;

        // Read the implementation from MSBuild's resolved project reference. Cecil
        // inspects its embedded streams without loading that assembly or its types.
        using var implementation = NativeInputFile.OpenRead(assemblyFile);
        using var assembly = AssemblyDefinition.ReadAssembly(implementation);
        string assemblyName = assembly.Name.Name;
        string assemblyIdentity = assembly.Name.FullName;
        // WPF can select a culture-specific BAML resource before the invariant
        // stream. A resolved satellite prevents this catalog proving the result.
        if (ambiguous.Contains(assemblyName) ||
            !StringComparer.OrdinalIgnoreCase.Equals(assemblyIdentity, reference.GetMetadata("FusionName"))) return;
        if (constants is not null)
        {
            try { constants.Collect(assembly, project, assemblyFile, checkCancellation); }
            catch (Exception error) when (error is IOException or ArgumentException or BadImageFormatException or
                NotSupportedException or InvalidOperationException) { }
        }
        // WPF resolves the neutral component assembly before applying satellite fallback.
        if (!string.IsNullOrEmpty(assembly.Name.Culture) || localized.Contains(assemblyName)) return;
        var resource = assembly.MainModule.Resources.OfType<EmbeddedResource>().SingleOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Name, assemblyName + ".g.resources"));
        if (resource is null || HasAdjacentSatellite(assemblyFile, assemblyName)) return;

        using var resourceStream = resource.GetResourceStream();
        using var reader = new ResourceReader(resourceStream);
        using var hash = SHA256.Create();
        var entries = reader.GetEnumerator();
        while (entries.MoveNext())
        {
            checkCancellation();
            if (entries.Key is not string key || !key.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
                continue;
            reader.GetResourceData(key, out var kind, out var packaged);
            if (kind != "ResourceTypeCode.Stream" || packaged.Length < sizeof(int) ||
                BitConverter.ToInt32(packaged, 0) != packaged.Length - sizeof(int))
                continue;
            var baml = new byte[packaged.Length - sizeof(int)];
            Buffer.BlockCopy(packaged, sizeof(int), baml, 0, baml.Length);
            if (NativeBamlResourceCatalog.Read(baml) is not { } catalog) continue;

            // Transport a metadata-only dictionary model, never the authored or
            // decompiled markup. Scope follows the assembly and its actual pack key.
            var content = Encoding.UTF8.GetBytes(catalog);
            var item = new TaskItem(assemblyFile);
            item.SetMetadata("TargetPath", Uri.UnescapeDataString(Path.ChangeExtension(key, ".xaml")).Replace('\\', '/').Replace("%", "%25"));
            item.SetMetadata("AssemblyName", assemblyName);
            item.SetMetadata("AssemblyIdentity", assemblyIdentity);
            item.SetMetadata("CatalogDigest", Convert.ToBase64String(hash.ComputeHash(content)));
            item.SetMetadata("CatalogContent", Convert.ToBase64String(content));
            dictionaries.Add(item);
        }
    }

    private static bool HasAdjacentSatellite(string assemblyFile, string assemblyName)
    {
        // A build can produce a satellite beside the implementation without
        // exposing it in ResolveAssemblyReference's satellite item lists.
        foreach (var directory in Directory.EnumerateDirectories(Path.GetDirectoryName(assemblyFile)!))
        {
            if (!File.Exists(Path.Combine(directory, assemblyName + ".resources.dll"))) continue;
            try
            {
                if (CultureInfo.GetCultureInfo(Path.GetFileName(directory)).Name.Length != 0) return true;
            }
            catch (CultureNotFoundException) { }
        }
        return false;
    }
}
