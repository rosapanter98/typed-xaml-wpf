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
    [DependencyProperty("", Validate = nameof(ValidMask))]
    public partial string Mask { get; set; }

    [DependencyProperty(true)]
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
        if (!valid)
        {
            var stripped = StripLiterals(provider, input);
            if (!string.Equals(stripped, input, StringComparison.Ordinal))
                valid = provider.Set(stripped);
        }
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

    private static string StripLiterals(MaskedTextProvider provider, string input)
    {
        HashSet<char>? delimiters = null;
        for (int i = 0; i < provider.Length; i++)
        {
            if (provider.IsEditPosition(i)) continue;
            char ch = provider[i];
            if (delimiters?.Contains(ch) == true) continue;
            bool acceptedByAnyEdit = false;
            for (int pos = 0; pos < provider.Length; pos++)
            {
                if (provider.IsEditPosition(pos) && provider.VerifyChar(ch, pos, out _))
                {
                    acceptedByAnyEdit = true;
                    break;
                }
            }
            if (!acceptedByAnyEdit)
                (delimiters ??= []).Add(ch);
        }
        if (delimiters is null || delimiters.Count == 0) return input;
        var buffer = new char[input.Length];
        int count = 0;
        foreach (char c in input)
        {
            if (!delimiters.Contains(c))
                buffer[count++] = c;
        }
        return count == input.Length ? input : new string(buffer, 0, count);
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
