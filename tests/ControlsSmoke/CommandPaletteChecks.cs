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
        await CheckGestures();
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
            first.IsEnabled = false;
            blocked.Visibility = Visibility.Collapsed;
            Send(Key.Enter);
            Check(palette.IsOpen && command.Calls.Count == 0 && palette.SelectedItem == first,
                "Hiding another command must not redirect Enter away from a disabled selection");
            first.ClearValue(UIElement.IsEnabledProperty);
            blocked.ClearValue(UIElement.VisibilityProperty);
            first.Visibility = Visibility.Collapsed;
            blocked.Visibility = Visibility.Collapsed;
            Send(Key.Enter);
            Check(palette.IsOpen && palette.HasMatches && palette.SelectedIndex == -1 && command.Calls.Count == 0,
                "Consecutive visibility changes must not redirect Enter to a different command");
            first.ClearValue(UIElement.VisibilityProperty);
            blocked.ClearValue(UIElement.VisibilityProperty);
            Send(Key.Down);
            Check(palette.SelectedItem == first, "Arrow keys select a command again after a visibility change");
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
            foreach (var text in new[] { "Copy", "" })
            {
                search.Text = text;
                included.Visibility = Visibility.Collapsed;
                Check(!palette.HasMatches && palette.SelectedItem == null,
                    "Hiding the only visible match must show the empty state and clear the keyboard target");
                included.Visibility = Visibility.Visible;
                Check(palette.HasMatches && palette.SelectedItem == included,
                    "Revealing a command must remove the empty state, even without a search query");
            }
            palette.Close();
            Check(source.Count == 1 && source.GetItemAt(0) == included, "Closing preserves the shared view");

            void Send(Key key) => search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search), 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
        }
        finally { owner.Close(); }
    }

    private static async Task CheckGestures()
    {
        var editor = new TextBox();
        var actions = new Command();
        var hint = new PaletteCommand { Title = "Hint only", Shortcut = "F10", Command = actions, CommandParameter = 1 };
        var copy = new PaletteCommand { Title = "Copy", Gesture = new KeyGesture(Key.F8), CommandParameter = 3 };
        copy.SetBinding(Button.CommandProperty, new Binding());
        var scope = new Grid { Children = { editor } };
        var palette = new CommandPalette
        {
            GestureScope = scope,
            OpenGesture = new KeyGesture(Key.F7),
            Items = { hint, copy }
        };
        var other = new TextBox();
        scope.Children.Add(palette);
        var root = new Grid { Children = { scope, other } };
        var owner = new Window { ShowInTaskbar = false, DataContext = actions, Content = root, Width = 420, Height = 330 };
        try
        {
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!Fire(other, Key.F7) && !palette.IsOpen, "Scope excludes sibling views");
            Check(!Fire(editor, Key.F10) && actions.Calls.Count == 0, "Legacy Shortcut never registers a key");
            Fire(editor, Key.F8, handled: true);
            Check(actions.Calls.Count == 0, "A focused control can consume a palette gesture");
            Check(Fire(editor, Key.F8) && actions.Calls.SequenceEqual([3]) && !palette.IsOpen,
                "A closed palette can execute an inherited command before the first open");
            Check(Fire(editor, Key.F7) && palette.IsOpen, "Scope opens the palette");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var search = (TextBox)palette.Template.FindName("PART_Search", palette);
            Check(UIElementAutomationPeer.CreatePeerForElement(copy)?.GetAcceleratorKey() == "F8" &&
                  copy.DisplayShortcut == "F8", "Gesture drives automation and hint");
            Check(UIElementAutomationPeer.CreatePeerForElement(palette)?.GetAcceleratorKey() == "F7" &&
                  palette.OpenGestureText == "F7", "The palette exposes its opening shortcut");
            search.Text = "F10";
            Check(!Fire(search, Key.F8) && actions.Calls.Count == 1, "Filtered command stays inactive while open");
            search.Text = "f8";
            copy.Gesture = new KeyGesture(Key.F9);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!palette.HasMatches && palette.SelectedItem == null && !copy.IsVisible && !Fire(search, Key.F9),
                "Rebinding an active shortcut removes the obsolete search match");
            hint.Shortcut = "F8";
            Check(palette.HasMatches && palette.SelectedItem == hint && !Fire(search, Key.F8),
                "A changed hint becomes searchable without registering a key");
            hint.Shortcut = "F10";
            hint.Title = "F8 help";
            Check(palette.SelectedItem == hint, "A title change updates the active search");
            hint.Title = "Hint only";
            copy.Gesture = new KeyGesture(Key.F8);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(copy.IsVisible && !hint.IsVisible, "Rebinding a hidden command reveals the new search match");
            hint.Title = "F8 help";
            Check(palette.SelectedItem == copy, "A newly matching item must not steal the selected command");
            copy.Visibility = Visibility.Collapsed;
            Check(palette.HasMatches && palette.SelectedItem == null,
                "Hiding a selected command must not arm a different command for Enter");
            hint.Title = "Hint only";
            copy.Visibility = Visibility.Visible;
            Check(palette.SelectedItem == copy && Fire(search, Key.F8) && !palette.IsOpen &&
                actions.Calls.SequenceEqual([3, 3]), "Gesture can be found and executed in the open palette");

            copy.Shortcut = "F10";
            copy.Gesture = new KeyGesture(Key.F9);
            Check(!Fire(editor, Key.F8) && copy.DisplayShortcut == "F9", "Rebinding replaces the previous gesture");
            copy.Visibility = Visibility.Collapsed;
            Check(!Fire(editor, Key.F9), "Collapsed actions do not capture gestures");
            copy.ClearValue(UIElement.VisibilityProperty);
            actions.DisableSave();
            Check(!Fire(editor, Key.F9) && actions.Calls.Count == 2, "CanExecute disables gestures");
            copy.CommandParameter = 1;
            Check(Fire(editor, Key.F9) && actions.Calls.SequenceEqual([3, 3, 1]), "Gesture uses current parameter");
            copy.ClearValue(PaletteCommand.GestureProperty);
            Check(!Fire(editor, Key.F9) && copy.DisplayShortcut == "F10", "Removing a gesture restores a display-only hint");

            var routed = new RoutedCommand();
            var routedCalls = 0;
            editor.CommandBindings.Add(new CommandBinding(routed, (_, e) =>
            {
                Check(Equals(e.Parameter, 42), "Forward the parameter to the routed target");
                routedCalls++;
            }, (_, e) => e.CanExecute = true));
            var route = new PaletteCommand { Command = routed, CommandTarget = editor, CommandParameter = 42, Gesture = new KeyGesture(Key.F6) };
            palette.Items.Add(route);
            Check(Fire(editor, Key.F6) && routedCalls == 1, "Added routed command uses the explicit target");
            palette.Items.Remove(route);
            Check(!Fire(editor, Key.F6), "Removing an action releases its key");
            palette.GestureScope = root;
            Check(Fire(other, Key.F7), "Changing the gesture scope moves the handler");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            search.Text = "unmatched";
            Check(!palette.HasMatches, "Start with an active empty result before unloading");
            scope.Children.Remove(palette);
            Check(!Fire(editor, Key.F7), "A detached palette is inactive even before Unloaded");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            copy.Title = "Previously unmatched";
            Check(!palette.HasMatches, "An unloaded palette stops following its commands");
            scope.Children.Add(palette);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(palette.IsOpen && palette.HasMatches && copy.IsVisible, "Reload starts with fresh results");
            palette.Close();
            copy.Gesture = new KeyGesture(Key.F9);
            Check(Fire(editor, Key.F9) && actions.Calls.SequenceEqual([3, 3, 1, 1]), "Reload never doubles execution");
            palette.GestureScope = other;
            Check(!Fire(other, Key.F7), "A scope outside the palette's ancestry is inactive");
            palette.GestureScope = null;
            Check(!Fire(editor, Key.F7), "No implicit window-wide gestures");
        }
        finally { owner.Close(); }

        static bool Fire(UIElement origin, Key key, bool handled = false)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(origin), 0, key)
                { RoutedEvent = Keyboard.KeyDownEvent, Handled = handled };
            origin.RaiseEvent(args);
            return args.Handled;
        }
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
