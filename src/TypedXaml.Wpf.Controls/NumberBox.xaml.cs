using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class NumberBox : Control, IPendingInputEditor
{
    [DependencyProperty(TwoWay = true, Changed = nameof(Refresh), Coerce = nameof(CoerceNumber))]
    public partial decimal? Value { get; set; }

    [DependencyProperty(DefaultMember = nameof(DefaultIncrement), Validate = nameof(Positive))]
    public partial decimal Increment { get; set; }

    [DependencyProperty(Changed = nameof(Refresh))]
    public partial string? Format { get; set; }

    [DependencyProperty(Changed = nameof(ConstraintChanged))]
    public partial decimal? Minimum { get; set; }

    [DependencyProperty(Changed = nameof(ConstraintChanged))]
    public partial decimal? Maximum { get; set; }

    [DependencyProperty(Changed = nameof(ConstraintChanged))]
    public partial bool IsInteger { get; set; }

    [DependencyProperty(Changed = nameof(ConstraintChanged), Validate = nameof(ValidPrecision))]
    public partial int? Precision { get; set; }

    [DependencyProperty] public partial string? Unit { get; set; }

    /// <summary>The bound value is outside the limits, so the editor shows a different number until the user enters one.</summary>
    [DependencyProperty] public partial bool IsOutOfRange { get; private set; }
    public decimal? Min { get => Minimum; set => Minimum = value; }
    public decimal? Max { get => Maximum; set => Maximum = value; }

    [Part]
    [PartEvent(nameof(TextBox.GotKeyboardFocus), nameof(OnInputFocus))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(OnInputBlur))]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(OnInputKey))]
    private partial TextBox? Input { get; }

    [Part]
    private partial RepeatButton? Increase { get; }

    [Part]
    private partial RepeatButton? Decrease { get; }

    private const decimal DefaultIncrement = 1m;
    private static bool Positive(decimal value) => value > 0;
    internal static bool ValidPrecision(int? value) => value is null or >= 0 and <= 28;

    private string? pending;
    internal bool HasPendingInput => pending != null;
    internal event EventHandler? PendingChanged;
    internal bool InvalidInput { get; private set; }
    internal void CommitInput() { if (pending != null) Commit(); }
    internal void DiscardInput() => ShowValue();
    bool IPendingInputEditor.HasPendingInput => HasPendingInput;
    bool IPendingInputEditor.InvalidInput => InvalidInput;
    string IPendingInputEditor.InvalidMessage => IsInteger
        ? ControlText.Get(this, "WholeNumber", "a whole number") : ControlText.Get(this, "Number", "a number");
    event EventHandler? IPendingInputEditor.PendingChanged { add => PendingChanged += value; remove => PendingChanged -= value; }
    void IPendingInputEditor.CommitInput() => CommitInput();
    void IPendingInputEditor.DiscardInput() => DiscardInput();
    private bool updating, constraining;

    partial void OnPartsApplied()
    {
        if (Input == null) return;
        if (pending != null) Input.SetCurrentValue(TextBox.TextProperty, pending);
        else ShowValue();
    }

    private decimal? CoerceNumber(decimal? value)
    {
        // Without a binding, the clamped number is the only one.
        IsOutOfRange = (value < Minimum || value > Maximum) && BindingOperations.IsDataBound(this, ValueProperty);
        return value.HasValue ? Normalize(value.Value) : null;
    }

    private decimal? Normalize(decimal value)
    {
        var min = Minimum ?? decimal.MinValue;
        var max = Maximum ?? decimal.MaxValue;
        if ((IsInteger ? 0 : Precision) is int places)
        {
            // Select a representable value inside both limits, even when
            // a bound specifies more digits than this editor accepts.
            min = decimal.Round(min, places, MidpointRounding.ToPositiveInfinity);
            max = decimal.Round(max, places, MidpointRounding.ToNegativeInfinity);
            value = decimal.Round(value, places, MidpointRounding.AwayFromZero);
        }
        return min > max ? null : Math.Clamp(value, min, max);
    }

    private static void ConstraintChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var box = (NumberBox)sender;
        box.constraining = true;
        try { box.CoerceValue(ValueProperty); }
        finally { box.constraining = false; }
        if (box.pending == null) box.ShowValue();
    }

    private static void Refresh(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var box = (NumberBox)sender;
        if (box.pending == null || args.Property == ValueProperty && !box.constraining) box.ShowValue();
    }

    private void ShowValue()
    {
        bool changed = pending != null || InvalidInput;
        InvalidInput = false;
        pending = null;
        if (changed) PendingChanged?.Invoke(this, EventArgs.Empty);
        if (Input == null) return;
        string? format = Format ?? (Precision is int places ? "F" + places : null);
        updating = true;
        try
        {
            Input.SetCurrentValue(TextBox.TextProperty,
                Value?.ToString(Input.IsKeyboardFocused ? null : format, CultureInfo.CurrentCulture) ?? "");
            if (Input.IsKeyboardFocused) Input.SelectAll();
        }
        finally { updating = false; }
    }

    [OnTextChanged(nameof(Input))]
    private void OnEdit(object sender, TextChangedEventArgs args)
    {
        if (updating) return;
        InvalidInput = false;
        pending = ((TextBox)sender).Text;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }
    private void OnInputFocus(object sender, KeyboardFocusChangedEventArgs args) { if (pending == null) ShowValue(); }
    private void OnInputBlur(object sender, KeyboardFocusChangedEventArgs args)
    {
        if (pending != null) Commit();
        else ShowValue();
    }

    [OnClick(nameof(Increase))]
    private void OnIncrease() => Commit(Increment);
    [OnClick(nameof(Decrease))]
    private void OnDecrease() => Commit(-Increment);

    private void OnInputKey(object sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Up: Commit(Increment); break;
            case Key.Down: Commit(-Increment); break;
            // Without an edit, the keys belong to the surrounding form or dialog.
            case Key.Enter when pending != null: Commit(); break;
            case Key.Escape when pending != null: ShowValue(); break;
            default: return;
        }
        args.Handled = true;
    }

    private void RejectInput()
    {
        if (Form.Owner(this) == null) { ShowValue(); return; }
        // Keep rejected text across focus loss. Save must never submit the previous number.
        InvalidInput = true;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool TryParse(string text, out decimal value)
    {
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) return true;
        // Hebrew, Arabic and Persian put an invisible mark in front of the minus sign. Keyboards do not type it.
        var format = (NumberFormatInfo)NumberFormatInfo.CurrentInfo.Clone();
        format.NegativeSign = "-";
        return decimal.TryParse(text, NumberStyles.Float, format, out value);
    }

    private void Commit(decimal delta = 0)
    {
        decimal? value = Value;
        if (pending != null)
        {
            if (string.IsNullOrWhiteSpace(pending)) value = null;
            else if (TryParse(pending, out var parsed) &&
                     (!IsInteger || parsed == decimal.Truncate(parsed))) value = parsed;
            else { RejectInput(); return; }
        }

        if (value.HasValue || delta != 0)
        {
            if ((IsInteger ? 0 : Precision) is int places)
                delta = decimal.Round(delta, places, delta < 0 ? MidpointRounding.ToNegativeInfinity : MidpointRounding.ToPositiveInfinity);
            try { value = (value ?? 0) + delta; }
            catch (OverflowException) { value = delta < 0 ? decimal.MinValue : decimal.MaxValue; }
            value = Normalize(value.Value);
            if (value is null) { RejectInput(); return; }
        }
        bool replace = IsOutOfRange;
        this.SetEntered(ValueProperty, value);
        // The displayed number was already the limit, so WPF sees no change to save.
        if (replace) BindingOperations.GetBindingExpressionBase(this, ValueProperty)?.UpdateSource();
        ShowValue();
    }
}
