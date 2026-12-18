using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A themed empty-state placeholder with glyph, title, description, and optional call-to-action button.</summary>
[TemplatedControl]
public sealed partial class EmptyState : ContentControl
{
    [DependencyProperty("\uE721")] public partial string? Glyph { get; set; }
    [DependencyProperty("Nothing here yet")] public partial string Title { get; set; }
    [DependencyProperty] public partial string? Description { get; set; }
    [DependencyProperty] public partial string? ActionText { get; set; }
    [DependencyProperty] public partial ICommand? ActionCommand { get; set; }
    [DependencyProperty] public partial object? ActionCommandParameter { get; set; }

    public EmptyState()
    {
        Focusable = false;
    }
}
