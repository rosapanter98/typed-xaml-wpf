using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class LifetimeChecks
{
    internal static void Run()
    {
        var unloadedRule = CreateUnloadedHideBelow();
        Collect();
        Require(!unloadedRule.TryGetTarget(out _), "Unloaded element with Layout.HideBelow must be collectible.");

        var theme = CreateTheme();
        Collect();
        Require(!theme.TryGetTarget(out _), "Unreferenced Theme dictionary must be collectible.");

        var longLivedItems = new ObservableCollection<string> { "Camera", "Tripod" };
        var editor = ShowAndCloseCollectionEditor(longLivedItems);
        Collect();
        Require(!editor.TryGetTarget(out _), "Closed CollectionEditor must not stay rooted by its ItemsSource.");
        GC.KeepAlive(longLivedItems);

        var neverCompletes = new TaskCompletionSource<System.Collections.IEnumerable>();
        var picker = DismissPicker(neverCompletes.Task);
        Collect();
        Require(!picker.TryGetTarget(out _), "A provider ignoring cancellation must not retain a dismissed picker.");
        GC.KeepAlive(neverCompletes);

        var persistentForm = new Form();
        var summary = ShowAndCloseChangeSummary(persistentForm);
        Collect();
        Require(!summary.TryGetTarget(out _), "A closed summary must detach from a form kept alive by another view.");
        GC.KeepAlive(persistentForm);

        var notifications = ShowAndCloseNotificationHost();
        Collect();
        Require(!notifications.TryGetTarget(out _), "Closed NotificationHost must stop its timer and be collectible.");

        var sharedTheme = new Theme { Mode = PaletteMode.Light };
        var themedWindow = ShowAndCloseStyledWindow(sharedTheme);
        Collect();
        Require(!themedWindow.TryGetTarget(out _), "Closed Window with WindowAppearance must detach from shared Theme and be collectible.");
        GC.KeepAlive(sharedTheme);

        var loadingGrid = ShowAndCloseStateOverlay();
        Collect();
        Require(!loadingGrid.TryGetTarget(out _), "Closed Window with State.Loading overlay must detach LayoutUpdated and be collectible.");

        var animatedControls = ShowAndCloseAnimatedControls();
        Collect();
        Require(!animatedControls.TryGetTarget(out _), "Closed Window with active Skeleton and ProgressRing must stop animations and be collectible.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<AutoCompleteBox> DismissPicker(Task<System.Collections.IEnumerable> request)
    {
        var picker = new AutoCompleteBox { Delay = 0, SuggestAsync = (_, _) => request };
        picker.Text = "query";
        Require(picker.SearchState == SuggestionState.Loading, "A provider query must have started.");
        picker.Text = "";
        return new WeakReference<AutoCompleteBox>(picker);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<ChangeSummary> ShowAndCloseChangeSummary(Form form)
    {
        var summary = new ChangeSummary { Target = form };
        var window = new Window { Content = summary, Width = 300, Height = 200, ShowInTaskbar = false };
        window.Show();
        Pump(DispatcherPriority.ApplicationIdle);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<ChangeSummary>(summary);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<StackPanel> ShowAndCloseAnimatedControls()
    {
        var panel = new StackPanel();
        panel.Children.Add(new Skeleton { Width = 120, Height = 16, IsAnimating = true });
        panel.Children.Add(new ProgressRing { Width = 24, Height = 24, IsActive = true });
        panel.Children.Add(new CopyButton { Value = "sample" });
        panel.Children.Add(new FileDropZone { Accept = ".png" });
        panel.Children.Add(new HotkeyBox());
        panel.Children.Add(new PinCodeBox { Length = 4, Code = "1234" });
        panel.Children.Add(new TransitionContentControl { Transition = ContentTransition.Fade, Content = "Hello" });
        var clipped = new Border { Width = 40, Height = 40 };
        Clip.SetRadius(clipped, 8);
        panel.Children.Add(clipped);
        panel.Children.Add(new EmptyState { Title = "Empty", Description = "Nothing here" });
        panel.Children.Add(new SplitContainer { Height = 80, Pane1 = "A", Pane2 = "B" });
        var window = new Window { Content = panel, Width = 300, Height = 200, ShowInTaskbar = false };
        window.Resources.MergedDictionaries.Add(new Theme());
        new WindowInteropHelper(window).EnsureHandle();
        window.Show();
        Pump(DispatcherPriority.ApplicationIdle);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<StackPanel>(panel);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Grid> ShowAndCloseStateOverlay()
    {
        var grid = new Grid();
        grid.Children.Add(new TextBox());
        State.SetLoading(grid, true);
        var window = new Window { Content = grid, Width = 300, Height = 200, ShowInTaskbar = false };
        new WindowInteropHelper(window).EnsureHandle();
        window.Show();
        Pump(DispatcherPriority.ApplicationIdle);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<Grid>(grid);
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
    private static WeakReference<CollectionEditor> ShowAndCloseCollectionEditor(ObservableCollection<string> items)
    {
        var editor = new CollectionEditor { ItemsSource = items };
        var window = new Window { Content = editor, Width = 320, Height = 240, ShowInTaskbar = false, ShowActivated = false };
        _ = new WindowInteropHelper(window).EnsureHandle();
        window.Measure(new Size(320, 240));
        window.Arrange(new Rect(0, 0, 320, 240));
        Pump(DispatcherPriority.ApplicationIdle);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<CollectionEditor>(editor);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<NotificationHost> ShowAndCloseNotificationHost()
    {
        var host = new NotificationHost();
        var window = new Window { Content = host, Width = 320, Height = 120, ShowInTaskbar = false, ShowActivated = false };
        _ = new WindowInteropHelper(window).EnsureHandle();
        window.Measure(new Size(320, 120));
        window.Arrange(new Rect(0, 0, 320, 120));
        Pump(DispatcherPriority.ApplicationIdle);
        host.Show("Saved.", Severity.Success, TimeSpan.FromMinutes(1));
        Pump(DispatcherPriority.ApplicationIdle);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<NotificationHost>(host);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Window> ShowAndCloseStyledWindow(Theme sharedTheme)
    {
        var window = new Window { Width = 240, Height = 160, ShowInTaskbar = false, ShowActivated = false };
        window.Resources.MergedDictionaries.Add(sharedTheme);
        WindowAppearance.SetSyncTitleBar(window, true);
        WindowAppearance.SetBackdrop(window, WindowBackdrop.Mica);
        _ = new WindowInteropHelper(window).EnsureHandle();
        Pump(DispatcherPriority.ApplicationIdle);
        sharedTheme.Mode = PaletteMode.Dark;
        Pump(DispatcherPriority.ApplicationIdle);
        WindowAppearance.SetBackdrop(window, WindowBackdrop.None);
        window.Close();
        Pump(DispatcherPriority.ApplicationIdle);
        return new WeakReference<Window>(window);
    }

    private static void Pump(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    internal static void Collect()
    {
        for (int i = 0; i < 6; i++)
        {
            Pump(DispatcherPriority.SystemIdle);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
