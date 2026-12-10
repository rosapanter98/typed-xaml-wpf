using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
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
    public ITaskItem[] OriginalFiles { get; set; } = Array.Empty<ITaskItem>();

    [Output]
    public ITaskItem[] NormalizedFiles { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
#if NET8_0_OR_GREATER
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
        var originals = new List<ITaskItem>();
        var result = new List<ITaskItem>();
        foreach (var inputFile in InputFiles)
        {
            try
            {
                var fullPath = inputFile.GetMetadata("FullPath");
                if (string.IsNullOrEmpty(fullPath)) fullPath = inputFile.ItemSpec;
                if (!File.Exists(fullPath)) continue;
                var processed = NormalizeClasslessPage(NativeInputFile.ReadAllBytes(fullPath), AssemblyName);
                if (processed is null) continue;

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
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                if (!File.Exists(outPath) || !File.ReadAllBytes(outPath).SequenceEqual(processed))
                    File.WriteAllBytes(outPath, processed);

                var outItem = new TaskItem(outPath);
                inputFile.CopyMetadataTo(outItem);
                outItem.SetMetadata("Link", linkPath);
                originals.Add(inputFile);
                result.Add(outItem);
            }
            catch (Exception ex)
            {
                Log.LogWarning("WxsgNormalizeXamlForBaml: failed to process '{0}': {1}", inputFile.ItemSpec, ex.Message);
            }
        }
        OriginalFiles = originals.ToArray();
        NormalizedFiles = result.ToArray();
        return true;
    }

    private static byte[]? NormalizeClasslessPage(byte[] source, string assemblyName)
    {
        const string xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
        const string xmlnsNamespace = "http://www.w3.org/2000/xmlns/";
        const string clrNamespacePrefix = "clr-namespace:";

        if (assemblyName.Length == 0) return null;

        // Let the XML reader resolve the declaration and BOM before editing text.
        using var stream = new MemoryStream(source, writable: false);
        using var reader = new XmlTextReader(stream) { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        if (reader.MoveToContent() != XmlNodeType.Element || reader.GetAttribute("Class", xamlNamespace) is not null)
            return null;

        var encoding = reader.Encoding ?? Encoding.UTF8;
        var preamble = encoding.GetPreamble();
        var preambleLength = source.Take(preamble.Length).SequenceEqual(preamble) ? preamble.Length : 0;

        // Read the authored text only if a declaration actually needs an edit.
        string? content = null;
        StringBuilder? normalized = null;
        int currentLine = 1, lineStart = 0, copiedThrough = 0;
        do
        {
            if (reader.NodeType != XmlNodeType.Element || !reader.MoveToFirstAttribute()) continue;
            do
            {
                if (reader.NamespaceURI != xmlnsNamespace) continue;

                var value = reader.Value;
                if (!value.StartsWith(clrNamespacePrefix, StringComparison.Ordinal)) continue;
                var separator = value.IndexOf(';', clrNamespacePrefix.Length);
                if (separator < 0) continue;
                var equals = value.IndexOf('=', separator + 1);
                if (equals < 0 ||
                    !string.Equals(value.Substring(separator + 1, equals - separator - 1).Trim(), "assembly", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(value.Substring(equals + 1).Trim(), assemblyName, StringComparison.OrdinalIgnoreCase)) continue;

                content ??= encoding.GetString(source, preambleLength, source.Length - preambleLength);
                while (currentLine < reader.LineNumber)
                {
                    var character = content[lineStart++];
                    if (character == '\r')
                    {
                        if (lineStart < content.Length && content[lineStart] == '\n') lineStart++;
                        currentLine++;
                    }
                    else if (character == '\n') currentLine++;
                }

                var quote = reader.QuoteChar;
                var valueStart = content.IndexOf(quote, lineStart + reader.LinePosition - 1) + 1;
                var valueEnd = content.IndexOf(quote, valueStart);
                normalized ??= new StringBuilder(content.Length);
                normalized.Append(content, copiedThrough, valueStart - copiedThrough);
                normalized.Append(SecurityElement.Escape(value.Substring(0, separator).TrimEnd()));
                copiedThrough = valueEnd;
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        } while (reader.Read());

        if (normalized is null || content is null) return null;

        var text = normalized.Append(content, copiedThrough, content.Length - copiedThrough).ToString();
        var result = new byte[preambleLength + encoding.GetByteCount(text)];
        Array.Copy(source, result, preambleLength);
        encoding.GetBytes(text, 0, text.Length, result, preambleLength);
        return result;
    }
}
