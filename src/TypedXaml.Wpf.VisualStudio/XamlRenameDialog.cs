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
    internal XamlRenameDialog(string property, Func<string, CancellationToken, Task<string>> preview)
    {
        Title = $"Preview XAML rename for '{property}'";
        Width = 800;
        Height = 420;
        MinWidth = 440;
        MinHeight = 240;
        var lifetime = new CancellationTokenSource();
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        Content = CreateContent(property, preview, lifetime.Token);
    }

    internal static DockPanel CreateContent(string property, Func<string, CancellationToken, Task<string>> preview,
        CancellationToken token)
    {
        var layout = new DockPanel { Margin = new Thickness(16) };
        var fields = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var name = new TextBox { Text = property, VerticalContentAlignment = VerticalAlignment.Center };
        var run = new Button { Content = "_Preview", IsDefault = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var close = new Button { Content = "_Close", IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        var output = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8), AcceptsReturn = true };
        AutomationProperties.SetName(output, "XAML rename preview");
        DockPanel.SetDock(run, Dock.Right);
        fields.Children.Add(run);
        fields.Children.Add(new Label { Content = "_New property name", Target = name });
        fields.Children.Add(name);
        DockPanel.SetDock(fields, Dock.Top);
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(fields);
        layout.Children.Add(close);
        layout.Children.Add(output);
        layout.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        name.TextChanged += (_, _) => Reset();
        run.Click += (_, _) => PreviewAsync().Forget();
        Reset();
        return layout;

        async Task PreviewAsync()
        {
            run.IsEnabled = name.IsEnabled = false;
            output.Text = "Checking XAML references…";
            try
            {
                var text = await preview(name.Text, token);
                if (!token.IsCancellationRequested) output.Text = text;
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
            }
        }

        void Reset()
        {
            run.IsEnabled = !string.IsNullOrWhiteSpace(name.Text) && name.Text != property;
            output.Text = "Enter a new property name to preview XAML references. No files will be changed.";
        }
    }
}
