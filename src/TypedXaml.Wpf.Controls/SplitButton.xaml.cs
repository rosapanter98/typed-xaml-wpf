using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public partial class SplitButton : Control
{
    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Open))]
    private partial ButtonBase? More { get; }

    public SplitButton() => Unloaded += (_, _) => Detach(Menu);

    [DependencyProperty] public partial string? Text { get; set; }
    [DependencyProperty] public partial ICommand? Command { get; set; }
    [DependencyProperty] public partial object? CommandParameter { get; set; }
    [DependencyProperty(Changed = nameof(MenuChanged))]
    public partial ContextMenu? Menu { get; set; }

    private void MenuChanged(ContextMenu? previous, ContextMenu? current) => Detach(previous);
    partial void OnPartsDetaching() => Detach(Menu);

    private void Detach(ContextMenu? menu)
    {
        if (menu == null || More == null || menu.PlacementTarget != More) return;
        menu.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        menu.SetCurrentValue(ContextMenu.PlacementTargetProperty, null);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Menu != null && More is { IsEnabled: true } &&
            ((e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None) ||
             (e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt)))
        {
            Open(this, e);
            e.Handled = true;
        }
    }

    private void Open(object sender, RoutedEventArgs e)
    {
        if (Menu is not { } menu || More == null) return;
        menu.SetCurrentValue(ContextMenu.PlacementTargetProperty, More);
        menu.SetCurrentValue(ContextMenu.PlacementProperty, PlacementMode.Bottom);
        if (menu.ReadLocalValue(DataContextProperty) == DependencyProperty.UnsetValue)
            menu.SetBinding(DataContextProperty, new Binding("PlacementTarget.DataContext") { Source = menu });
        menu.SetCurrentValue(ContextMenu.IsOpenProperty, true);
    }
}
