using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Opt-in Windows 11 system backdrop materials. Gracefully ignored on older Windows versions and High Contrast.</summary>
public enum WindowBackdrop { None, Mica, Acrylic, Tabbed }

/// <summary>Opt-in Windows 10/11 title bar dark mode and system backdrop integration for WPF windows.</summary>
public static class WindowAppearance
{
    public static readonly DependencyProperty SyncTitleBarProperty = DependencyProperty.RegisterAttached(
        "SyncTitleBar", typeof(bool), typeof(WindowAppearance), new PropertyMetadata(false, Changed));

    public static readonly DependencyProperty BackdropProperty = DependencyProperty.RegisterAttached(
        "Backdrop", typeof(WindowBackdrop), typeof(WindowAppearance), new PropertyMetadata(WindowBackdrop.None, Changed));

    [AttachedPropertyBrowsableForType(typeof(Window))]
    public static bool GetSyncTitleBar(Window window) => (bool)window.GetValue(SyncTitleBarProperty);
    public static void SetSyncTitleBar(Window window, bool value) => window.SetValue(SyncTitleBarProperty, value);

    [AttachedPropertyBrowsableForType(typeof(Window))]
    public static WindowBackdrop GetBackdrop(Window window) => (WindowBackdrop)window.GetValue(BackdropProperty);
    public static void SetBackdrop(Window window, WindowBackdrop value) => window.SetValue(BackdropProperty, value);

    /// <summary>Finds a theme declared on the window or its root content.</summary>
    internal static Theme? FindLocalTheme(Window window) => WindowController.FindInDictionary(window.Resources) ??
        (window.Content is FrameworkElement content ? WindowController.FindInDictionary(content.Resources) : null);

    private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller", typeof(WindowController), typeof(WindowAppearance));

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not Window window) return;
        var active = GetSyncTitleBar(window) || GetBackdrop(window) != WindowBackdrop.None;
        var controller = (WindowController?)window.GetValue(ControllerProperty);
        if (!active)
        {
            if (controller is not null)
            {
                controller.Apply();
                controller.Detach();
                window.ClearValue(ControllerProperty);
            }
            return;
        }
        if (controller is null)
        {
            controller = new WindowController(window);
            window.SetValue(ControllerProperty, controller);
        }
        controller.Apply();
    }

    private sealed class WindowController
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;
        private const int DwmwaSystemBackdropType = 38;

        private readonly Window window;
        private Theme? trackedTheme;
        private EventHandler? themeChangedHandler;
        private bool appliedBackdrop;
        private bool appliedBackdropBackground;
        private bool syncedTitleBar;
        private Color? originalCompositionBackground;

        internal WindowController(Window window)
        {
            this.window = window;
            window.SourceInitialized += OnSourceInitialized;
            window.Loaded += OnLoaded;
            window.Closed += OnClosed;
        }

        internal void Detach()
        {
            window.SourceInitialized -= OnSourceInitialized;
            window.Loaded -= OnLoaded;
            window.Closed -= OnClosed;
            WatchTheme(null);
            RestoreBackground();
        }

        private void OnSourceInitialized(object? sender, EventArgs args) => Apply();
        private void OnLoaded(object sender, RoutedEventArgs args) => Apply();
        private void OnClosed(object? sender, EventArgs args)
        {
            Detach();
            window.ClearValue(ControllerProperty);
        }

        private void OnThemeChanged(object? sender, EventArgs args) => Apply();

        internal void Apply()
        {
            var theme = FindTheme(window);
            WatchTheme(theme);

            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var mode = theme?.EffectiveMode ?? (SystemParameters.HighContrast ? PaletteMode.HighContrast : PaletteMode.Light);
            var sync = GetSyncTitleBar(window);
            if (sync || syncedTitleBar)
            {
                syncedTitleBar = sync;
                int dark = sync && mode == PaletteMode.Dark ? 1 : 0;
                if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                    _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
            }

            var backdrop = mode == PaletteMode.HighContrast ? WindowBackdrop.None : GetBackdrop(window);
            int dwmBackdrop = backdrop switch
            {
                WindowBackdrop.Mica => 2,
                WindowBackdrop.Acrylic => 3,
                WindowBackdrop.Tabbed => 4,
                _ => 1
            };

            if (backdrop != WindowBackdrop.None)
            {
                if (DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref dwmBackdrop, sizeof(int)) == 0)
                {
                    appliedBackdrop = true;
                    if (HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
                    {
                        originalCompositionBackground ??= target.BackgroundColor;
                        target.BackgroundColor = Colors.Transparent;
                    }
                    if (!appliedBackdropBackground)
                    {
                        window.SetCurrentValue(Control.BackgroundProperty, Brushes.Transparent);
                        appliedBackdropBackground = true;
                    }
                }
            }
            else if (appliedBackdrop)
            {
                appliedBackdrop = false;
                _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref dwmBackdrop, sizeof(int));
                RestoreBackground();
            }
        }

        private void RestoreBackground()
        {
            if (originalCompositionBackground is { } savedColor)
            {
                originalCompositionBackground = null;
                var handle = new WindowInteropHelper(window).Handle;
                if (handle != IntPtr.Zero && HwndSource.FromHwnd(handle)?.CompositionTarget is { } target)
                    target.BackgroundColor = savedColor;
            }
            if (!appliedBackdropBackground) return;
            appliedBackdropBackground = false;
            window.InvalidateProperty(Control.BackgroundProperty);
        }

        private void WatchTheme(Theme? theme)
        {
            if (ReferenceEquals(trackedTheme, theme)) return;
            if (trackedTheme is not null && themeChangedHandler is not null)
                trackedTheme.EffectiveModeChanged -= themeChangedHandler;
            trackedTheme = theme;
            themeChangedHandler = null;
            if (trackedTheme is not null)
            {
                var weak = new WeakReference<WindowController>(this);
                var currentTheme = trackedTheme;
                EventHandler? relay = null;
                relay = (s, e) =>
                {
                    if (weak.TryGetTarget(out var target)) target.OnThemeChanged(s, e);
                    else currentTheme.EffectiveModeChanged -= relay;
                };
                themeChangedHandler = relay;
                currentTheme.EffectiveModeChanged += relay;
            }
        }

        private static Theme? FindTheme(Window window)
        {
            if (FindLocalTheme(window) is { } local) return local;
            return Application.Current is { } app ? FindInDictionary(app.Resources) : null;
        }

        internal static Theme? FindInDictionary(ResourceDictionary? dictionary)
        {
            if (dictionary is null) return null;
            if (dictionary is Theme theme) return theme;
            for (int i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
                if (FindInDictionary(dictionary.MergedDictionaries[i]) is { } found) return found;
            return null;
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
