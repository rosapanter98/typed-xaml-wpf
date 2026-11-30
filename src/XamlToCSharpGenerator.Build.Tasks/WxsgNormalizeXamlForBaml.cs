using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

public sealed class WxsgNormalizeXamlForBaml : Microsoft.Build.Utilities.Task
{
    [Required]
    public ITaskItem[] InputFiles { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string OutputDirectory { get; set; } = string.Empty;

    [Required]
    public string ProjectDirectory { get; set; } = string.Empty;

    public string AssemblyName { get; set; } = string.Empty;

    [Output]
    public ITaskItem[] NormalizedFiles { get; set; } = Array.Empty<ITaskItem>();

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

                // 2. Remove assembly=$(AssemblyName) when present on clr-namespace: values
                //    so the compiler treats the xmlns as same-assembly. This avoids
                //    MC3xxx errors when the XAML explicitly names the current assembly.
                if (!string.IsNullOrEmpty(AssemblyName))
                {
                    var pattern = @"(clr-namespace:[^;""']+)\s*;\s*assembly\s*=\s*" + Regex.Escape(AssemblyName);
                    processed = Regex.Replace(processed, pattern, "$1", RegexOptions.IgnoreCase);
                }

                // Determine the link path (relative to project dir) so the embedded
                // resource gets the same name as the original file.
                var linkPath = inputFile.GetMetadata("Link");
                if (string.IsNullOrEmpty(linkPath))
                {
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
                Log.LogWarning("WxsgNormalizeXamlForBaml: failed to process '{0}': {1}", inputFile.ItemSpec, ex.Message);
            }
        }
        NormalizedFiles = result.ToArray();
        return true;
    }
}
