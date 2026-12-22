using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Select a swatch or enter a hexadecimal RGB or ARGB value.</summary>
[TemplatedControl]
public sealed partial class ColorPicker : Control
{
    [DependencyProperty(DefaultMember = nameof(DefaultColor), TwoWay = true)]
    public partial Color SelectedColor { get; set; }

    [DependencyProperty(DefaultMember = nameof(DefaultPalette))]
    public partial IEnumerable<Color>? Palette { get; set; }

    [Part("PART_Palette"), PartEvent(nameof(ListBox.SelectionChanged), nameof(SelectColor))]
    private partial ListBox? Swatches { get; }

    [Part]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(HexKey))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(HexBlur))]
    private partial TextBox? Hex { get; }

    private static Color DefaultColor => Color.FromRgb(37, 99, 235);
    private static IEnumerable<Color> DefaultPalette => Array.AsReadOnly(new[]
    {
        Color.FromRgb(26, 42, 62), DefaultColor, Color.FromRgb(8, 145, 178),
        Color.FromRgb(5, 150, 105), Color.FromRgb(234, 153, 27), Color.FromRgb(220, 72, 49),
        Color.FromRgb(188, 60, 129), Color.FromRgb(126, 87, 194)
    });

    private bool synchronizing;

    static partial void OnStyleInitialized() =>
        FocusableProperty.OverrideMetadata(typeof(ColorPicker), new FrameworkPropertyMetadata(false));

    partial void OnSelectedColorChanged(Color value) => Refresh();
    partial void OnPaletteChanged(IEnumerable<Color>? value) => Refresh();
    partial void OnPartsApplied() => Refresh();

    private void Refresh()
    {
        synchronizing = true;
        try
        {
            if (Swatches != null)
            {
                Swatches.SetCurrentValue(ItemsControl.ItemsSourceProperty, Palette);
                Swatches.SetCurrentValue(ListBox.SelectedItemProperty, Swatches.Items.Contains(SelectedColor) ? SelectedColor : null);
            }
            Hex?.SetCurrentValue(TextBox.TextProperty, HexText);
        }
        finally { synchronizing = false; }
    }

    private string HexText => SelectedColor is { A: 255 } color
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{SelectedColor.A:X2}{SelectedColor.R:X2}{SelectedColor.G:X2}{SelectedColor.B:X2}";

    private void SelectColor(object sender, SelectionChangedEventArgs args)
    {
        if (!synchronizing && Swatches?.SelectedItem is Color color) SetCurrentValue(SelectedColorProperty, color);
    }

    private void HexBlur(object sender, KeyboardFocusChangedEventArgs e) => Commit();

    private void HexKey(object sender, KeyEventArgs e)
    {
        // Without an edit, the keys belong to the surrounding form or dialog.
        if (Hex == null || Hex.Text == HexText) return;
        if (e.Key == Key.Enter) Commit();
        else if (e.Key == Key.Escape) Refresh();
        else return;
        e.Handled = true;
    }

    private void Commit()
    {
        if (Hex == null || synchronizing) return;
        var text = Hex.Text.Trim();
        if (text.StartsWith('#')) text = text[1..];
        if (text.Length is 6 or 8 && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint code))
            SetCurrentValue(SelectedColorProperty, Color.FromArgb(text.Length == 8 ? (byte)(code >> 24) : (byte)255,
                (byte)(code >> 16), (byte)(code >> 8), (byte)code));
        Refresh();
    }
}
