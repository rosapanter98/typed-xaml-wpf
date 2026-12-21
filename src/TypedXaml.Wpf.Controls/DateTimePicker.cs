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

    public bool HasPendingInput => pending;
    public event EventHandler? PendingChanged;

    public void CommitInput() => Commit();
    public void DiscardInput() => Refresh();

    static partial void OnStyleInitialized() =>
        FocusableProperty.OverrideMetadata(typeof(DateTimePicker), new FrameworkPropertyMetadata(false));

    partial void OnValueChanged(DateTime? value) => Refresh();
    partial void OnPartsApplied() => Refresh();

    private void SetPending(bool value)
    {
        if (pending == value) return;
        pending = value;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TimeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (synchronizing || Time == null) return;
        SetPending(!string.Equals(Time.Text, Value?.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) ?? "", StringComparison.Ordinal));
    }

    private void Refresh()
    {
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
        SetCurrentValue(ValueProperty, next);
    }

    private void TimeBlur(object sender, KeyboardFocusChangedEventArgs e) => Commit();

    private void TimeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Commit();
        else if (e.Key == Key.Escape) Refresh();
        else return;
        e.Handled = true;
    }

    private void Commit()
    {
        if (synchronizing || Time == null || Value is not { } previous) return;
        if (DateTime.TryParseExact(Time.Text.Trim(), ["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF"],
                CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var clock))
            SetCurrentValue(ValueProperty, previous.Date + clock.TimeOfDay);
        Refresh();
    }
}
