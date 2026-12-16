using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class CommandPaletteChecks
{
    internal static async Task Run()
    {
        var editor = new TextBox();
        var command = new Command();
        var first = new PaletteCommand { Title = "Open loans", Command = command, CommandParameter = 1 };
        var blocked = new PaletteCommand { Title = "Delete", Command = command, CommandParameter = 2 };
        var last = new PaletteCommand
        {
            Title = "Save all edits and return the equipment to its original location",
            Shortcut = "Ctrl+S", CommandParameter = 3
        };
        last.SetBinding(Button.CommandProperty, new Binding());
        var palette = new CommandPalette { Items = { first, blocked, last } };
        var open = new CheckBox { IsChecked = false };
        palette.SetBinding(CommandPalette.IsOpenProperty, new Binding(nameof(CheckBox.IsChecked)) { Source = open });
        var owner = new Window
        {
            Width = 340, Height = 320, ShowInTaskbar = false, DataContext = command,
            Content = new Grid { Children = { editor, palette } }
        };
        try
        {
            owner.Show();
            owner.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            editor.Focus();
            palette.Open();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var search = (TextBox)palette.Template.FindName("PART_Search", palette);
            Check(search.IsKeyboardFocused && palette.SelectedItem == first && open.IsChecked == true, "Open and focus search");
            Check(!blocked.IsEnabled && last.IsEnabled, "CanExecute and inherited command binding");
            var peer = UIElementAutomationPeer.CreatePeerForElement(last);
            Check(peer?.GetName() == last.Title && peer.GetAcceleratorKey() == last.Shortcut &&
                  last.ActualHeight > first.ActualHeight, "Full command name, shortcut and wrapped label");

            bool Highlighted(PaletteCommand item) =>
                ((Border)item.Template.FindName("Frame", item)).Background == item.FindResource(Theme.Key("Selected"));
            Check(Highlighted(first) && !Highlighted(last), "Visible initial keyboard target");
            Program.Render(palette, "palette", scale: 2);
            Send(Key.Down);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(palette.SelectedItem == last && Highlighted(last) && !Highlighted(first), "Highlight skips disabled commands");
            Send(Key.Up);
            Check(palette.SelectedItem == first, "Return to previous command");
            search.Text = "unknown";
            Send(Key.Enter);
            Check(palette.IsOpen && !palette.HasMatches && palette.SelectedIndex == -1, "Empty search consumes Enter");
            search.Text = "  SAVE ";
            Check(palette.HasMatches && palette.SelectedItem == last && !first.IsVisible, "Search title ignoring case and whitespace");
            command.DisableSave();
            Send(Key.Enter);
            Check(!last.IsEnabled && palette.IsOpen && command.Calls.Count == 0, "Disabled selection cannot run");
            Send(Key.Escape);
            Check(!palette.IsVisible && open.IsChecked == false && editor.IsKeyboardFocused, "Escape restores focus and binding");

            open.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(search.Text.Length == 0 && palette.Items.Count == 3, "Reopening clears the filter");
            search.Text = "ctrl+s";
            Check(last.IsVisible && !first.IsVisible, "Search shortcut");
            search.Text = "open";
            Send(Key.Enter);
            Check(command.Calls.SequenceEqual([1]) && !palette.IsOpen && editor.IsKeyboardFocused, "Execute once with parameter and restore focus");

            search.Clear();
            foreach (var visibility in new[] { Visibility.Hidden, Visibility.Collapsed })
            {
                var unavailable = new PaletteCommand
                {
                    Title = "Hidden action", Command = command, CommandParameter = 1, Visibility = visibility
                };
                palette.Items.Insert(0, unavailable);
                palette.Open();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(palette.SelectedItem == first, $"Skip {visibility} commands on open");
                first.Visibility = visibility;
                Send(Key.Enter);
                Check(palette.IsOpen && command.Calls.SequenceEqual([1]), $"Do not run a selection that became {visibility}");
                Send(Key.Escape);
                first.Visibility = Visibility.Visible;
                palette.Items.Remove(unavailable);
            }

            palette.Items.Clear();
            var excluded = new PaletteCommand { Title = "Hidden from this view", Command = command, CommandParameter = 1 };
            var included = new PaletteCommand { Title = "Copy", Command = command, CommandParameter = 1 };
            var source = new ListCollectionView(new[] { excluded, included }) { Filter = item => item != excluded };
            palette.ItemsSource = source;
            palette.Open();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            search.Text = "Hidden";
            Check(!palette.HasMatches && source.Count == 1 && source.GetItemAt(0) == included,
                "Palette search must preserve the source view and its exclusions");
            search.Text = "Copy";
            Check(palette.SelectedItem == included && included.IsVisible, "Search matches visible items from the view");
            palette.Close();
            Check(source.Count == 1 && source.GetItemAt(0) == included, "Closing preserves the shared view");

            void Send(Key key) => search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search), 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
        }
        finally { owner.Close(); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Command : ICommand
    {
        private bool canSave = true;
        public List<object?> Calls { get; } = [];
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => Equals(parameter, 1) || canSave && Equals(parameter, 3);
        public void Execute(object? parameter) => Calls.Add(parameter);

        public void DisableSave()
        {
            canSave = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
