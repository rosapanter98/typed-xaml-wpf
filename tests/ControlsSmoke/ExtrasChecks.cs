using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class ExtrasChecks
{
    internal static async Task Run()
    {
        var tags = new ObservableCollection<string> { "wpf" };
        var added = new List<string>();
        var removed = new List<string>();

        var skeleton = new Skeleton { Width = 180, Height = 20, IsCircular = true };
        var drawer = new Drawer { Header = "Inspector", IsOpen = true, PaneWidth = 280, Content = new TextBlock { Text = "Details" } };
        var tagInput = new TagInput { Tags = tags, MaxTags = 3 };
        tagInput.TagAdded += (_, value) => added.Add(value);
        tagInput.TagRemoved += (_, value) => removed.Add(value);

        var panel = new StackPanel();
        panel.Children.Add(skeleton);
        panel.Children.Add(drawer);
        panel.Children.Add(tagInput);

        var window = new Window { Content = panel, Width = 420, Height = 360, ShowInTaskbar = false };
        window.Resources.MergedDictionaries.Add(new Theme());
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var surface = (Border)skeleton.Template.FindName("PART_Surface", skeleton);
        Require(surface.CornerRadius == new CornerRadius(9999), "Circular skeleton corner radius");
        skeleton.IsAnimating = false;
        Require(Math.Abs(surface.Opacity - 1.0) < 0.001, "Stopping skeleton animation restores opacity");

        var pane = (Border)drawer.Template.FindName("PART_Pane", drawer);
        var closeButton = (Button)drawer.Template.FindName("PART_CloseButton", drawer);
        Require(pane.Visibility == Visibility.Visible && Math.Abs(pane.Width - 280) < 0.01, "Open drawer pane visible");
        closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!drawer.IsOpen && pane.Visibility == Visibility.Collapsed, "Close button collapses drawer");

        Require(tagInput.TryAddTag("xaml"), "TagInput adds unique tag");
        Require(!tagInput.TryAddTag("XAML"), "TagInput blocks case-insensitive duplicate");
        Require(tagInput.TryAddTag("mvvm"), "TagInput adds up to MaxTags");
        Require(!tagInput.TryAddTag("overflow"), "TagInput respects MaxTags");
        Require(tags.SequenceEqual(["wpf", "xaml", "mvvm"]) && added.SequenceEqual(["xaml", "mvvm"]), "TagInput collection and TagAdded event");
        Require(tagInput.RemoveTag("xaml") && tags.SequenceEqual(["wpf", "mvvm"]) && removed.SequenceEqual(["xaml"]), "TagInput removes tag and raises TagRemoved");

        window.Close();
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
