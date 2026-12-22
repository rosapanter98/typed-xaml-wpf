using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

public sealed partial class Form
{
    [DependencyProperty] public partial bool EnterMovesNext { get; set; }

    /// <summary>Custom discard prompt. Without one, a visible owner is required to confirm.</summary>
    [DependencyProperty] public partial Func<bool>? DiscardPrompt { get; set; }

    private Window? ownerWindow;
    private bool prompting;

    private void InitializeNavigation()
    {
        Loaded += (_, _) => SetOwner(Window.GetWindow(this));
        // An unselected tab unloads its form but keeps the draft in the window.
        Unloaded += (_, _) => { if (Window.GetWindow(this) != ownerWindow) SetOwner(null); };
    }

    private void SetOwner(Window? owner)
    {
        if (ReferenceEquals(ownerWindow, owner)) return;
        // The form can leave an unselected tab without another Unloaded, so the window must not keep it alive.
        if (ownerWindow != null) WeakEventManager<Window, CancelEventArgs>.RemoveHandler(ownerWindow, nameof(Window.Closing), OwnerClosing);
        ownerWindow = owner;
        if (owner != null) WeakEventManager<Window, CancelEventArgs>.AddHandler(owner, nameof(Window.Closing), OwnerClosing);
    }

    private void OwnerClosing(object? sender, CancelEventArgs e)
    {
        // A later handler can still cancel the close. Leave the draft intact.
        if (!e.Cancel && Window.GetWindow(this) == ownerWindow && IsDirty && ConfirmDiscard && !ConfirmDiscardChanges()) e.Cancel = true;
    }

    internal bool ConfirmDiscardChanges()
    {
        if (prompting) return false;
        var draft = Edit;
        prompting = true;
        try
        {
            var confirmed = DiscardPrompt?.Invoke() ?? ConfirmButton.Ask(this, "Discard changes?",
                "Your edits have not been saved.", "Discard", "Keep editing");
            return confirmed && ReferenceEquals(draft, Edit);
        }
        finally { prompting = false; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Let an open combo box, date picker or other editor consume its own keys first.
        if (e.Handled || e.IsRepeat || e.OriginalSource is not DependencyObject source || Owner(source) != this)
            return;

        var command = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.S, ModifierKeys.Control) => SubmitCommand,
            (Key.Escape, ModifierKeys.None) => DiscardCommand,
            _ => null
        };
        if (command != null)
        {
            if (command.CanExecute(null))
            {
                e.Handled = true;
                command.Execute(null);
            }
            return;
        }

        if (EnterMovesNext && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
            source is TextBox { AcceptsReturn: false } text)
            e.Handled = text.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }
}
