using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        Loaded += (_, _) =>
        {
            SetOwner(Window.GetWindow(this));
            RefreshActions();
        };
        IsEnabledChanged += (_, _) => RefreshActions();
        DataContextChanged += (_, _) =>
        {
            ClearPendingRefresh();
            RefreshActions();
        };
        // An unselected tab unloads its form but keeps the draft in the window.
        Unloaded += (_, _) =>
        {
            if (ownerWindow == null || Window.GetWindow(this) != ownerWindow)
            {
                CancelRequest(saving);
                CancelRequest(refreshing);
                SetOwner(null);
            }
            RefreshActions();
        };
    }

    private void SetOwner(Window? owner)
    {
        if (ReferenceEquals(ownerWindow, owner)) return;
        // The form can leave an unselected tab without another Unloaded, so the window must not keep it alive.
        if (ownerWindow != null) WeakEventManager<Window, CancelEventArgs>.RemoveHandler(ownerWindow, nameof(Window.Closing), OwnerClosing);
        ownerWindow = owner;
        if (owner != null) WeakEventManager<Window, CancelEventArgs>.AddHandler(owner, nameof(Window.Closing), OwnerClosing);
    }

    // Each Closing event has its own args. Later prompts can edit a form already checked for this close.
    private static readonly ConditionalWeakTable<CancelEventArgs, Dictionary<Form, int>> closingForms = new();

    private void OwnerClosing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel || Window.GetWindow(this) != ownerWindow || !ConfirmDiscard) return;
        if (Busy) { e.Cancel = true; return; }
        CheckPendingTemplates();
        var revisions = closingForms.GetOrCreateValue(e);
        revisions[this] = editRevision;
        if (IsDirty && (!ConfirmDiscardChanges(revisions) || revisions.Any(previous =>
            previous.Key.editRevision != previous.Value && previous.Key.IsDirty &&
            previous.Key.ConfirmDiscard && Window.GetWindow(previous.Key) == ownerWindow)))
            e.Cancel = true;
    }

    private bool ConfirmDiscardChanges(Dictionary<Form, int>? revisions = null)
        => PromptChanges(() => (DiscardPrompt?.Invoke() ?? ConfirmButton.Ask(this,
            ControlText.Get(this, "ConfirmDiscardTitle", "Discard changes?"),
            ControlText.Get(this, "ConfirmDiscardMessage", "Your edits have not been saved."),
            ControlText.Get(this, "Discard", "Discard"), ControlText.Get(this, "KeepEditing", "Keep editing")))
            ? FormSelectionChoice.Discard : FormSelectionChoice.KeepEditing, revisions) == FormSelectionChoice.Discard;

    private FormSelectionChoice PromptChanges(Func<FormSelectionChoice> ask, Dictionary<Form, int>? revisions = null)
    {
        if (prompting) return FormSelectionChoice.KeepEditing;
        var draft = Edit;
        var values = CapturePlainValues();
        revisions ??= new() { [this] = editRevision };
        var owner = Window.GetWindow(this);
        // A modal dialog blurs the focused editor, which can commit or reject its current text.
        // Ignore just this transfer when the original edit was still current as focus left.
        var focused = Keyboard.FocusedElement as UIElement;
        var active = focused != null ? Owner(focused) ?? this : this;
        if (!revisions.ContainsKey(active) || !active.editors.Any(editor =>
            editor.HasPendingInput && editor is UIElement { IsKeyboardFocusWithin: true }))
            focused = null;
        bool settling = false;
        void BeforeBlur(object sender, DependencyPropertyChangedEventArgs args) =>
            settling = args.NewValue is false && revisions[active] == active.editRevision;

        void OnBlur(object sender, KeyboardFocusChangedEventArgs args)
        {
            if (settling && args.OldFocus == focused && args.NewFocus == null)
            {
                revisions[active] = active.editRevision;
                if (active == this) values = CapturePlainValues();
            }
            settling = false;
        }

        // Some editors only notify when input first becomes pending. Detect a second edit,
        // including one made to a previously confirmed form in the same window.
        UIElement scope = owner as UIElement ?? this;
        static void OnTextChanged(object sender, TextChangedEventArgs args)
        {
            for (var current = args.OriginalSource as DependencyObject; current is not (null or Form); current = GetVisualParent(current))
                if (current is IPendingInputEditor { HasPendingInput: true } && Owner(current) is { } form)
                {
                    form.editRevision++;
                    break;
                }
        }

        prompting = true;
        if (focused != null)
        {
            focused.IsKeyboardFocusedChanged += BeforeBlur;
            active.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnBlur), true);
        }
        scope.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged), true);
        try
        {
            var choice = ask();
            return ConfirmDiscard && ReferenceEquals(draft, Edit) && !Busy && Unchanged(values) &&
                editRevision == revisions[this] && Window.GetWindow(this) == owner
                ? choice : FormSelectionChoice.KeepEditing;
        }
        finally
        {
            if (focused != null)
            {
                focused.IsKeyboardFocusedChanged -= BeforeBlur;
                active.RemoveHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnBlur));
            }
            scope.RemoveHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
            prompting = false;
        }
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
