using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.VisualStudio;

// All edits are relative to the exact snapshots used for the preview. No workspace
// mutation occurs here. The VS editor owns the linked undo and the eventual save.
internal sealed class XamlRenamePlan
{
    internal sealed class FileEdit(string path, SourceText before, ImmutableArray<TextChange> changes)
    {
        internal string Path { get; } = path;
        internal SourceText Before { get; } = before;
        internal ImmutableArray<TextChange> Changes { get; } = changes;
        internal SourceText After { get; } = before.WithChanges(changes);
    }

    internal string Preview { get; }
    internal ImmutableArray<FileEdit> Files { get; }
    internal bool CanApply => !Files.IsDefaultOrEmpty;

    internal XamlRenamePlan(string preview, ImmutableArray<FileEdit> files = default)
    {
        Preview = preview;
        Files = files;
    }

    internal static async Task<XamlRenamePlan> CreateAsync(
        ImmutableArray<XamlBindingNavigation.Search> declarations,
        ImmutableArray<XamlBindingNavigation.Search> consumers, IReadOnlyDictionary<string, SourceText?> open,
        string name, CancellationToken token)
    {
        if (declarations.IsDefaultOrEmpty || consumers.IsDefaultOrEmpty)
            return new("Load the model and its consuming WPF projects before renaming.");
        var origin = declarations[0];
        var solution = origin.Project.Solution;
        var property = origin.Property;
        var oldName = property.Name;
        foreach (var declaration in declarations)
        {
            if (WpfBindingRenameService.ValidatePropertyRename(declaration.Property, name, declaration.Compilation) is { } error)
                return new(error);
            if (declaration.Property.Name != oldName || name == oldName)
                return new("Select one property and enter a different name.");
        }

        if (property.ContainingType.TypeParameters.Any(parameter => parameter.Name == name))
            return new("A type parameter already has that name.");

        var xaml = new List<FileEdit>();
        var preview = XamlRenamePreview.Create(consumers, open, name, token, xaml);
        if (xaml.Count == 0) return new(preview);
        if (property.IsVirtual || property.IsOverride || property.IsAbstract ||
            property.ContainingType.AllInterfaces.Any(contract => contract.GetMembers(oldName).Any(member =>
                SymbolEqualityComparer.Default.Equals(property.ContainingType.FindImplementationForInterfaceMember(member), property))))
            return new(preview + "\nReview inherited contracts in the C# rename tool first.");

        var renamed = await Renamer.RenameSymbolAsync(solution, property,
            new SymbolRenameOptions(false, false, false, false), name, token).ConfigureAwait(false);
        var files = new Dictionary<string, FileEdit>(StringComparer.OrdinalIgnoreCase);
        var report = new StringBuilder();
        foreach (var changes in renamed.GetChanges(solution).GetProjectChanges())
        {
            foreach (var id in changes.GetChangedDocuments())
            {
                token.ThrowIfCancellationRequested();
                var original = solution.GetDocument(id)!;
                var updated = renamed.GetDocument(id)!;
                if (original.FilePath is not { } path || !Path.IsPathRooted(path) ||
                    original.Project.Language != LanguageNames.CSharp)
                    return new("A reference is outside the supported C# project files.");
                var before = await original.GetTextAsync(token).ConfigureAwait(false);
                var after = await updated.GetTextAsync(token).ConfigureAwait(false);
                if (before.ContentEquals(after)) continue;
                path = Path.GetFullPath(path);
                if (files.TryGetValue(path, out var existing))
                {
                    if (!before.ContentEquals(existing.Before) || !after.ContentEquals(existing.After))
                        return new("C# targets disagree on " + path);
                    continue;
                }

                // Restrict apply to identifier replacement. Conflict resolution that adds
                // qualifications or changes other tokens needs the full C# rename UI.
                var root = await original.GetSyntaxRootAsync(token).ConfigureAwait(false);
                var revised = await updated.GetSyntaxRootAsync(token).ConfigureAwait(false);
                if (root is null || revised is null) return new("The C# syntax tree is unavailable.");
                if (revised.GetAnnotatedNodesAndTokens(Microsoft.CodeAnalysis.CodeActions.ConflictAnnotation.Kind).Any())
                    return Conflict(path);
                var edits = ImmutableArray.CreateBuilder<TextChange>();
                using var other = revised.DescendantTokens().GetEnumerator();
                foreach (var item in root.DescendantTokens())
                {
                    token.ThrowIfCancellationRequested();
                    if (!other.MoveNext()) return Conflict(path);
                    if (item.Text == other.Current.Text) continue;
                    if (!item.IsKind(SyntaxKind.IdentifierToken) || item.ValueText != oldName ||
                        !other.Current.IsKind(SyntaxKind.IdentifierToken) || other.Current.ValueText != name)
                        return Conflict(path);
                    edits.Add(new TextChange(item.Span, other.Current.Text));
                }
                var file = new FileEdit(path, before, edits.ToImmutable());
                if (other.MoveNext() || !file.After.ContentEquals(after)) return Conflict(path);
                foreach (var linked in solution.GetDocumentIdsWithFilePath(path))
                {
                    var context = renamed.GetDocument(linked);
                    if (context?.Project.Language == LanguageNames.CSharp &&
                        !(await context.GetTextAsync(token).ConfigureAwait(false)).ContentEquals(after))
                        return new("C# targets disagree on " + path);
                }
                files.Add(path, file);
                foreach (var edit in file.Changes)
                {
                    var position = before.Lines.GetLinePosition(edit.Span.Start);
                    report.AppendLine($"{path}({position.Line + 1},{position.Character + 1})  {oldName} → {name}");
                }
            }
        }
        if (files.Count == 0 || declarations.Any(declaration =>
            declaration.Property.Locations.FirstOrDefault() is not { SourceTree: { } tree } location ||
            string.IsNullOrEmpty(tree.FilePath) || !Path.IsPathRooted(tree.FilePath) ||
            !files.TryGetValue(Path.GetFullPath(tree.FilePath), out var edit) ||
            !edit.Changes.Any(change => change.Span == location.SourceSpan)))
            return new("Roslyn could not verify the declaration in every loaded project.");

        foreach (var page in xaml)
        {
            if (solution.Projects.Where(p => p.Language == LanguageNames.CSharp &&
                    !consumers.Any(c => c.Project.Id == p.Id))
                .Any(p => p.AnalyzerOptions.AdditionalFiles.Any(f => XamlEditorDiagnostics.PathsEqual(f.Path, page.Path))))
                return new("Another project also owns " + page.Path + ". Review the linked file first.");
            foreach (var consumer in consumers)
            {
                if (XamlBindingNavigation.Pages(consumer.Project).Any(f => XamlEditorDiagnostics.PathsEqual(f.Path, page.Path)) &&
                    !await VerifyBindingsAsync(renamed, consumer, page, name, token).ConfigureAwait(false))
                    return new("Could not verify the proposed bindings in " + page.Path + ". Review the rename manually.");
            }
            files.Add(page.Path, page);
        }
        return new XamlRenamePlan($"{files.Count} files · {files.Values.Sum(f => f.Changes.Length)} edits\n\n" +
            "C# declaration and references\n" + report + "\n" + preview, files.Values.ToImmutableArray());

        static XamlRenamePlan Conflict(string path) =>
            new("This rename requires conflict resolution in " + path + ". Use the C# rename tool first.");
    }

