using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class ControlTextChecks
{
    private sealed class Translations : ResourceManager
    {
        public override string? GetString(string key, CultureInfo? culture) =>
            culture?.TwoLetterISOLanguageName != "nb" ? null : key switch
            {
                "Add" => "Legg til",
                "AddItem" => "Legg til element",
                "AddItemTip" => "Legg til element (Ctrl+N)",
                "Remove" => "Fjern",
                "ClearSearch" => "Tøm søk",
                "NoMatches" => "Ingen treff",
                "SearchSuggestions" => "Søk",
                "RemoveValue" => "Fjern {0}",
                "PageSummary" => "Side {0} av {1}",
                "Cancel" => "Avbryt",
                "OK" => "Godta",
                "Save" => "Lagre",
                _ => null
            };
    }

    private sealed class InvalidTranslations : ResourceManager
    {
        public override string? GetString(string key, CultureInfo? culture) => key switch
        {
            "PageSummary" => "{9}",
            "Add" => throw new InvalidOperationException("Non-string resource."),
            _ => " "
        };
    }

    internal static async Task Run()
    {
        var list = new CollectionEditor { ItemsSource = new List<string> { "Camera", "Tripod" } };
        var pages = new Pagination { TotalPages = 4, Page = 2, Margin = new Thickness(0, 10, 0, 0) };
        var overridden = new SearchBox { ClearButtonText = "Reset", Visibility = Visibility.Collapsed };
        var panel = new StackPanel { Children = { list, pages, overridden } };
        var control = new SearchBox();
        var content = new StackPanel { Children = { panel, control } };
        var window = new Window
        {
            Content = content, ShowInTaskbar = false, ShowActivated = false, Width = 420, Height = 370,
            Language = XmlLanguage.GetLanguage("nb-NO")
        };
        ControlText.SetSource(window, new Translations());
        panel.Language = XmlLanguage.GetLanguage("en-US");
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var add = (Button)list.Template.FindName("PART_Add", list);
            var remove = (Button)list.Template.FindName("PART_Remove", list);
            if (!Equals(add.Content, "Add") || pages.PageSummary != "Page 2 of 4" || control.ClearButtonText != "Tøm søk")
                throw new InvalidOperationException("A language scope leaked or a template did not pick up the window's translations.");

            panel.ClearValue(FrameworkElement.LanguageProperty);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!Equals(add.Content, "Legg til") || !Equals(remove.Content, "Fjern") ||
                AutomationProperties.GetName(add) != "Legg til element" || !Equals(add.ToolTip, "Legg til element (Ctrl+N)") ||
                pages.PageSummary != "Side 2 av 4" || overridden.ClearButtonText != "Reset")
                throw new InvalidOperationException("Template captions, tooltips and automation must follow Language and respect local overrides.");

            ControlText.SetSource(panel, null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!Equals(add.Content, "Add") || pages.PageSummary != "Page 2 of 4" || control.ClearButtonText != "Tøm søk")
                throw new InvalidOperationException("Clearing a local translation source should restore defaults only within that scope.");

            ControlText.SetSource(panel, new InvalidTranslations());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!Equals(add.Content, "Add") || !Equals(remove.Content, "Remove") || pages.PageSummary != "Page 2 of 4")
                throw new InvalidOperationException("Non-text, blank or malformed translations must fall back to the original label.");

            // The dialog is hosted in a second window. It must follow live
            // owner changes, retain explicit labels and release the owner on close.
            var dialog = new ContentDialog { Title = "Checkout", PrimaryText = "Reserve" };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var showing = dialog.ShowAsync(window, timeout.Token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            try
            {
                var cancel = (Button)dialog.Template.FindName("PART_Cancel", dialog);
                var confirm = (Button)dialog.Template.FindName("PART_Confirm", dialog);
                if (!Equals(cancel.Content, "Avbryt") || !Equals(confirm.Content, "Reserve"))
                    throw new InvalidOperationException("An owned dialog lost translations or overrode the app's caption.");
                window.Language = XmlLanguage.GetLanguage("en-US");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!Equals(cancel.Content, "Cancel") || !Equals(confirm.Content, "Reserve"))
                    throw new InvalidOperationException("An open dialog did not track its owner's language.");
            }
            finally
            {
                Window.GetWindow(dialog)?.Close();
                await showing;
            }

            var picker = new MultiSelectComboBox
            {
                IsSearchable = true, SearchText = "missing", ItemsSource = new[] { "Ada" },
                SelectedItems = new List<string> { "Ada" }
            };
            window.Content = picker;
            window.Language = XmlLanguage.GetLanguage("nb-NO");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            picker.IsDropDownOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var status = (TextBlock)picker.Template.FindName("PART_Status", picker);
            var query = (TextBox)picker.Template.FindName("PART_Search", picker);
            var chip = (Button)((Panel)picker.Template.FindName("PART_Chips", picker)).Children[0];
            if (status.Text != "Ingen treff" || AutomationProperties.GetName(query) != "Søk" ||
                AutomationProperties.GetName(chip) != "Fjern Ada")
                throw new InvalidOperationException("Search and remove actions must inherit their window's language.");
            ControlText.SetSource(picker, null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (status.Text != "No matches" || AutomationProperties.GetName(query) != "Search suggestions" ||
                AutomationProperties.GetName(chip) != "Remove Ada")
                throw new InvalidOperationException("An open popup cannot keep strings from a removed translation source.");
            picker.IsDropDownOpen = false;
        }
        finally { window.Close(); }
    }
}
