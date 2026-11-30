using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

public sealed class WxsgStripXSharedFromXaml : Microsoft.Build.Utilities.Task
{
    [Required]
    public ITaskItem[] InputFiles { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string OutputDirectory { get; set; } = string.Empty;

    [Required]
    public string ProjectDirectory { get; set; } = string.Empty;

    public string AssemblyName { get; set; } = string.Empty;

    [Output]
    public ITaskItem[] StrippedFiles { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        var result = new List<ITaskItem>();
        Directory.CreateDirectory(OutputDirectory);
        foreach (var inputFile in InputFiles)
        {
            try
            {
                var fullPath = inputFile.GetMetadata("FullPath");
                if (string.IsNullOrEmpty(fullPath)) fullPath = inputFile.ItemSpec;
                var content = File.ReadAllText(fullPath, Encoding.UTF8);

                // 1. Strip x:Shared (BAML-only attribute).
                var processed = Regex.Replace(
                    content,
                    @"[ \t]*x:Shared\s*=\s*""[^""]*""",
                    string.Empty,
                    RegexOptions.IgnoreCase);

                // 2. For bare same-assembly xmlns declarations, qualify only x:Static
                //    member tokens. Leave xmlns values bare so internal same-assembly
                //    elements can still be created by WPF's raw XAML loader.
                if (!string.IsNullOrEmpty(AssemblyName))
                {
                    var localClrNamespacesByPrefix = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (Match match in Regex.Matches(
                        processed,
                        @"xmlns:(?<prefix>[A-Za-z_][\w.-]*)\s*=\s*[""']clr-namespace:(?<namespace>[^;""']+)[""']",
                        RegexOptions.IgnoreCase))
                    {
                        var prefix = match.Groups["prefix"].Value;
                        var clrNamespace = match.Groups["namespace"].Value;
                        if (!string.IsNullOrWhiteSpace(prefix) &&
                            !string.IsNullOrWhiteSpace(clrNamespace) &&
                            !localClrNamespacesByPrefix.ContainsKey(prefix))
                        {
                            localClrNamespacesByPrefix.Add(prefix, clrNamespace);
                        }
                    }

                    // For raw XAML parsing, we cannot inline a full "clr-namespace:...;assembly=...:Type.Member"
                    // inside the markup extension value — the WPF XAML parser rejects that syntax.
                    // Instead, add a new xmlns prefix that includes the assembly and rewrite
                    // the {x:Static prefix:...} occurrences to use the new prefix. This preserves
                    // the original xmlns declarations (which may be intentionally bare to allow
                    // same-assembly internal types), and provides an assembly-qualified alias
                    // only for the static member usages that need it.
                    var prefixCounter = 0;
                    // Find the start tag of the root element so we can inject new xmlns declarations.
                    var rootMatch = Regex.Match(processed, @"<\s*(?<name>[A-Za-z_][\w\.\-]*)(?<attrs>[^>]*)>", RegexOptions.IgnoreCase);
                    for (var mappingEnum = localClrNamespacesByPrefix.GetEnumerator(); mappingEnum.MoveNext();) {
                      var mapping = mappingEnum.Current;
                      var existingPrefix = mapping.Key;
                      var clrNamespace = mapping.Value;

                      // Generate a unique temporary prefix that is unlikely to collide with user prefixes.
                      string newPrefix;
                      do {
                        newPrefix = "wxsg_asm" + prefixCounter++;
                      } while (processed.IndexOf("xmlns:" + newPrefix + "=", StringComparison.OrdinalIgnoreCase) >= 0);

                      // Inject the new xmlns declaration into the root start tag, if found.
                      if (rootMatch.Success)
                      {
                        var xmlnsDecl = " xmlns:" + newPrefix + "=\"clr-namespace:" + clrNamespace + ";assembly=" + AssemblyName + "\"";
                        var originalStart = rootMatch.Value;
                        var injectedStart = "<" + rootMatch.Groups["name"].Value + rootMatch.Groups["attrs"].Value + xmlnsDecl + ">";
                        processed = processed.Substring(0, rootMatch.Index) + injectedStart + processed.Substring(rootMatch.Index + originalStart.Length);
                        // Update rootMatch so subsequent injections don't use stale indices.
                        rootMatch = Regex.Match(processed, @"<\s*(?<name>[A-Za-z_][\w\.\-]*)(?<attrs>[^>]*)>", RegexOptions.IgnoreCase);
                      }

                      // Replace usages of the original prefix in x:Static markup extensions with the new prefix.
                      var pattern = @"\{x:Static\s+" + Regex.Escape(existingPrefix) + @":";
                      var replacement = "{x:Static " + newPrefix + ":";
                      processed = Regex.Replace(processed, pattern, _ => replacement, RegexOptions.IgnoreCase);
                    }
                }

                // Determine the link path (relative to project dir) so the embedded
                // resource gets the same name as the original file.
                var linkPath = inputFile.GetMetadata("Link");
                if (string.IsNullOrEmpty(linkPath))
                {
                    // Compute relative path from project dir
                    var proj = ProjectDirectory.TrimEnd(Path.DirectorySeparatorChar,
                                                        Path.AltDirectorySeparatorChar)
                                               + Path.DirectorySeparatorChar;
                    linkPath = fullPath.StartsWith(proj, StringComparison.OrdinalIgnoreCase)
                        ? fullPath.Substring(proj.Length)
                        : Path.GetFileName(fullPath);
                }

                var outPath = Path.Combine(OutputDirectory, linkPath);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                if (!File.Exists(outPath) || !string.Equals(File.ReadAllText(outPath), processed, StringComparison.Ordinal))
                    File.WriteAllText(outPath, processed, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                var outItem = new TaskItem(outPath);
                inputFile.CopyMetadataTo(outItem);
                outItem.SetMetadata("Link", linkPath);
                result.Add(outItem);
            }
            catch (Exception ex)
            {
                Log.LogWarning("WxsgStripXShared: failed to process '{0}': {1}",
                               inputFile.ItemSpec, ex.Message);
            }
        }
        StrippedFiles = result.ToArray();
        return true;
    }
}
