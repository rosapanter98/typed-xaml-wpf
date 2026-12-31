using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A calendar and 24-hour wall-clock editor. No time zone conversion is performed.</summary>
[TemplatedControl]
public sealed partial class DateTimePicker : Control, IPendingInputEditor
{
    [DependencyProperty(TwoWay = true)]
    public partial DateTime? Value { get; set; }

    [Part, PartEvent(nameof(DatePicker.SelectedDateChanged), nameof(DateChanged))]
    private partial DatePicker? Date { get; }

    [Part]
    [PartEvent(nameof(TextBox.TextChanged), nameof(TimeTextChanged))]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(TimeKey))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(TimeBlur))]
    private partial TextBox? Time { get; }

    private bool synchronizing;
    private bool pending;

    private PendingDateInput? typedDate;
    private DatePicker? typedPicker;
    private bool invalidTime;

    public bool HasPendingInput => pending || typedDate?.HasPendingInput == true;
    internal bool InvalidInput => invalidTime || typedDate?.InvalidInput == true;
    bool IPendingInputEditor.InvalidInput => InvalidInput;
    string IPendingInputEditor.InvalidMessage => typedDate?.InvalidInput == true
        ? ControlText.Get(this, "ValidDate", "a valid date") : ControlText.Get(this, "ValidTime", "a time such as 14:30");
    public event EventHandler? PendingChanged;

    public void CommitInput() => Commit();
    public void DiscardInput()
    {
        typedDate?.Discard();
        Refresh();
    }

    static partial void OnStyleInitialized() =>
        FocusableProperty.OverrideMetadata(typeof(DateTimePicker), new FrameworkPropertyMetadata(false));

    partial void OnValueChanged(DateTime? value) => Refresh();
    partial void OnPartsDetaching()
    {
        typedDate?.Detach();
        typedDate = null;
        typedPicker = null;
    }

    partial void OnPartsApplied()
    {
        if (!ReferenceEquals(typedPicker, Date))
        {
            typedDate?.Detach();
            typedPicker = Date;
            typedDate = Date == null ? null : new PendingDateInput(Date, () => PendingChanged?.Invoke(this, EventArgs.Empty));
        }
        Refresh();
    }

    private void SetPending(bool value)
    {
        if (pending == value) return;
        pending = value;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TimeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (synchronizing || Time == null) return;
        bool corrected = invalidTime;
        invalidTime = false;
        bool changed = pending;
        SetPending(TimeEdited);
        if (corrected && changed == pending) PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool TimeEdited => Time != null && !string.Equals(Time.Text,
        Value?.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal);

    private void Refresh()
    {
        invalidTime = false;
        synchronizing = true;
        try
        {
            Date?.SetCurrentValue(DatePicker.SelectedDateProperty, Value?.Date);
            if (Time != null)
            {
                Time.SetCurrentValue(TextBox.TextProperty, Value?.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) ?? "");
                Time.SetCurrentValue(IsEnabledProperty, Value != null);
                if (Time.IsKeyboardFocused) Time.SelectAll();
            }
        }
        finally { synchronizing = false; }
        SetPending(false);
    }

    private void DateChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (synchronizing) return;
        DateTime? next = Date?.SelectedDate is { } day
            ? DateTime.SpecifyKind(day.Date, Value?.Kind ?? DateTimeKind.Unspecified) + (Value?.TimeOfDay ?? TimeSpan.Zero)
            : null;
        // The new date refreshes the time box. Keep a time that is still being corrected.
        var time = TimeEdited ? Time!.Text : null;
        var invalid = invalidTime;
        SetCurrentValue(ValueProperty, next);
        if (time != null && next != null) KeepTime(time, invalid);
    }

    private void KeepTime(string text, bool invalid)
    {
        synchronizing = true;
        try { Time!.SetCurrentValue(TextBox.TextProperty, text); }
        finally { synchronizing = false; }
        invalidTime = invalid;
        pending = true;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TimeBlur(object sender, KeyboardFocusChangedEventArgs e) => Commit();

    private void TimeKey(object sender, KeyEventArgs e)
    {
        // Without an edit, the keys belong to the surrounding form or dialog.
        if (!HasPendingInput) return;
        if (e.Key == Key.Enter) Commit();
        else if (e.Key == Key.Escape) DiscardInput();
        else return;
        e.Handled = true;
    }

    private void Commit()
    {
        if (synchronizing || Time == null) return;
        // Applying a typed date refreshes the time box. Read an edited time first.
        var time = TimeEdited ? Time.Text : null;
        if (typedDate?.Commit() == false) return;
        if (time == null || Value is not { } previous) { Refresh(); return; }
        if (DateTime.TryParseExact(time.Trim(), ["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF"],
                CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var clock))
            SetCurrentValue(ValueProperty, previous.Date + clock.TimeOfDay);
        else if (Form.Owner(this) != null)
        {
            // Keep rejected text across focus loss. Save must never submit the previous time.
            KeepTime(time, invalid: true);
            return;
        }
        Refresh();
    }
}
