using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlProjectOwnership
{
    // Only the VS project-system query requires the UI thread. Walk the immutable
    // Roslyn solution on the worker that will analyze the selected projects.
    internal static Project[] Contexts(Solution solution, IReadOnlyCollection<string> owners, CancellationToken token)
    {
        var contexts = new List<Project>();
        foreach (var project in solution.Projects)
        {
            token.ThrowIfCancellationRequested();
            if (project.Language != LanguageNames.CSharp) continue;
            foreach (var owner in owners)
            {
                if (!XamlEditorDiagnostics.PathsEqual(project.FilePath, owner)) continue;
                contexts.Add(project);
                break;
            }
        }
        return contexts.ToArray();
    }

    // A linked XAML buffer is shared by its loaded owners. Ask the project systems
    // for membership so linked Page items are not inferred from directory layout.
    internal static IReadOnlyCollection<string>? FindOwners(IVsSolution solution, string filePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            if (!IsAbsoluteFilePath(filePath))
                return null;

            var moniker = Path.GetFullPath(filePath);
            var projectType = Guid.Empty;
            if (solution.GetProjectEnum((uint)__VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref projectType, out var projects) < 0 ||
                projects is null)
                return null;

            var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entry = new IVsHierarchy[1];
            var priority = new VSDOCUMENTPRIORITY[1];

            while (true)
            {
                var status = projects.Next(1, entry, out var fetched);
                if (status == VSConstants.S_FALSE && fetched == 0)
                    return owners.Count == 0 ? null : owners;

                if (status != VSConstants.S_OK || fetched != 1 || entry[0] is not { } hierarchy)
                    return null;

                if (IsSolutionFolder(hierarchy))
                    continue;

                // Other project types, such as setup or database projects, may not answer
                // file queries. Only a C# project can own a Typed XAML view.
                if (hierarchy is not IVsProject project ||
                    project.GetMkDocument(VSConstants.VSITEMID_ROOT, out var projectPath) < 0 ||
                    !IsAbsoluteFilePath(projectPath) ||
                    !string.Equals(Path.GetExtension(projectPath), ".csproj", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (project.IsDocumentInProject(moniker, out var found, priority, out var itemId) < 0)
                    return null;

                if (found == 0)
                    continue;

                if (itemId == VSConstants.VSITEMID_NIL)
                    return null;

                owners.Add(Path.GetFullPath(projectPath));
            }
        }
        catch (Exception error) when (error is COMException or ArgumentException or IOException or NotSupportedException or System.Security.SecurityException)
        {
            // Project systems can become unavailable during solution load or close.
            return null;
        }
    }

    private static bool IsSolutionFolder(IVsHierarchy hierarchy)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        return hierarchy.GetGuidProperty(VSConstants.VSITEMID_ROOT, (int)__VSHPROPID.VSHPROPID_TypeGuid, out var type) >= 0 &&
            type == VSConstants.CLSID.SolutionFolderProject_guid ||
            hierarchy is IPersistFileFormat persistence && persistence.GetClassID(out var classId) >= 0 &&
            classId == VSConstants.CLSID.SolutionFolderProject_guid;
    }

    private static bool IsAbsoluteFilePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var root = Path.GetPathRoot(path);
        return root is { Length: > 2 } &&
            (root[1] == ':' || root.StartsWith(@"\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal));
    }
}
