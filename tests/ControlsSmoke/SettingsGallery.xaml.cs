using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class SettingsGallery : UserControl
{
    public SettingsGallery() => InitializeComponent();

    private void SelectDuration(object sender, RoutedEventArgs e) => Duration.Text = (string)((MenuItem)sender).Header;

    internal async Task Verify(Theme palette)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var header = (ToggleButton)Returns.Template.FindName("HeaderSite", Returns);
        var expand = UIElementAutomationPeer.CreatePeerForElement(Returns)?.GetPattern(PatternInterface.ExpandCollapse)
            as IExpandCollapseProvider;
        Check(!Inspection.IsVisible && expand?.ExpandCollapseState == ExpandCollapseState.Collapsed &&
              new ToggleButtonAutomationPeer(header).GetName() == "Returns" && header.Focus(), "Accessible group header");
        Program.Render(this, "settings-closed");
        Press(header, Key.Space, Keyboard.KeyDownEvent);
        Press(header, Key.Space, Keyboard.KeyUpEvent);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(Inspection.IsVisible && expand?.ExpandCollapseState == ExpandCollapseState.Expanded, "Space opens the group");
        var trigger = (Button)Duration.Template.FindName("PART_TriggerButton", Duration);
        Check(trigger.Focus() && new ButtonAutomationPeer(trigger).GetName() == "14 days", "Accessible menu trigger");
        Duration.DataContext = new object();
        var menu = Duration.Menu!;
        Press(trigger, Key.F4, Keyboard.PreviewKeyDownEvent);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(menu.IsOpen && menu.PlacementTarget == trigger && menu.DataContext == Duration.DataContext, "F4 menu and context");
        Program.Render(menu, "settings-menu");
        menu.IsOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        trigger.Focus();
        Press(trigger, Key.Enter, Keyboard.KeyDownEvent);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(menu.IsOpen, "Enter opens the menu");
        Duration.Menu = null;
        Check(!menu.IsOpen && menu.PlacementTarget == null && !trigger.IsEnabled, "Missing menu must detach and disable");
        Check(menu.ReadLocalValue(DataContextProperty) == DependencyProperty.UnsetValue, "Detach the temporary context");
        var custom = new object();
        var style = new Style(typeof(ContextMenu));
        style.Setters.Add(new Setter(DataContextProperty, custom));
        var styled = new ContextMenu { Style = style };
        styled.Items.Add(new MenuItem {Header="Styled"});
        Duration.Menu = styled;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(styled.DataContext == custom, "Applied menu style");
        Press(trigger, Key.F4, Keyboard.PreviewKeyDownEvent);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(styled.IsOpen && styled.DataContext == custom, "Respect a menu style's data context");
        Duration.Menu = menu;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(styled.DataContext == custom, "Detaching preserves the menu's own context");
        Check(trigger.Focus(), "Focus a sibling before closing a group");
        Returns.IsExpanded = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(trigger.IsKeyboardFocused, "Collapsing another group must not steal focus");
        Returns.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(Inspection.Focus(), "Focus a setting before closing its group");
        Returns.IsExpanded = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(header.IsKeyboardFocused, "Collapsing a focused group restores focus to its header");
        Returns.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Inspection.Focus();
        palette.Accent = Colors.OrangeRed;
        palette.UseSystemAccent = true;
        foreach (var mode in new[] { PaletteMode.Light, PaletteMode.Dark, PaletteMode.HighContrast })
        {
            palette.Mode = mode;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var system = SystemParameters.WindowGlassColor;
            var expected = palette.EffectiveMode == PaletteMode.HighContrast ? SystemColors.HighlightColor
                : Color.FromRgb(system.R, system.G, system.B);
            Check(((SolidColorBrush)palette["Tx.Accent"]).Color == expected && Reminders.Background == palette["Tx.Surface"] &&
                  Returns.Foreground == palette["Tx.Text"] && trigger.IsEnabled && Inspection.IsVisible, "Live settings palette");
            Program.Render(this, "settings-" + mode);
        }
        palette.UseSystemAccent = false;
        palette.Mode = PaletteMode.Light;
        Check(SystemParameters.HighContrast || ((SolidColorBrush)palette["Tx.Accent"]).Color == Colors.OrangeRed,
            "Turning system accent off restores the app color");
    }

    private static void Press(FrameworkElement target, Key key, RoutedEvent routedEvent) =>
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key)
            { RoutedEvent = routedEvent });

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
