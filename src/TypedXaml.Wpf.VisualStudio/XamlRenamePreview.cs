using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Binding;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlRenamePreview
{
    internal static string Create(ImmutableArray<XamlBindingNavigation.Search> searches,
        IReadOnlyDictionary<string, SourceText?> openPages, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var projects = searches.Select(search => search.Project).ToArray();
        var owners = projects.Select(project => project.FilePath ?? string.Empty)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners))
            return "Load every target framework to preview a rename.";
        foreach (var search in searches)
        {
            if (WpfBindingRenameService.ValidatePropertyRename(search.Property, name, search.Compilation) is { } error)
                return error;
        }

        var options = searches.ToDictionary(search => search, search =>
            XamlBindingQuickFixProvider.GetOptions(search.Project, search.Compilation, token));
        // Navigation can skip ambiguous paths. A rename must keep every participating target visible.
        var files = searches.SelectMany(search => search.Project.AnalyzerOptions.AdditionalFiles
            .Where(file => Path.IsPathRooted(file.Path) &&
                string.Equals(Path.GetExtension(file.Path), ".xaml", StringComparison.OrdinalIgnoreCase))
            .Select(file => (Search: search, File: file)))
            .GroupBy(pair => Path.GetFullPath(pair.File.Path), StringComparer.OrdinalIgnoreCase);
        var saved = new Dictionary<string, SourceText>(StringComparer.OrdinalIgnoreCase);
        var edits = new StringBuilder();
        var review = new StringBuilder();
        foreach (var file in files.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var path = file.Key;
            if (file.GroupBy(entry => entry.Search.Project.Id).Any(target => target.Count() > 1))
            {
                review.AppendLine($"{path} — A target includes this XAML file more than once.");
                continue;
            }
            var opened = openPages.TryGetValue(path, out var source);
            if (!opened) source = file.First().File.GetText(token);
            if (source is null)
            {
                review.AppendLine($"{path} — XAML text unavailable.");
                continue;
            }

            if (!opened)
            {
                if (file.Skip(1).Any(entry => entry.File.GetText(token)?.ContentEquals(source) != true))
                {
                    review.AppendLine($"{path} — Cannot verify the same XAML in every target.");
                    continue;
                }
                // A newer on-disk page can introduce the first occurrence of this property.
                saved.Add(path, source);
            }
            var markup = source.ToString();
            if (!XamlBindingNavigation.MayReference(markup, searches[0].Property.Name)) continue;
            var findings = new List<WpfBindingRenameCandidate>();
            foreach (var (search, additional) in file)
            {
                token.ThrowIfCancellationRequested();
                var project = search.Project;
                var metadata = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(additional);
                if (WpfNativeDesignTimeItem.Read(metadata, includeMigration: true) is not { } page ||
                    string.IsNullOrWhiteSpace(page.TargetPath) || options[search] is not { } settings)
                {
                    review.AppendLine($"{path} — Cannot verify the same XAML in every target.");
                    findings.Clear();
                    break;
                }
                var input = new XamlFileInput(path, page.TargetPath!, page.Application ? "ApplicationDefinition" : "Page", markup);
                var candidates = WpfBindingRenameService.PreviewPropertyRename(input, search.Compilation,
                    search.Property, name, settings, XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token);
                if (candidates.IsEmpty)
                {
                    var (document, diagnostics) = WpfBindingMigrationService.CreateParser(search.Compilation, settings).Parse(input);
                    if (document is not { IsValid: true } || diagnostics.Any(diagnostic => diagnostic.IsError))
                    {
                        review.AppendLine($"{path} — Fix XAML parse errors before previewing the rename.");
                        findings.Clear();
                        break;
                    }
                }
                findings.AddRange(candidates);
            }

            foreach (var group in findings.GroupBy(item => item.Span).OrderBy(group => group.Key.Start))
            {
                var first = group.First();
                var position = source.Lines.GetLinePosition(first.Span.Start);
                var location = $"{path}({position.Line + 1},{position.Character + 1}) [{first.Span.Start}..{first.Span.End})";
                var kind = first.IsStock ? $"Binding {first.DiagnosticId}" : "Typed";
                var reason = group.FirstOrDefault(item => item.Reason is not null);
                if (reason is { Reason: { } explanation })
                {
                    var id = reason.DiagnosticId is { } code ? code + " " : string.Empty;
                    review.AppendLine($"{location}  {first.OldText} — {id}{explanation}");
                }
                else if (first.NewText is null || group.Count() != file.Count() ||
                    group.Any(item => item.OldText != first.OldText || item.NewText != first.NewText ||
                        item.IsStock != first.IsStock) || source.ToString(first.Span) != first.OldText)
                    review.AppendLine($"{location}  {first.OldText} — Targets disagree on this reference.");
                else
                    edits.AppendLine($"{location}  {kind}  {first.OldText} → {first.NewText}");
            }
        }

        // A closed AdditionalFile may still reflect a previous disk version in the workspace.
        // Open buffers and the C# solution snapshot are checked by the caller after analysis.
        foreach (var file in saved)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(file.Key)) return $"{file.Key} no longer exists. Reopen the Quick Action.";
            using var stream = File.OpenRead(file.Key);
            if (!SourceText.From(stream).ContentEquals(file.Value))
                return $"{file.Key} changed on disk. Reopen the Quick Action.";
        }

        var result = new StringBuilder("Proposed XAML edits").AppendLine();
        if (edits.Length == 0) result.AppendLine("No verified references found.");
        else result.Append(edits);
        if (review.Length > 0) result.AppendLine().AppendLine("Needs review").Append(review);
        return result.ToString();
    }
}
