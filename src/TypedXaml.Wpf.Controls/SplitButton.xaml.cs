using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class SplitButton : Control
{
    [Part]
    private partial ButtonBase? More { get; }

    public SplitButton() => Unloaded += (_, _) => Detach(Menu);

    [DependencyProperty] public partial string? Text { get; set; }
    [DependencyProperty] public partial ICommand? Command { get; set; }
    [DependencyProperty] public partial object? CommandParameter { get; set; }
    [DependencyProperty(Changed = nameof(MenuChanged))]
    public partial ContextMenu? Menu { get; set; }

    private void MenuChanged(ContextMenu? previous, ContextMenu? current) => Detach(previous);
    partial void OnPartsDetaching() => Detach(Menu);

    private void Detach(ContextMenu? menu) => ButtonMenu.Detach(menu, More);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        ButtonMenu.HandleKey(e, Menu, More);
    }

    [OnClick(nameof(More))]
    private void Open() => ButtonMenu.Open(Menu, More);
}

internal static class ButtonMenu
{
    private static readonly Binding OwnerContext = new("PlacementTarget.DataContext") { RelativeSource = RelativeSource.Self };

    internal static void Detach(ContextMenu? menu, ButtonBase? target)
    {
        if (menu == null || target == null || menu.PlacementTarget != target) return;
        menu.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        menu.SetCurrentValue(ContextMenu.PlacementTargetProperty, null);
        if (ReferenceEquals(BindingOperations.GetBinding(menu, FrameworkElement.DataContextProperty), OwnerContext))
            BindingOperations.ClearBinding(menu, FrameworkElement.DataContextProperty);
    }

    internal static void HandleKey(KeyEventArgs e, ContextMenu? menu, ButtonBase? target)
    {
        if (!e.Handled && menu != null && target is { IsEnabled: true } &&
            ((e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None) ||
             (e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt)))
        {
            Open(menu, target);
            e.Handled = true;
        }
    }

    internal static void Open(ContextMenu? menu, ButtonBase? target)
    {
        if (menu == null || target is not { IsEnabled: true }) return;
        menu.SetCurrentValue(ContextMenu.PlacementTargetProperty, target);
        menu.SetCurrentValue(ContextMenu.PlacementProperty, PlacementMode.Bottom);
        // A style can supply the menu's data context without setting a local value.
        if (DependencyPropertyHelper.GetValueSource(menu, FrameworkElement.DataContextProperty)
            is { BaseValueSource: BaseValueSource.Default, IsCurrent: false })
            menu.SetBinding(FrameworkElement.DataContextProperty, OwnerContext);
        menu.SetCurrentValue(ContextMenu.IsOpenProperty, true);
    }
}
