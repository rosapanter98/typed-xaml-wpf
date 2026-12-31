using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Edits a nullable duration using the invariant [-][d.]hh:mm:ss[.fffffff] format.</summary>
[TemplatedControl]
public sealed partial class TimeSpanBox : TextBox, IPendingInputEditor
{
    [DependencyProperty(TwoWay = true)]
    public partial TimeSpan? Value { get; set; }

    [DependencyProperty(DefaultMember = nameof(DefaultStep), Validate = nameof(Positive))]
    public partial TimeSpan Step { get; set; }

    private static TimeSpan DefaultStep => TimeSpan.FromMinutes(1);
    private static bool Positive(TimeSpan value) => value > TimeSpan.Zero;

    private bool refreshing;
    private bool pending;

    public bool HasPendingInput => pending;
    internal bool InvalidInput { get; private set; }
    bool IPendingInputEditor.InvalidInput => InvalidInput;
    string IPendingInputEditor.InvalidMessage => ControlText.Get(this, "ValidDuration", "a duration such as 01:30:00");
    public event EventHandler? PendingChanged;

    public void CommitInput() => Commit();
    public void DiscardInput() => Refresh();

    partial void OnValueChanged(TimeSpan? value) => Refresh();

    private void SetPending(bool value)
    {
        if (pending == value) return;
        pending = value;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (refreshing) return;
        bool corrected = InvalidInput;
        InvalidInput = false;
        bool changed = pending;
        SetPending(!string.Equals(Text, Value?.ToString("c", CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal));
        if (corrected && changed == pending) PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RejectInput()
    {
        if (Form.Owner(this) == null) { Refresh(); return; }
        // Keep rejected text across focus loss. Save must never submit the previous duration.
        InvalidInput = true;
        pending = true;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        InvalidInput = false;
        refreshing = true;
        try
        {
            SetCurrentValue(TextProperty, Value?.ToString("c", CultureInfo.InvariantCulture) ?? "");
            if (IsKeyboardFocused) SelectAll();
        }
        finally { refreshing = false; }
        SetPending(false);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        Commit();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || IsReadOnly) return;
        switch (e.Key)
        {
            // Without an edit, the keys belong to the surrounding form or dialog.
            case Key.Enter when pending: Commit(); break;
            case Key.Escape when pending: Refresh(); break;
            case Key.Up: Commit(1); break;
            case Key.Down: Commit(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Commit(int direction = 0)
    {
        if (IsReadOnly) return;
        TimeSpan? value = null;
        if (!string.IsNullOrWhiteSpace(Text))
        {
            // .NET reads "90" as 90 days. Nobody types a duration that way on purpose.
            if (!Text.Contains(':') || !TimeSpan.TryParseExact(Text.Trim(), "c", CultureInfo.InvariantCulture, out var duration))
            {
                RejectInput();
                return;
            }
            value = duration;
        }
        if (direction != 0)
        {
            try { value = (value ?? TimeSpan.Zero) + (direction > 0 ? Step : -Step); }
            catch (OverflowException) { value = direction > 0 ? TimeSpan.MaxValue : TimeSpan.MinValue; }
        }
        SetCurrentValue(ValueProperty, value);
        Refresh();
    }
}
