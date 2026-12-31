using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>
/// Reports text typed into a stock DatePicker before the picker parses it. The picker itself
/// waits for Enter or focus loss, then silently restores the previous date for invalid text.
/// </summary>
internal sealed class PendingDateInput
{
    private readonly DatePicker picker;
    private readonly Action changed;
    private TextBox? input;
    private string? rejected;
    private bool restoring;

    internal PendingDateInput(DatePicker picker, Action changed)
    {
        this.picker = picker;
        this.changed = changed;
        picker.DateValidationError += OnDateValidationError;
        picker.SelectedDateChanged += OnSelectedDateChanged;
        picker.Loaded += OnLoaded;
        if (picker.IsLoaded)
        {
            picker.ApplyTemplate();
            Attach();
        }
        else if (picker.Template != null)
        {
            Attach();
        }
    }

    internal void Detach()
    {
        picker.DateValidationError -= OnDateValidationError;
        picker.SelectedDateChanged -= OnSelectedDateChanged;
        picker.Loaded -= OnLoaded;
        if (input != null)
        {
            input.TextChanged -= OnTextChanged;
            input.LostFocus -= OnLostFocus;
            input = null;
        }
        rejected = null;
    }

    private void OnDateValidationError(object? sender, DatePickerDateValidationErrorEventArgs args)
    {
        // Enter and the calendar button also reject text, without a focus change.
        rejected = args.Text;
        picker.Dispatcher.InvokeAsync(RestoreRejected, DispatcherPriority.Normal);
    }

    private void OnSelectedDateChanged(object? sender, SelectionChangedEventArgs args)
    {
        rejected = null;
        Update();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        picker.ApplyTemplate();
        Attach();
    }

    internal bool HasPendingInput { get; private set; }
    internal bool InvalidInput { get; private set; }

    internal void Attach()
    {
        var current = picker.Template?.FindName("PART_TextBox", picker) as TextBox;
        if (ReferenceEquals(input, current)) return;
        if (input != null)
        {
            input.TextChanged -= OnTextChanged;
            input.LostFocus -= OnLostFocus;
        }
        input = current;
        if (input == null) return;
        // DatePicker subscribed when it applied this template, so these handlers run after its own.
        input.TextChanged += OnTextChanged;
        input.LostFocus += OnLostFocus;
    }

    /// <summary>Returns false when the text is not a selectable date. The text stays available for correction.</summary>
    internal bool Commit()
    {
        Attach();
        if (input == null || !HasPendingInput) return true;
        if (!TryRead(out var date))
        {
            Set(pending: true, invalid: true);
            return false;
        }
        picker.SetCurrentValue(DatePicker.SelectedDateProperty, date);
        Set(pending: false, invalid: false);
        return true;
    }

    internal void Discard()
    {
        rejected = null;
        if (input != null && HasPendingInput)
        {
            restoring = true;
            try { input.Text = SelectedText(); }
            finally { restoring = false; }
        }
        Set(pending: false, invalid: false);
    }

    private void OnTextChanged(object sender, TextChangedEventArgs args)
    {
        if (!restoring) Update();
    }

    private void Update()
    {
        if (restoring || input == null) return;
        Set(!TryRead(out var date) || date != picker.SelectedDate?.Date, invalid: false);
    }

    private void OnLostFocus(object sender, RoutedEventArgs args) => RestoreRejected();

    private void RestoreRejected()
    {
        var text = rejected;
        rejected = null;
        if (text == null || input == null || Form.Owner(picker) == null) return;
        // DatePicker has restored the previous date. Saving now would submit it without the user noticing.
        restoring = true;
        try { input.Text = text; }
        finally { restoring = false; }
        Set(pending: true, invalid: true);
    }

    private void Set(bool pending, bool invalid)
    {
        if (HasPendingInput == pending && InvalidInput == invalid) return;
        HasPendingInput = pending;
        InvalidInput = invalid;
        changed();
    }

    private bool TryRead(out DateTime? date)
    {
        date = picker.SelectedDate?.Date;
        // A short pattern can omit the century, so its own text need not parse back to this date.
        if (input!.Text == SelectedText()) return true;
        date = null;
        if (string.IsNullOrWhiteSpace(input!.Text)) return true;
        if (!DateTime.TryParse(input.Text, Format(), DateTimeStyles.None, out var parsed)) return false;
        var day = parsed.Date;
        if (day != picker.SelectedDate?.Date &&
            (picker.BlackoutDates.Contains(day) || day < picker.DisplayDateStart || day > picker.DisplayDateEnd)) return false;
        date = day;
        return true;
    }

    private string SelectedText()
    {
        var format = Format();
        return picker.SelectedDate?.ToString(picker.SelectedDateFormat == DatePickerFormat.Long
            ? format.LongDatePattern : format.ShortDatePattern, format) ?? "";
    }

    private DateTimeFormatInfo Format()
    {
        // DatePicker reads Language only where the app sets it, and otherwise the thread culture.
        var culture = DependencyPropertyHelper.GetValueSource(picker, FrameworkElement.LanguageProperty).BaseValueSource ==
            BaseValueSource.Default ? CultureInfo.CurrentCulture : picker.Language.GetSpecificCulture();
        if (culture.Calendar is GregorianCalendar) return culture.DateTimeFormat;
        var format = (DateTimeFormatInfo)culture.DateTimeFormat.Clone();
        format.Calendar = culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() ??
            CultureInfo.InvariantCulture.Calendar;
        return format;
    }
}

/// <summary>The stock date picker used by Field, with its unparsed text visible to the owning Form.</summary>
internal sealed class DateField : DatePicker, IPendingInputEditor
{
    private readonly PendingDateInput typed;

    internal DateField()
    {
        // Implicit styles match the exact type. Keep the application's DatePicker style.
        SetResourceReference(StyleProperty, typeof(DatePicker));
        typed = new PendingDateInput(this, () => PendingChanged?.Invoke(this, EventArgs.Empty));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // The base constructor cannot apply a template before the helper exists.
        typed?.Attach();
    }

    public bool HasPendingInput => typed.HasPendingInput;
    public bool InvalidInput => typed.InvalidInput;
    public string InvalidMessage => ControlText.Get(this, "ValidDate", "a valid date");
    public event EventHandler? PendingChanged;
    public void CommitInput() => typed.Commit();
    public void DiscardInput() => typed.Discard();
}
