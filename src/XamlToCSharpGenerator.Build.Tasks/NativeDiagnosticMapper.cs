using System;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.Build.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Maps only proven lexical spans from a complete Native publication.</summary>
internal sealed class NativeDiagnosticMapper
{
    private readonly string projectDirectory;

    internal NativeDiagnosticMapper(string projectDirectory)
    {
        this.projectDirectory = Path.GetFullPath(projectDirectory);
    }

    internal BuildErrorEventArgs MapError(BuildErrorEventArgs error)
    {
        if (!TryMap(error.File, error.LineNumber, error.ColumnNumber,
                error.EndLineNumber, error.EndColumnNumber, error.Code == "MC3074", out var location)) return error;
        return new BuildErrorEventArgs(error.Subcategory, error.Code, location.File,
            location.Line, location.Column, location.EndLine, location.EndColumn,
            error.Message, error.HelpKeyword, error.SenderName, error.HelpLink, error.Timestamp,
            Array.Empty<object>())
        {
            BuildEventContext = error.BuildEventContext,
            ProjectFile = error.ProjectFile
        };
    }

    internal BuildWarningEventArgs MapWarning(BuildWarningEventArgs warning)
    {
        if (!TryMap(warning.File, warning.LineNumber, warning.ColumnNumber,
                warning.EndLineNumber, warning.EndColumnNumber, false, out var location)) return warning;
        return new BuildWarningEventArgs(warning.Subcategory, warning.Code, location.File,
            location.Line, location.Column, location.EndLine, location.EndColumn,
            warning.Message, warning.HelpKeyword, warning.SenderName, warning.HelpLink, warning.Timestamp,
            Array.Empty<object>())
        {
            BuildEventContext = warning.BuildEventContext,
            ProjectFile = warning.ProjectFile
        };
    }

    private bool TryMap(string file, int line, int column, int endLine, int endColumn,
        bool allowElementNameStart, out Location location)
    {
        location = default;
        if (string.IsNullOrWhiteSpace(file) || line <= 0 || column <= 0) return false;
        try
        {
            var path = file;
            if (Uri.TryCreate(file, UriKind.Absolute, out var uri) && uri.IsFile)
                path = uri.LocalPath;
            path = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(projectDirectory, path));

            // Only the publisher's exact private role layout can supply a map.
            // Ordinary/unselected XAML and unrelated generated files pass through.
            var prepared = new DirectoryInfo(Path.GetDirectoryName(path)!);
            var objectDirectory = prepared.Parent;
            var objects = objectDirectory?.Parent;
            var content = objects?.Parent;
            var wxsg = content?.Parent;
            if (!prepared.Name.Equals("prepared", StringComparison.OrdinalIgnoreCase)
                || objects?.Name != "objects" || content?.Name != "native-content"
                || wxsg?.Name != "wxsg" || wxsg.Parent is null
                || !IsObjectId(objectDirectory!.Name)
                || !Path.GetFileName(path).StartsWith("view_", StringComparison.Ordinal)
                || !Path.GetExtension(path).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                return false;

            var store = new NativePublicationStore(wxsg.Parent.FullName);
            var publication = store.ReadCurrent();
            if (publication is null) return false;
            var pages = publication.Document.SelectNodes("/NativeOutputs/Page")!.Cast<XmlElement>()
                .Where(page => string.Equals(page.GetAttribute("Path"), path, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (pages.Length != 1
                || !NativeXamlSourceMap.TryParse(pages[0].GetAttribute("SourceMap"), out var map)
                || map is null
                || !string.Equals(map.OriginalPath, pages[0].GetAttribute("OriginalPath"), StringComparison.OrdinalIgnoreCase))
                return false;

            var originalText = NativeInputFile.ReadAllText(map.OriginalPath);
            var preparedText = File.ReadAllText(path);
            if (!map.TryMap(originalText, preparedText, line, column, out var originalLine, out var originalColumn) &&
                !(allowElementNameStart && map.TryMapElementNameStart(originalText, preparedText, line, column,
                    out originalLine, out originalColumn)))
                return false;
            var mappedEndLine = 0;
            var mappedEndColumn = 0;
            if (endLine > 0 && endColumn > 0)
                map.TryMap(originalText, preparedText, endLine, endColumn, out mappedEndLine, out mappedEndColumn);
            location = new Location(map.OriginalPath, originalLine, originalColumn, mappedEndLine, mappedEndColumn);
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                   or XmlException or ArgumentException or InvalidOperationException or FormatException
                   or System.Security.SecurityException)
        {
            // Diagnostic enrichment must never suppress or replace a stock error.
            return false;
        }
    }

    private static bool IsObjectId(string value)
    {
        if (value.Length is not (24 or 57)) return false;
        if (value.Length == 57 && value[24] != '_') return false;
        for (var index = 0; index < value.Length; index++)
            if (index != 24 && !Uri.IsHexDigit(value[index])) return false;
        return true;
    }

    private readonly struct Location
    {
        internal Location(string file, int line, int column, int endLine, int endColumn)
        {
            File = file; Line = line; Column = column; EndLine = endLine; EndColumn = endColumn;
        }
        internal string File { get; }
        internal int Line { get; }
        internal int Column { get; }
        internal int EndLine { get; }
        internal int EndColumn { get; }
    }
}
