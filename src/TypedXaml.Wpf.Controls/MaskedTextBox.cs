using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Uses MaskedTextProvider syntax. Text contains entered characters and intervening literals.</summary>
[TemplatedControl]
public sealed partial class MaskedTextBox : TextBox
{
    [DependencyProperty(Default = "", Validate = nameof(ValidMask))]
    public partial string Mask { get; set; }

    [DependencyProperty(Default = true)]
    public partial bool IsComplete { get; private set; }

    private static bool ValidMask(string mask) => mask != null && mask.All(MaskedTextProvider.IsValidMaskChar);

    private MaskedTextProvider? provider;
    private string previous = "";
    private bool formatting;

    partial void OnMaskChanged(string value)
    {
        provider = value.Length == 0 ? null : new MaskedTextProvider(value, CultureInfo.CurrentCulture);
        previous = "";
        Format();
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        if (formatting) return;
        Format();
        base.OnTextChanged(e);
    }

    private void Format()
    {
        if (provider == null)
        {
            IsComplete = true;
            return;
        }

        int cursor = SelectionStart + SelectionLength;
        var input = Text;
        bool valid = provider.Set(input);
        if (!valid) provider.Set(previous);
        string formatted = provider.LastAssignedPosition < 0
            ? "" : provider.ToString(false, true, 0, provider.LastAssignedPosition + 1);
        IsComplete = provider.MaskCompleted;
        previous = formatted;
        if (formatted == input) return;
        formatting = true;
        try
        {
            SetCurrentValue(TextProperty, formatted);
            CaretIndex = Math.Clamp(cursor + formatted.Length - input.Length, 0, formatted.Length);
        }
        finally { formatting = false; }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || IsReadOnly || provider == null || SelectionLength != 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        // Include the adjacent editable character when deleting a literal.
        if (e.Key == Key.Back && CaretIndex > 0 && !provider.IsEditPosition(CaretIndex - 1))
        {
            int start = provider.FindEditPositionFrom(CaretIndex - 1, false);
            if (start >= 0) Select(start, CaretIndex - start);
        }
        if (e.Key == Key.Delete && CaretIndex < Text.Length && !provider.IsEditPosition(CaretIndex))
        {
            int end = provider.FindEditPositionFrom(CaretIndex, true);
            if (end >= 0 && end < Text.Length) Select(CaretIndex, end - CaretIndex + 1);
        }
    }
}
