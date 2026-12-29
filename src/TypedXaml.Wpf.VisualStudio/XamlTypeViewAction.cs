using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Generator;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed partial class XamlTypeViewAction : ISuggestedAction
{
    private readonly WpfViewMigration? migration;
    private readonly IReadOnlyList<Compilation>? modelOwners;
    private readonly Func<XamlTypeViewAction, CancellationToken, Task> invoke;
    private readonly string summary;
    private readonly string changes;

    private XamlTypeViewAction(WpfViewMigration plan, Func<XamlTypeViewAction, CancellationToken, Task> invoke,
        string? selectedModel)
    {
        migration = plan;
        SelectedModel = selectedModel;
        this.invoke = invoke;
        summary = $"{plan.Changes} {(plan.Changes == 1 ? "binding" : "bindings")} to convert · {plan.Kept.Length} to keep in WPF";
        var errors = plan.Kept.Count(item => item.PossibleError);
        if (errors != 0) summary += $" ({errors} possible {(errors == 1 ? "error" : "errors")})";
        changes = Describe(plan);
    }

    private XamlTypeViewAction(IReadOnlyList<Compilation> owners, Func<XamlTypeViewAction, CancellationToken, Task> invoke)
    {
        modelOwners = owners;
        this.invoke = invoke;
        summary = "Choose the runtime DataContext to preview binding conversions.";
        changes = "";
    }

    internal string? SelectedModel { get; }
    internal bool NeedsChoice => modelOwners is not null;
    internal WpfBindingMigrationQuickFix Fix => migration?.Fix ?? throw new InvalidOperationException("Select a model first.");
    internal bool AgreesWith(XamlTypeViewAction other) => SelectedModel == other.SelectedModel &&
        migration is not null && other.migration is not null && migration.AgreesWith(other.migration);
    internal string Preview => migration is null ? summary : $"{migration.Model}\n{migration.Evidence}\n{summary}\n\n{changes}";

    // The editor probes for actions as the caret moves. Only analyze the whole
    // view at a likely root header. The parser checks the exact opening span.
    internal static bool IsCandidate(string line) =>
        line.Contains("<UserControl") || line.Contains("<Window") || line.Contains("<Page") ||
        line.Contains(":Class") || line.Contains(":DataContext") || line.Contains("DataType");

    internal static async Task<XamlTypeViewAction?> FindAsync(IReadOnlyCollection<Project> projects,
        IReadOnlyCollection<string> owners, string path, string text, TextSpan selection,
        Func<XamlTypeViewAction, CancellationToken, Task> invoke, CancellationToken token, string? selectedModel = null)
    {
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;
        WpfViewMigration? agreed = null;
        var discoverModel = projects.All(XamlBindingQuickFixProvider.SupportsEditor38);
        var modelOwners = new List<Compilation>();
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            if (!XamlBindingQuickFixProvider.SupportsEditor37(project)) return null;
            var selected = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token)
                .ConfigureAwait(false);
            if (selected is not { Dictionary: false } page) return null;
            var globals = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
            var direct = WpfNativeDesignTimeOptions.IsTrue(globals, "TypedXamlDirectBindings");
            var candidate = WpfViewMigration.Analyze(page.Input, page.Compilation, selection, page.Options,
                XamlBindingQuickFixProvider.UsesImplicitProperties(project),
                XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token, direct,
                direct && WpfNativeDesignTimeOptions.IsTrue(globals, "TypedXamlDirectTwoWayBindings"),
                discoverModel, selectedModel, out var needsChoice);
            if (needsChoice && agreed is null)
            {
                modelOwners.Add(page.Compilation);
                continue;
            }
            if (candidate is null || modelOwners.Count > 0 || agreed is not null && !candidate.AgreesWith(agreed)) return null;
            agreed = candidate;
        }
        if (modelOwners.Count > 0) return new XamlTypeViewAction(modelOwners, invoke);
        return agreed is null ? null : new XamlTypeViewAction(agreed, invoke, selectedModel);
    }

    private static string Describe(WpfViewMigration plan)
    {
        var lines = SourceText.From(plan.Fix.SourceSnapshot).Lines;
        var output = new StringBuilder();
        foreach (var edit in plan.Fix.Edits)
        {
            if (edit.OldText.Length == 0)
            {
                output.Append("+  ").AppendLine(edit.NewText.TrimStart());
                continue;
            }
            var location = lines.GetLinePosition(edit.Start);
            output.AppendLine().Append("Line ").Append(location.Line + 1).Append(", column ").AppendLine((location.Character + 1).ToString());
            output.Append("−  ").AppendLine(edit.OldText).Append("+  ").AppendLine(edit.NewText);
        }
        if (!plan.Kept.IsEmpty) output.AppendLine().AppendLine("Keep in WPF");
        foreach (var item in plan.Kept.OrderByDescending(entry => entry.PossibleError))
            output.Append("Line ").Append(item.Line).Append(", column ").Append(item.Column).Append("  ")
                .Append(item.PossibleError ? "Check path — " : "")
                .Append(item.Path.Length == 0 ? "Binding" : item.Path).Append(" — ").AppendLine(item.Reason);
        return output.ToString().Trim();
    }

    internal bool Confirm(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var dialog = new PreviewWindow
        {
            Title = "Type this view — " + Path.GetFileName(path),
            Width = 760, Height = 530, MinWidth = 430, MinHeight = 320
        };
        dialog.Content = CreateContent(() => dialog.DialogResult = true);
        return dialog.ShowModal() == true;
    }

    private sealed class PreviewWindow : DialogWindow { }

    internal DockPanel CreateContent(Action accept)
    {
        var plan = migration ?? throw new InvalidOperationException("Select a model before reviewing edits.");
        var panel = new DockPanel { Margin = new Thickness(16) };
        var heading = new TextBlock
        {
            Text = summary, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
            FontSize = 16, Margin = new Thickness(0, 0, 0, 4)
        };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var evidence = new TextBlock
        {
            Text = plan.Evidence + (plan.AddsScope ? "\nThe declaration leaves DataContext unchanged." : ""),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(evidence, Dock.Top);
        panel.Children.Add(evidence);
        var apply = new Button
        {
            Content = "_Apply to view", IsEnabled = false, IsDefault = true,
            MinWidth = 114, Padding = new Thickness(10, 4, 10, 4)
        };
        var cancel = new Button
        {
            Content = "_Cancel", IsCancel = true, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(apply, Dock.Right);
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        buttons.Children.Add(new TextBlock
        {
            Text = "Edits stay unsaved. Undo once to restore the view.",
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        });
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var prompt = $"I confirm the runtime DataContext is {plan.Model}.";
        var confirm = new CheckBox
        {
            Content = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 12, 0, 0)
        };
        AutomationProperties.SetName(confirm, prompt);
        confirm.Checked += (_, _) => apply.IsEnabled = true;
        confirm.Unchecked += (_, _) => apply.IsEnabled = false;
        apply.Click += (_, _) => { if (confirm.IsChecked == true) accept(); };
        DockPanel.SetDock(confirm, Dock.Bottom);
        panel.Children.Add(confirm);
        var diff = new TextBox
        {
            Text = changes, FontFamily = new FontFamily("Consolas"), FontSize = 13, IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(diff, "XAML changes and bindings that stay in WPF");
        panel.Children.Add(diff);
        return panel;
    }

    public string DisplayText => "Type this view…";
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => false;
    public bool HasPreview => true;
    public Task<object?> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object?>(Preview);
    public Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>?>(null);
    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(() => invoke(this, cancellationToken));
    public bool TryGetTelemetryId(out Guid telemetryId) { telemetryId = Guid.Empty; return false; }
    public void Dispose() { }
}
