using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class StateChecks
{
    // The smoke harness runs on a private, non-input desktop.
    internal static async Task Run()
    {
        var editor = new TextBox { Text = "Sofia Ruiz", Padding = new Thickness(6) };
        var source = new CheckBox { IsChecked = true };
        var another = new TextBox { Text = "Portable scanner", Padding = new Thickness(6) };
        another.SetBinding(UIElement.IsEnabledProperty, new Binding("IsChecked") { Source = source });
        var outside = new Button { Content = "Outside" };
        var host = new Grid { Background = SystemColors.WindowBrush };
        var borrower = Field("Borrower", editor);
        var item = Field("Equipment", another);
        host.Children.Add(borrower);
        host.Children.Add(item);
        host.ColumnDefinitions.Add(new ColumnDefinition());
        host.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(item, 1);
        var page = new DockPanel();
        DockPanel.SetDock(outside, Dock.Bottom);
        page.Children.Add(outside);
        page.Children.Add(host);
        var window = new Window
        {
            Content = page, Width = 380, Height = 230, ShowInTaskbar = false,
            ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var retry = new Retry();
        State.SetRetryCommand(host, retry);
        State.SetError(host, "Could not load loans.");
        try
        {
            window.Show();
            window.Activate();
            await Pump();
            var overlay = host.Children.OfType<UserControl>().Single();
            var button = (Button)overlay.FindName("Retry");
            Check(AutomationProperties.GetName(overlay) == "Could not load loans." && button.IsVisible, "Initial error");
            Program.Render(host, "state-error");
            Check(overlay.ActualWidth == host.ActualWidth && overlay.ActualHeight == host.ActualHeight, "Overlay covers columns");
            Check(outside.Focus(), "Focus outside grid");
            State.SetLoadingText(host, "Reading loans");
            State.SetLoading(host, true);
            await Pump();
            Program.Render(host, "state-loading");
            Check(outside.IsKeyboardFocused && !button.IsVisible &&
                AutomationProperties.GetName(overlay) == "Reading loans", "Busy overrides the previous error without taking focus");
            // A replacement can leave the child count unchanged between layout passes.
            var replacement = new TextBox();
            host.Children.Remove(item);
            host.Children.Insert(1, replacement);
            await Pump();
            Check(!replacement.IsEnabled, "Busy shields the replacement editor");
            host.Children.Remove(replacement);
            host.Children.Insert(1, item);
            await Pump();
            Check(!another.IsEnabled, "Busy shields the restored editor");
            State.SetError(host, null);
            State.SetLoading(host, false);
            await WaitForDismissal();
            Check(replacement.IsEnabled, "Dismissal releases a detached editor");
            Program.Render(host, "state-ready");
            Check(host.Children.Count == 2 && editor.Focus(), "Editor available again");

            State.SetLoading(host, true);
            await Pump();
            overlay = host.Children.OfType<UserControl>().Single();
            Check(overlay.IsKeyboardFocusWithin && !editor.IsEnabled && !another.IsEnabled, "Busy shields focused editor");
            source.IsChecked = false;
            State.SetError(host, "Try again");
            State.SetLoading(host, false);
            await Pump();
            button = (Button)overlay.FindName("Retry");
            Check(button.IsKeyboardFocused && button.IsEnabled, "Retry receives keyboard focus");
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!;
            invoke.Invoke();
            await Pump();
            Check(retry.Count == 1, "Retry invokes the supplied command");
            State.SetError(host, " ");
            await WaitForDismissal();
            Check(editor.IsKeyboardFocused && editor.Text == "Sofia Ruiz", "Return focus to retained editor");
            Check(!another.IsEnabled && BindingOperations.IsDataBound(another, UIElement.IsEnabledProperty),
                "Underlying binding change survives overlay");
            source.IsChecked = true;
            await Pump();
            Check(another.IsEnabled, "Binding stays live");

            State.SetError(host, "Network unavailable");
            await Pump();
            Check(outside.Focus(), "Leave the grid");
            State.SetError(host, null);
            await WaitForDismissal();
            Check(outside.IsKeyboardFocused && host.Children.Count == 2, "Dismissal respects new focus");
        }
        finally { window.Close(); }

        async Task WaitForDismissal()
        {
            // WPF removes the disabling animation on a timing pass. When focus
            // was inside, the overlay stays until its input callback has run.
            var started = Stopwatch.GetTimestamp();
            do
            {
                await Pump();
                if (host.Children.Count == 2 && editor.IsEnabled) return;
            } while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3));

            throw new InvalidOperationException(
                $"Grid state: dismissal timed out. Children={host.Children.Count}, editor enabled={editor.IsEnabled}, " +
                $"window active={window.IsActive}, focus={Keyboard.FocusedElement?.GetType().Name}.");
        }
    }

    private static StackPanel Field(string name, TextBox editor) => new()
    {
        Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new Label { Content = name, Target = editor, Padding = new Thickness(0, 0, 0, 5), FontWeight = FontWeights.SemiBold },
            editor
        }
    };

    private static async Task Pump()
    {
        await Task.Delay(50);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Grid state: " + message);
    }

    private sealed class Retry : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public int Count { get; private set; }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => Count++;
    }
}
