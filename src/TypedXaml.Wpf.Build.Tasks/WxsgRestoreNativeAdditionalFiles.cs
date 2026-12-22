using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Restores parent compiler settings before WPF builds its temporary assembly.</summary>
public sealed class WxsgRestoreNativeAdditionalFiles : Microsoft.Build.Utilities.Task
{
    [Required] public ITaskItem[] ForwardedSources { get; set; } = Array.Empty<ITaskItem>();
    [Required] public string ProjectDirectory { get; set; } = string.Empty;
    [Required] public string ParentProjectName { get; set; } = string.Empty;
    [Required] public string AssemblyName { get; set; } = string.Empty;
    [Output] public ITaskItem[] AdditionalFiles { get; set; } = Array.Empty<ITaskItem>();
    [Output] public bool DirectBindings { get; set; }
    [Output] public string DefineConstants { get; set; } = string.Empty;
    [Output] public string LangVersion { get; set; } = string.Empty;

    public override bool Execute()
    {
        string? manifestPath = null;
        AdditionalFiles = Array.Empty<ITaskItem>();
        try
        {
            var project = Path.GetFullPath(ProjectDirectory);
            var contexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in ForwardedSources)
            {
                if (!string.Equals(Path.GetFileName(source.ItemSpec), NativeTemporaryContext.SourceFileName,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (!Path.IsPathRooted(source.ItemSpec))
                    throw new InvalidOperationException("Native temporary context source must have an absolute path.");
                contexts.Add(Path.GetFullPath(source.ItemSpec));
            }
            if (contexts.Count != 1)
                throw new InvalidOperationException("Native temporary compilation requires exactly one forwarded parent context source.");

            string contextPath = string.Empty;
            foreach (var context in contexts) contextPath = context;
            if (!File.Exists(contextPath))
                throw new InvalidOperationException("Native temporary context source is missing: " + contextPath);
            var contextDirectory = Path.GetDirectoryName(contextPath)!;
            if (!string.Equals(Path.GetFileName(contextDirectory), "wxsg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Native temporary context source is outside its declared WXSG directory.");
            manifestPath = Path.Combine(contextDirectory, NativeTemporaryContext.ManifestFileName);

            var xml = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(manifestPath,
                       new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                xml.Load(reader);
            var root = xml.DocumentElement;
            var publicationSchema = root?.GetAttribute("PublicationSchemaVersion") ?? string.Empty;
            var intermediate = publicationSchema switch
            {
                "" => Path.GetDirectoryName(contextDirectory)!,
                "2" => GetCommittedIntermediateDirectory(contextDirectory),
                _ => throw new InvalidOperationException("Unsupported native context publication schema.")
            };
            if (root?.Name != "NativeCompilation" ||
                !SamePath(root.GetAttribute("ProjectDirectory"), project) ||
                !SamePath(root.GetAttribute("IntermediateDirectory"), intermediate) ||
                !SamePath(root.GetAttribute("ContextSourcePath"), contextPath) ||
                root.GetAttribute("ProjectName") != ParentProjectName)
                throw new InvalidOperationException("Native temporary compilation inputs do not match the current parent project.");

            var parentAssemblyName = root.GetAttribute("AssemblyName");
            if (parentAssemblyName != AssemblyName)
                throw new InvalidOperationException(
                    $"WPF's temporary project evaluated AssemblyName as '{AssemblyName}', but the forwarded parent assembly is '{parentAssemblyName}'. " +
                    "Keep AssemblyName stable in both projects. If an import derives it from MSBuildProjectName, " +
                    "have that assignment run only when '$(_TargetAssemblyProjectName)' is empty.");

            var files = new List<ITaskItem>();
            foreach (XmlElement entry in xml.SelectNodes("/NativeCompilation/AdditionalFiles/Item")!)
            {
                var path = entry.GetAttribute("Path");
                if (!Path.IsPathRooted(path) || !File.Exists(path))
                    throw new InvalidOperationException("A declared native AdditionalFile is missing: " + path);
                var item = new TaskItem(path);
                foreach (XmlAttribute attribute in entry.Attributes)
                    if (attribute.Name != "Path") item.SetMetadata(attribute.Name, attribute.Value);
                foreach (XmlElement custom in entry.SelectNodes("Metadata")!)
                    item.SetMetadata(custom.GetAttribute("Name"), custom.GetAttribute("Value"));
                files.Add(item);
            }
            AdditionalFiles = files.ToArray();
            DirectBindings = root.GetAttribute("DirectBindings") == "true";
            DefineConstants = root.GetAttribute("DefineConstants");
            LangVersion = root.GetAttribute("LangVersion");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException or InvalidOperationException)
        {
            Log.LogError(null, "TX0306", null, manifestPath, 0, 0, 0, 0, error.Message);
            return false;
        }
    }

    private static string GetCommittedIntermediateDirectory(string contextDirectory)
    {
        // Committed pairs retain the exact carrier/inputs basenames inside their own WXSG directory.
        var context = Directory.GetParent(contextDirectory);
        var contexts = context?.Parent;
        var content = contexts?.Parent;
        var wxsg = content?.Parent;
        var intermediate = wxsg?.Parent;
        if (context is null ||
            !System.Text.RegularExpressions.Regex.IsMatch(context.Name,
                @"\A[0-9a-fA-F]{24}(?:_[0-9a-fA-F]{32})?\z",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
            !string.Equals(contexts?.Name, "contexts", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(content?.Name, "native-content", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(wxsg?.Name, "wxsg", StringComparison.OrdinalIgnoreCase) ||
            intermediate is null)
            throw new InvalidOperationException("Native committed context source is outside its declared publication layout.");
        return intermediate.FullName;
    }

    private static bool SamePath(string left, string right) => !string.IsNullOrWhiteSpace(left) &&
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}

// WPF forwards absolute generated Compile identities but drops custom metadata.
// This empty C# source carries only that identity; its adjacent manifest owns
// the parent context. No C# contents or neighboring build pivots are inspected.
internal static class NativeTemporaryContext
{
    internal const string SourceFileName = NativePublicationStore.SourceFileName;
    internal const string ManifestFileName = NativePublicationStore.ManifestFileName;
    internal const string SourceContent = NativePublicationStore.SourceContent;
}
