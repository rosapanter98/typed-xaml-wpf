using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>One menu trigger, with no separate primary command.</summary>
[TemplatedControl]
public sealed partial class DropDownButton : Control
{
    [Part] private partial ButtonBase? TriggerButton { get; }

    public DropDownButton() => Unloaded += (_, _) => ButtonMenu.Detach(Menu, TriggerButton);

    [DependencyProperty] public partial string? Text { get; set; }

    [DependencyProperty(Changed = nameof(MenuChanged))]
    public partial ContextMenu? Menu { get; set; }

    private void MenuChanged(ContextMenu? previous, ContextMenu? current) => ButtonMenu.Detach(previous, TriggerButton);
    partial void OnPartsDetaching() => ButtonMenu.Detach(Menu, TriggerButton);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        ButtonMenu.HandleKey(e, Menu, TriggerButton);
    }

    [OnClick(nameof(TriggerButton))]
    private void Open() => ButtonMenu.Open(Menu, TriggerButton);
}
