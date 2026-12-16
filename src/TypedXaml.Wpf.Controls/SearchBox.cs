using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Bind Text with UpdateSourceTrigger=PropertyChanged and Delay to debounce searches.</summary>
[TemplatedControl]
public sealed partial class SearchBox : TextBox
{
    [DependencyProperty(Default = "Clear search")]
    public partial string ClearButtonText { get; set; }

    [Part, PartEvent(nameof(Button.Click), nameof(OnClear))]
    private partial Button? ClearButton { get; }

    private bool CanClear => IsEnabled && !IsReadOnly && Text.Length > 0;

    private void OnClear(object sender, RoutedEventArgs args)
    {
        if (!CanClear) return;
        Focus();
        Clear();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && CanClear)
        {
            Clear();
            e.Handled = true;
        }
    }
}