    // Renaming a base property can silently bind a derived receiver to a different
    // member. Prove each authored token resolves back to the same source declaration
    // in the proposed solution, including stock paths, before offering Apply.
    private static async Task<bool> VerifyBindingsAsync(Solution renamed, XamlBindingNavigation.Search search,
        FileEdit page, string name, CancellationToken token)
    {
        var project = renamed.GetProject(search.Project.Id)!;
        var context = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, page.Path,
            page.After.ToString(), token).ConfigureAwait(false);
        if (context is not { } current) return false;
        var owners = SymbolFinder.FindSimilarSymbols(search.Property.ContainingType, current.Compilation, token)
            .Where(type => type.ContainingAssembly.Identity.Equals(search.Property.ContainingAssembly.Identity))
            .Take(2).ToArray();
        if (owners.Length != 1) return false;
        var members = owners[0].GetMembers(name);
        if (members.Length != 1 || members[0] is not IPropertySymbol property ||
            property.DeclaringSyntaxReferences.Length != 1 ||
            !XamlEditorDiagnostics.PathsEqual(property.DeclaringSyntaxReferences[0].SyntaxTree.FilePath,
                search.Property.DeclaringSyntaxReferences[0].SyntaxTree.FilePath)) return false;
        var reverse = WpfBindingRenameService.PreviewPropertyRename(current.Input, current.Compilation,
            property, search.Property.Name, current.Options, XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token,
            XamlBindingQuickFixProvider.UsesImplicitProperties(project));
        var offset = 0;
        foreach (var edit in page.Changes)
        {
            var expected = new TextSpan(edit.Span.Start + offset, edit.NewText!.Length);
            if (!reverse.Any(c => c.Span == expected && c.NewText is not null)) return false;
            offset += expected.Length - edit.Span.Length;
        }
        return true;
    }
}
