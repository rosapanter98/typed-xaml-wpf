using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class SearchChecks
{
    internal static async Task Run()
    {
        var search = new SearchBox { ClearButtonText = "Fjern søket" };
        Input.SetHint(search, "Search by name or serial number");
        var query = new Query();
        search.SetBinding(TextBox.TextProperty, new Binding(nameof(Query.Text))
        {
            Source = query, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, Delay = 50
        });
        var password = new PasswordBox();
        const string hint = "Use the password associated with your organization's equipment checkout account.";
        Password.SetHint(password, hint);
        Password.SetCapsLockText(password, "Caps Lock er på");
        var theme = new Theme { Mode = PaletteMode.Dark };
        var panel = new StackPanel { Width = 240, Children = { search, password } };
        panel.Resources.MergedDictionaries.Add(theme);
        var window = new Window { Content = panel, ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight };
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var clear = Part<Button>(search, "PART_ClearButton");
            Require(!clear.IsVisible && AutomationProperties.GetHelpText(search) == Input.GetHint(search),
                "Empty search keeps the hint and hides the clear button");
            Require(Part<TextBlock>(search, "Help").Text == Input.GetHint(search), "Visible search hint");
            Require(search.Focus(), "Search focus");
            search.AppendText("l");
            search.AppendText("aser");
            Require(query.Writes.Count == 0, "Search binding honors the delay");
            await query.FirstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(query.Writes is ["laser"] && clear.IsVisible && AutomationProperties.GetName(clear) == "Fjern søket",
                "Rapid input produces one search and exposes a localized clear action");
            search.IsReadOnly = true;
            Require(!clear.IsVisible && !Escape(search) && search.Text == "laser", "Read-only queries stay intact");
            search.IsReadOnly = false;
            Require(Escape(search) && search.Text == "" && !Escape(search), "Escape clears once then reaches the dialog");

            var warning = Part<TextBlock>(password, "Warning");
            var help = Part<TextBlock>(password, "Help");
            Require(password.Focus(), "Password focus");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(warning.IsVisible == Keyboard.IsKeyToggled(Key.CapsLock) && warning.Text == "Caps Lock er på",
                $"Caps Lock {Keyboard.IsKeyToggled(Key.CapsLock)}, warning {warning.Visibility}, label '{warning.Text}'");
            Require(UIElementAutomationPeer.CreatePeerForElement(password)?.IsPassword() == true &&
                    AutomationProperties.GetHelpText(password) == hint && help.Text == hint &&
                    help.ActualHeight > 2 * help.FontSize, $"Password peer {UIElementAutomationPeer.CreatePeerForElement(password)?.IsPassword()}, automation hint {AutomationProperties.GetHelpText(password) == hint}, help {help.Text == hint}, height {help.ActualHeight}");
            Program.Render(panel, "search-password", scale: 2);
            search.AppendText("drill");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(search.IsKeyboardFocused && !warning.IsVisible && search.Text == "" &&
                    BindingOperations.IsDataBound(search, TextBox.TextProperty), "Clear restores editing without losing the binding");
            await query.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(query.Writes is ["laser", ""], "A pending query cannot win over clear");

            var original = search.Template;
            search.Template = null;
            search.ApplyTemplate();
            search.Template = original;
            search.ApplyTemplate();
            search.SetCurrentValue(TextBox.TextProperty, "camera");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(search.Text == "camera", "Retired clear button is detached");
            Part<Button>(search, "PART_ClearButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(search.Text == "" && BindingOperations.IsDataBound(search, TextBox.TextProperty),
                "Replacement clear button works and preserves the binding");

            theme.Mode = PaletteMode.HighContrast;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(search.Foreground == theme["Tx.Text"] && password.Foreground == theme["Tx.Text"],
                "Search and password follow scoped palette changes");
            AutomationProperties.SetHelpText(password, "Application help");
            Password.SetHint(password, "New hint");
            Require(AutomationProperties.GetHelpText(password) == "Application help", "Application help takes priority");
            var custom = new PasswordBox { Style = new Style(typeof(PasswordBox)) };
            var style = custom.Style;
            Password.SetHint(custom, hint);
            Require(custom.Style == style, "Password hint preserves an explicit style");
        }
        finally { window.Close(); }
    }

    private static bool Escape(SearchBox search)
    {
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        search.RaiseEvent(key);
        return key.Handled;
    }

    private static T Part<T>(Control control, string name) where T : FrameworkElement =>
        control.Template.FindName(name, control) as T ?? throw new InvalidOperationException(name);

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    private sealed class Query
    {
        public List<string> Writes { get; } = [];
        public TaskCompletionSource FirstUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cleared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Text
        {
            get => Writes.LastOrDefault() ?? "";
            set
            {
                Writes.Add(value);
                FirstUpdate.TrySetResult();
                if (value == "") Cleared.TrySetResult();
            }
        }
    }
}
