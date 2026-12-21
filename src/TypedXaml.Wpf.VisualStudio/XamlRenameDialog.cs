using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Threading;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlRenameDialog : DialogWindow
{
    internal XamlRenamePlan? SelectedPlan { get; private set; }

    internal XamlRenameDialog(string property, Func<string, CancellationToken, Task<XamlRenamePlan>> preview)
    {
        Title = $"Rename in C# and XAML for '{property}'";
        Width = 800;
        Height = 420;
        MinWidth = 440;
        MinHeight = 240;
        var lifetime = new CancellationTokenSource();
        var closed = false;
        var activePreviews = 0;
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            if (activePreviews == 0) lifetime.Dispose();
        };
        Content = CreateContent(property, preview, lifetime.Token, plan =>
        {
            SelectedPlan = plan;
            DialogResult = true;
        },
        onPreviewStart: () => activePreviews++,
        onPreviewEnd: () =>
        {
            activePreviews--;
            if (closed && activePreviews == 0) lifetime.Dispose();
        });
    }

    internal static DockPanel CreateContent(string property, Func<string, CancellationToken, Task<XamlRenamePlan>> preview,
        CancellationToken token, Action<XamlRenamePlan> accept, Action? onPreviewStart = null, Action? onPreviewEnd = null)
    {
        var layout = new DockPanel { Margin = new Thickness(16) };
        var fields = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var name = new TextBox { Text = property, VerticalContentAlignment = VerticalAlignment.Center };
        var run = new Button { Content = "_Preview", IsDefault = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        XamlRenamePlan? current = null;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var apply = new Button { Content = "_Apply rename", MinWidth = 114, Margin = new Thickness(0, 12, 8, 0),
            IsEnabled = false, ToolTip = "Apply to open editor buffers. Undo once to restore all edits." };
        var close = new Button { Content = "_Close", IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        var output = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8), AcceptsReturn = true };
        AutomationProperties.SetName(output, "C# and XAML rename preview");
        DockPanel.SetDock(run, Dock.Right);
        fields.Children.Add(run);
        fields.Children.Add(new Label { Content = "_New property name", Target = name });
        fields.Children.Add(name);
        DockPanel.SetDock(fields, Dock.Top);
        actions.Children.Add(apply);
        actions.Children.Add(close);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(fields);
        layout.Children.Add(actions);
        layout.Children.Add(output);
        layout.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        name.TextChanged += (_, _) => Reset();
        apply.Click += (_, _) => { if (current is { CanApply: true }) accept(current); };
        run.Click += (_, _) => PreviewAsync().Forget();
        Reset();
        return layout;

        async Task PreviewAsync()
        {
            onPreviewStart?.Invoke();
            run.IsEnabled = name.IsEnabled = false;
            current = null;
            apply.IsEnabled = false;
            output.Text = "Checking C# and XAML references…";
            try
            {
                var result = await preview(name.Text, token);
                if (token.IsCancellationRequested) return;
                current = result;
                output.Text = result.Preview;
                apply.IsEnabled = result.CanApply;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                Trace.TraceWarning("Typed XAML rename preview failed: {0}", error);
                if (!token.IsCancellationRequested) output.Text = "Could not preview this rename. Reopen the Quick Action.";
            }
            finally
            {
                if (!token.IsCancellationRequested) run.IsEnabled = name.IsEnabled = true;
                onPreviewEnd?.Invoke();
            }
        }

        void Reset()
        {
            run.IsEnabled = !string.IsNullOrWhiteSpace(name.Text) && name.Text != property;
            current = null;
            apply.IsEnabled = false;
            output.Text = "Preview changes in C# and XAML. Apply edits the open files without saving them. Undo once to restore all edits.";
        }
    }
}
