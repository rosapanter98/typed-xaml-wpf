using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Edits a nullable duration using the invariant [-][d.]hh:mm:ss[.fffffff] format.</summary>
[TemplatedControl]
public sealed partial class TimeSpanBox : TextBox
{
    [DependencyProperty(TwoWay = true)]
    public partial TimeSpan? Value { get; set; }

    [DependencyProperty(DefaultMember = nameof(DefaultStep), Validate = nameof(Positive))]
    public partial TimeSpan Step { get; set; }

    private static TimeSpan DefaultStep => TimeSpan.FromMinutes(1);
    private static bool Positive(TimeSpan value) => value > TimeSpan.Zero;

    partial void OnValueChanged(TimeSpan? value) => Refresh();

    private void Refresh()
    {
        SetCurrentValue(TextProperty, Value?.ToString("c", CultureInfo.InvariantCulture) ?? "");
        if (IsKeyboardFocused) SelectAll();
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
            case Key.Enter: Commit(); break;
            case Key.Escape: Refresh(); break;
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
            if (!TimeSpan.TryParseExact(Text.Trim(), "c", CultureInfo.InvariantCulture, out var duration))
            {
                Refresh();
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
