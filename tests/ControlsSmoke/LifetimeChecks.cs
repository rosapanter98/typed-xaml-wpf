using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class LifetimeChecks
{
    internal static async Task Run()
    {
        var unloadedRule = CreateUnloadedHideBelow();
        await Collect();
        Require(!unloadedRule.TryGetTarget(out _), "Unloaded element with Layout.HideBelow must be collectible.");

        var theme = CreateTheme();
        await Collect();
        Require(!theme.TryGetTarget(out _), "Unreferenced Theme dictionary must be collectible.");

        var longLivedItems = new ObservableCollection<string> { "Camera", "Tripod" };
        var editor = await ShowAndCloseCollectionEditor(longLivedItems);
        await Collect();
        Require(!editor.TryGetTarget(out _), "Closed CollectionEditor must not stay rooted by its ItemsSource.");
        GC.KeepAlive(longLivedItems);

        var notifications = await ShowAndCloseNotificationHost();
        await Collect();
        Require(!notifications.TryGetTarget(out _), "Closed NotificationHost must stop its timer and be collectible.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Border> CreateUnloadedHideBelow()
    {
        var child = new Border();
        Layout.SetHideBelow(child, 400);
        return new WeakReference<Border>(child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Theme> CreateTheme()
    {
        var theme = new Theme { Mode = PaletteMode.System, UseSystemAccent = true };
        return new WeakReference<Theme>(theme);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference<CollectionEditor>> ShowAndCloseCollectionEditor(ObservableCollection<string> items)
    {
        var editor = new CollectionEditor { ItemsSource = items };
        var window = new Window { Content = editor, Width = 320, Height = 240, ShowInTaskbar = false };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Close();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return new WeakReference<CollectionEditor>(editor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference<NotificationHost>> ShowAndCloseNotificationHost()
    {
        var host = new NotificationHost();
        var window = new Window { Content = host, Width = 320, Height = 120, ShowInTaskbar = false };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        host.Show("Saved.", Severity.Success, TimeSpan.FromMinutes(1));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Close();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return new WeakReference<NotificationHost>(host);
    }

    private static async Task Collect()
    {
        for (int i = 0; i < 4; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
