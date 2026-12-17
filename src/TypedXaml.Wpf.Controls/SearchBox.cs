using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Bind Text with UpdateSourceTrigger=PropertyChanged and Delay to debounce searches.</summary>
[TemplatedControl]
public sealed partial class SearchBox : TextBox
{
    [DependencyProperty("Clear search")]
    public partial string ClearButtonText { get; set; }

    [Part(Required = true)]
    private partial Button? ClearButton { get; }

    private bool CanClear => IsEnabled && !IsReadOnly && Text.Length > 0;

    [OnClick(nameof(ClearButton))]
    private void OnClear()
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
