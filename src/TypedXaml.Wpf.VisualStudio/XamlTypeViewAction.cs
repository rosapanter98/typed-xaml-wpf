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

internal sealed class XamlTypeViewAction : ISuggestedAction
{
    private readonly WpfViewMigration plan;
    private readonly Func<XamlTypeViewAction, CancellationToken, Task> invoke;
    private readonly string summary;
    private readonly string changes;

    private XamlTypeViewAction(WpfViewMigration plan, Func<XamlTypeViewAction, CancellationToken, Task> invoke)
    {
        this.plan = plan;
        this.invoke = invoke;
        summary = $"{plan.Changes} {(plan.Changes == 1 ? "binding" : "bindings")} to convert · {plan.Kept.Length} to keep in WPF";
        var errors = plan.Kept.Count(item => item.PossibleError);
        if (errors != 0) summary += $" ({errors} possible {(errors == 1 ? "error" : "errors")})";
        changes = Describe(plan);
    }

    internal WpfBindingMigrationQuickFix Fix => plan.Fix;
    internal bool AgreesWith(XamlTypeViewAction other) => plan.AgreesWith(other.plan);
    internal string Preview => $"{plan.Model}\n{summary}\n\n{changes}";

    // The editor probes for actions as the caret moves. Only analyze the whole
    // view at a likely root header. The parser checks the exact opening span.
    internal static bool IsCandidate(string line) =>
        line.Contains("<UserControl") || line.Contains("<Window") || line.Contains("<Page") ||
        line.Contains(":Class") || line.Contains(":DataContext") || line.Contains("DataType");

    internal static async Task<XamlTypeViewAction?> FindAsync(IReadOnlyCollection<Project> projects,
        IReadOnlyCollection<string> owners, string path, string text, TextSpan selection,
        Func<XamlTypeViewAction, CancellationToken, Task> invoke, CancellationToken token)
    {
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;
        WpfViewMigration? agreed = null;
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            if (!XamlBindingQuickFixProvider.SupportsEditor37(project)) return null;
            var selected = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token)
                .ConfigureAwait(false);
            if (selected is not { Dictionary: false } page) return null;
            var globals = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
            var direct = WpfNativeDesignTimeOptions.IsTrue(globals, "TypedXamlDirectBindings");
            var candidate = WpfViewMigration.Create(page.Input, page.Compilation, selection, page.Options,
                XamlBindingQuickFixProvider.UsesImplicitProperties(project),
                XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token, direct,
                direct && WpfNativeDesignTimeOptions.IsTrue(globals, "TypedXamlDirectTwoWayBindings"));
            if (candidate is null || agreed is not null && !candidate.AgreesWith(agreed)) return null;
            agreed = candidate;
        }
        return agreed is null ? null : new XamlTypeViewAction(agreed, invoke);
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
        var panel = new DockPanel { Margin = new Thickness(16) };
        var heading = new TextBlock
        {
            Text = summary, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
            FontSize = 16, Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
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
        if (plan.AddsScope)
        {
            var notice = new TextBlock
            {
                Text = "This type comes from designer data. Adding the type declaration leaves DataContext unchanged.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
            };
            DockPanel.SetDock(notice, Dock.Bottom);
            panel.Children.Add(notice);
        }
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
