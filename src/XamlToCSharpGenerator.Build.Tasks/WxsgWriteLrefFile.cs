using System;
using System.IO;
using System.Text;
using Microsoft.Build.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

public sealed class WxsgWriteLrefFile : Microsoft.Build.Utilities.Task
{
    [Required]
    public ITaskItem[] LocalMarkupPages { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string OutputFile { get; set; } = string.Empty;

    public override bool Execute()
    {
        var sb = new StringBuilder();
        sb.AppendLine("");   // line 1: InternalTypeHelperFile (empty for this classless-only helper)
        sb.AppendLine("");   // line 2: LocalApplicationFile (empty for non-application)
        foreach (var page in LocalMarkupPages ?? Array.Empty<ITaskItem>())
        {
            var path = page.GetMetadata("FullPath");
            if (string.IsNullOrEmpty(path)) path = page.ItemSpec;
            var linkAlias    = page.GetMetadata("Link") ?? "";
            var logicalName  = page.GetMetadata("LogicalName") ?? "";
            sb.AppendLine("F" + path + ";" + linkAlias + ";" + logicalName);
        }
        var dir = Path.GetDirectoryName(OutputFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Write without BOM — MarkupCompilePass2 reads without BOM detection.
        var contents = sb.ToString();
        if (!File.Exists(OutputFile) || !string.Equals(File.ReadAllText(OutputFile), contents, StringComparison.Ordinal))
            File.WriteAllText(OutputFile, contents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return true;
    }
}
