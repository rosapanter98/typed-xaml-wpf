using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class Navigation27Checks
{
    internal static async Task Run()
    {
        string longName = "Utstyrsadministrasjon for alle prosjektområdene";
        var path = new ObservableCollection<string> { "Home", longName, "Returns" };
        var navigate = new RoutedCommand();
        object? destination = null;
        var crumbs = new Breadcrumbs { ItemsSource = path, NavigateCommand = navigate };
        var pages = new NavigationView { ItemsSource = path.ToArray(), SelectedItem = path[0] };
        var window = new Window
        {
            Width = 300, Height = 400, ShowInTaskbar = false,
            Content = new StackPanel { Children = { crumbs, pages } }
        };
        window.CommandBindings.Add(new CommandBinding(navigate, (_, e) => destination = e.Parameter,
            (_, e) => e.CanExecute = Equals(e.Parameter, "Home")));
        try
        {
            window.Show();
            window.Activate();
            CommandManager.InvalidateRequerySuggested();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var home = Link(0)!;
            Check(home.Focus() && new ButtonAutomationPeer(home).GetName() == "Home", "Accessible breadcrumb");
            Check(Link(1) is { IsEnabled: false } && Link(2) == null, "Disabled ancestor and current location");
            Press(home, Key.Enter);
            Check(ReferenceEquals(destination, path[0]), "Enter must navigate to the original location");
            path.RemoveAt(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Link(1) == null, "Shortening the path makes its new leaf non-interactive");
            path.Add("Loans");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Link(1) != null && Link(2) == null, "Extending the path restores its former leaf as a link");

            var rail = (ListBox)pages.Template.FindName("PART_Rail", pages);
            var first = (ListBoxItem)rail.ItemContainerGenerator.ContainerFromIndex(0);
            Check(first.Focus(), "Focus the expanded rail");
            pages.IsCompact = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(rail.ActualWidth == pages.CompactPaneWidth && rail.IsKeyboardFocusWithin,
                "Compacting the rail preserves keyboard focus");
            Press(first, Key.Down);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var second = (ListBoxItem)rail.ItemContainerGenerator.ContainerFromIndex(1);
            Check(Equals(pages.SelectedItem, longName) && AutomationProperties.GetName(second) == longName &&
                  Equals(second.ToolTip, longName), "Compact rail keeps the full label and keyboard selection");
            Program.Render((UIElement)window.Content, "compact-rail", scale: 2);
            pages.IsCompact = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(rail.ActualWidth == pages.PaneWidth && Equals(pages.SelectedItem, longName),
                "Expanding the rail preserves the current page");

            var labels = new Style(typeof(ListBoxItem), (Style)pages.FindResource(Theme.Key("ListBoxItem")));
            labels.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding("Label")));
            labels.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Label")));
            pages.RailItemStyle = labels;
            pages.ItemsSource = new[] { new { Label = "Equipment" }, new { Label = "Loans" } };
            pages.IsCompact = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var loanItem = (ListBoxItem)rail.ItemContainerGenerator.ContainerFromIndex(1);
            Check(UIElementAutomationPeer.CreatePeerForElement(loanItem)?.GetName() == "Loans" && Equals(loanItem.ToolTip, "Loans"),
                "A rail style can name object pages independently of the icon template");
        }
        finally { window.Close(); }

        Button? Link(int index)
        {
            var item = (ContentControl)crumbs.ItemContainerGenerator.ContainerFromIndex(index);
            return item.Template.FindName("Link", item) as Button;
        }
    }

    private static void Press(FrameworkElement target, Key key) =>
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        });

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
