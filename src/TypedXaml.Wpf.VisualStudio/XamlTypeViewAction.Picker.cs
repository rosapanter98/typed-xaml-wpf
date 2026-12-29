using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed partial class XamlTypeViewAction
{
    internal string[] ModelChoices(CancellationToken token) =>
        modelOwners is null ? Array.Empty<string>() : WpfViewModelSource.Choices(modelOwners, token);

    internal string? ChooseModel(string path, string[] names, string? previous)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string? selected = null;
        var dialog = new PreviewWindow
        {
            Title = "Type this view — " + Path.GetFileName(path),
            Width = 580, Height = 400, MinWidth = 420, MinHeight = 320
        };
        dialog.Content = CreatePickerContent(names, previous, model =>
        {
            selected = model;
            dialog.DialogResult = true;
        });
        return dialog.ShowModal() == true ? selected : null;
    }

    internal DockPanel CreatePickerContent(string[] names, string? previous, Action<string> preview)
    {
        var panel = new DockPanel { Margin = new Thickness(16) };
        var heading = new TextBlock
        {
            Text = "Choose the runtime DataContext", TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold, FontSize = 16
        };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var help = new TextBlock
        {
            Text = previous is null
                ? "Select a model from the project or enter the full type name of a referenced model."
                : "No common, safe edits were found. Check the type name and its availability in all target frameworks.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10)
        };
        DockPanel.SetDock(help, Dock.Top);
        panel.Children.Add(help);
        var search = new TextBox { TabIndex = 0, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(search, "Filter models or enter a full type name");
        AutomationProperties.SetHelpText(search, help.Text);
        DockPanel.SetDock(search, Dock.Top);
        panel.Children.Add(search);
        var models = new ListBox { TabIndex = 1, ItemsSource = names, IsSynchronizedWithCurrentItem = false };
        AutomationProperties.SetName(models, "Accessible models");
        var review = new Button
        {
            Content = "_Preview changes", TabIndex = 2, IsEnabled = false, IsDefault = true,
            MinWidth = 126, Padding = new Thickness(10, 4, 10, 4)
        };
        var cancel = new Button
        {
            Content = "_Cancel", TabIndex = 3, IsCancel = true, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        buttons.Children.Add(review);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(models);

        string? Selection()
        {
            var text = models.SelectedItem as string ?? search.Text.Trim();
            if (text == previous) return null;
            return text.Contains(".") || names.Contains(text, StringComparer.Ordinal) ? text : null;
        }
        search.TextChanged += (_, _) =>
        {
            models.SelectedIndex = -1;
            var filter = search.Text.Trim();
            models.ItemsSource = filter.Length == 0 ? names :
                names.Where(name => name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            review.IsEnabled = Selection() is not null;
        };
        models.SelectionChanged += (_, _) => review.IsEnabled = Selection() is not null;
        review.Click += (_, _) => { if (Selection() is { } choice) preview(choice); };
        if (previous is not null)
        {
            search.Text = previous;
            search.SelectAll();
        }
        return panel;
    }
}
