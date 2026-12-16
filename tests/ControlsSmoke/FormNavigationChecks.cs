using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class FormNavigationChecks
{
    private sealed class Draft
    {
        public string Equipment { get; set; } = "Camera";
        public string Borrower { get; set; } = "Casey";
    }

    private sealed class ActionButton : ConfirmButton
    {
        public void Invoke() => OnClick();
    }

    private sealed class Command : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public List<object?> Calls { get; } = [];
        public void Execute(object? parameter) => Calls.Add(parameter);
    }

    internal static async Task Run()
    {
        var draft = new Draft();
        var first = new Field { Bind = "Equipment" };
        var last = new Field { Bind = "Borrower" };
        var command = new Command();
        var action = new ActionButton { Command = command, CommandParameter = "first", Content = "Remove" };
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, EnterMovesNext = true,
            Children = { first, last, action }
        };
        var window = new Window { ShowInTaskbar = false, Content = form, Width = 360, Height = 280 };
        try
        {
            window.Show();
            window.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var input = (TextBox)first.Editor!;
            input.Focus();
            input.SetCurrentValue(TextBox.TextProperty, "Tripod");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Send(input, Key.Enter);
            if (!last.Editor!.IsKeyboardFocusWithin || !form.IsDirty)
                throw new InvalidOperationException("Enter should advance from a single-line field.");
            form.DiscardPrompt = () => false;
            window.Close();
            if (!window.IsVisible || draft.Equipment != "Tripod")
                throw new InvalidOperationException("Declining close lost the open draft.");
            form.DiscardPrompt = () => true;
            Send(last.Editor, Key.Escape);
            if (draft.Equipment != "Camera" || form.IsDirty)
                throw new InvalidOperationException("Escape must revert this form.");

            await Answer(false);
            await Answer(true, () => action.CommandParameter = "second");
            await Answer(true, () => action.DataContext = new Draft());
            if (command.Calls.Count != 0)
                throw new InvalidOperationException("Cancelled or retargeted command executed.");
            await Answer(true);
            action.ConfirmWhen = false;
            action.Invoke();
            if (!command.Calls.SequenceEqual(["second", "second"]))
                throw new InvalidOperationException("Each accepted click must invoke the command once.");

            input.Text = "Tripod";
            form.DiscardPrompt = () =>
            {
                form.Edit = new Draft();
                return true;
            };
            window.Close();
            if (!window.IsVisible)
                throw new InvalidOperationException("A discard decision cannot close a replacement draft.");

            async Task Answer(bool accept, Action? retarget = null)
            {
                var reply = window.Dispatcher.InvokeAsync(() =>
                {
                    var popup = window.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        var dialog = (ContentDialog)popup.Content;
                        retarget?.Invoke();
                        var button = (Button)dialog.Template.FindName(accept ? "PART_Confirm" : "PART_Cancel", dialog);
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { if (popup.IsVisible) popup.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                action.Invoke();
                await reply;
            }
        }
        finally
        {
            form.ConfirmDiscard = false;
            window.Close();
        }
    }

    private static void Send(FrameworkElement editor, Key key) =>
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, key)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        });
}
