using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>
/// Preserves native Pass1 references while adding classless pages deferred by WXSG.
/// </summary>
public sealed class WxsgMergeMarkupReferences : Microsoft.Build.Utilities.Task
{
    [Required]
    public string NativeReferenceFile { get; set; } = string.Empty;

    [Required]
    public string OutputFile { get; set; } = string.Empty;

    public ITaskItem[] NativePages { get; set; } = Array.Empty<ITaskItem>();

    public ITaskItem[] NativeApplications { get; set; } = Array.Empty<ITaskItem>();

    public ITaskItem[] DeferredPages { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>Keep the helper already compiled into the final assembly; prevent Pass2 editing its source afterward.</summary>
    public bool RetainCompiledInternalHelper { get; set; }

    /// <summary>
    /// All files awaiting Pass2, including the native application when present.
    /// </summary>
    [Output]
    public ITaskItem[] LocalMarkupPages { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        LocalMarkupPages = Array.Empty<ITaskItem>();
        try
        {
            var nativePages = IndexItems(NativePages);
            var nativeApplications = IndexItems(NativeApplications);
            var pendingPages = new SortedDictionary<string, ReferenceEntry>(StringComparer.OrdinalIgnoreCase);
            ReferenceEntry? pendingApplication = null;
            var helperFile = string.Empty;

            var lines = ReadNativeReferences();
            if (lines != null)
            {
                if (lines.Length < 2)
                    throw new FormatException("Native markup reference file '" + NativeReferenceFile + "' must contain two header lines.");

                // WPF CompilerLocalReference writes the helper path on line 1 and the
                // serialized application reference on line 2; neither is a Page entry.
                if (nativePages.Count != 0 || nativeApplications.Count != 0)
                    helperFile = lines[0];

                if (lines[1].Length != 0)
                {
                    var application = ParseEntry(lines[1], 2);
                    if (nativeApplications.TryGetValue(application.FullPath, out var source))
                        pendingApplication = application.WithSource(source, "ApplicationDefinition");
                }

                for (var i = 2; i < lines.Length; i++)
                {
                    if (lines[i].Length == 0)
                        continue;

                    var page = ParseEntry(lines[i], i + 1);
                    if (nativePages.TryGetValue(page.FullPath, out var source) &&
                        (pendingApplication == null ||
                         !string.Equals(pendingApplication.FullPath, page.FullPath, StringComparison.OrdinalIgnoreCase)) &&
                        !pendingPages.ContainsKey(page.FullPath))
                    {
                        pendingPages.Add(page.FullPath, page.WithSource(source, "Page"));
                    }
                }
            }

            // Only current deferred inputs are added. A previous merged cache may
            // contain deleted dictionaries or pages that have switched to WXSG.
            foreach (var page in DeferredPages ?? Array.Empty<ITaskItem>())
            {
                var entry = CreateDeferredEntry(page);
                if ((pendingApplication == null ||
                     !string.Equals(pendingApplication.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase)) &&
                    !pendingPages.ContainsKey(entry.FullPath))
                {
                    pendingPages.Add(entry.FullPath, entry);
                }
            }

            var content = new StringBuilder();
            content.AppendLine(RetainCompiledInternalHelper ? string.Empty : helperFile);
            content.AppendLine(pendingApplication?.Serialized ?? string.Empty);
            var pendingFiles = new List<ITaskItem>();
            if (pendingApplication != null)
                pendingFiles.Add(pendingApplication.Item!);

            foreach (var entry in pendingPages.Values)
            {
                content.AppendLine(entry.Serialized);
                pendingFiles.Add(entry.Item!);
            }

            var outputDirectory = Path.GetDirectoryName(OutputFile);
            if (!string.IsNullOrEmpty(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            var text = content.ToString();
            if (!File.Exists(OutputFile) ||
                !string.Equals(File.ReadAllText(OutputFile, Encoding.UTF8), text, StringComparison.Ordinal))
            {
                // WPF reads its cache without BOM detection.
                File.WriteAllText(OutputFile, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            LocalMarkupPages = pendingFiles.ToArray();
            return true;
        }
        catch (Exception ex)
        {
            Log.LogError("WxsgMergeMarkupReferences: {0}", ex.Message);
            return false;
        }
    }

    private string[]? ReadNativeReferences()
    {
        try
        {
            return File.ReadAllLines(NativeReferenceFile, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static Dictionary<string, ITaskItem> IndexItems(ITaskItem[] items)
    {
        var result = new Dictionary<string, ITaskItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items ?? Array.Empty<ITaskItem>())
        {
            var path = GetFullPath(item);
            if (!result.ContainsKey(path))
                result.Add(path, item);
        }

        return result;
    }

    private ReferenceEntry ParseEntry(string serialized, int lineNumber)
    {
        var fields = serialized.Split(';');
        if (fields.Length != 3 || fields[0].Length < 2 ||
            (fields[0][0] != 'T' && fields[0][0] != 'F'))
        {
            throw new FormatException("Invalid WPF markup reference at '" + NativeReferenceFile +
                                      "', line " + lineNumber + ".");
        }

        var path = Path.GetFullPath(fields[0].Substring(1));
        return new ReferenceEntry(path, serialized, fields[1], fields[2], fields[0][0] == 'T', null);
    }

    private static ReferenceEntry CreateDeferredEntry(ITaskItem source)
    {
        var path = GetFullPath(source);
        var link = source.GetMetadata("Link") ?? string.Empty;
        var logicalName = source.GetMetadata("LogicalName") ?? string.Empty;
        var localizableText = source.GetMetadata("Localizable");
        var localizable = false;
        if (!string.IsNullOrEmpty(localizableText) && !bool.TryParse(localizableText, out localizable))
            throw new FormatException("Invalid Localizable metadata on '" + source.ItemSpec + "': '" + localizableText + "'.");

        ValidateField(path, source.ItemSpec);
        ValidateField(link, source.ItemSpec);
        ValidateField(logicalName, source.ItemSpec);
        var serialized = (localizable ? "T" : "F") + path + ";" + link + ";" + logicalName;
        return new ReferenceEntry(path, serialized, link, logicalName, localizable, null).WithSource(source, "Page");
    }

    private static string GetFullPath(ITaskItem item)
    {
        var path = item.GetMetadata("FullPath");
        if (string.IsNullOrEmpty(path))
            path = item.ItemSpec;
        return Path.GetFullPath(path);
    }

    private static void ValidateField(string value, string itemSpec)
    {
        if (value.IndexOfAny(new[] { ';', '\r', '\n' }) >= 0)
            throw new FormatException("Markup reference metadata on '" + itemSpec + "' contains a semicolon or newline, which WPF cannot serialize.");
    }

    private sealed class ReferenceEntry
    {
        internal ReferenceEntry(string fullPath, string serialized, string link, string logicalName,
            bool localizable, ITaskItem? item)
        {
            FullPath = fullPath;
            Serialized = serialized;
            Link = link;
            LogicalName = logicalName;
            Localizable = localizable;
            Item = item;
        }

        internal string FullPath { get; }
        internal string Serialized { get; }
        private string Link { get; }
        private string LogicalName { get; }
        private bool Localizable { get; }
        internal ITaskItem? Item { get; }

        internal ReferenceEntry WithSource(ITaskItem source, string sourceItemGroup)
        {
            var item = new TaskItem(source);
            item.ItemSpec = FullPath;
            item.SetMetadata("Link", Link);
            item.SetMetadata("LogicalName", LogicalName);
            item.SetMetadata("Localizable", Localizable ? "True" : "False");
            item.SetMetadata("SourceItemGroup", sourceItemGroup);
            return new ReferenceEntry(FullPath, Serialized, Link, LogicalName, Localizable, item);
        }
    }
}
