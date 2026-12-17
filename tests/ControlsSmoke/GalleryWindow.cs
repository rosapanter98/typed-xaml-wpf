using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal sealed class GalleryWindow : Window
{
    internal readonly Gallery Basic = new();
    internal readonly SurfacesGallery Surfaces = new();
    internal readonly SettingsGallery Settings = new();
    internal readonly MoreControls More = new();
    internal readonly TabControl Tabs = new();
    internal readonly ComboBox Mode = new() { ItemsSource = Enum.GetValues<PaletteMode>(), MinWidth = 140 };
    internal readonly ComboBox Backdrop = new() { ItemsSource = Enum.GetValues<WindowBackdrop>(), MinWidth = 110 };
    internal readonly CheckBox Compact = new() { Content = "_Compact", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Theme palette = new();

    internal GalleryWindow()
    {
        Title = "Typed XAML for WPF · Controls";
        Width = 920;
        Height = Math.Min(850, SystemParameters.WorkArea.Height);
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Resources.MergedDictionaries.Add(palette);
        WindowAppearance.SetSyncTitleBar(this, true);
        var body = new DockPanel { Margin = new Thickness(12) };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        toolbar.Children.Add(new Label { Content = "_Theme", Target = Mode });
        toolbar.Children.Add(Mode);
        toolbar.Children.Add(new Label { Content = "_Backdrop", Target = Backdrop, Margin = new Thickness(12, 0, 0, 0) });
        toolbar.Children.Add(Backdrop);
        toolbar.Children.Add(Compact);
        Mode.SelectionChanged += (_, _) => palette.Mode = (PaletteMode)Mode.SelectedItem;
        Mode.SelectedItem = PaletteMode.System;
        Backdrop.SelectionChanged += (_, _) => WindowAppearance.SetBackdrop(this, (WindowBackdrop)Backdrop.SelectedItem);
        Backdrop.SelectedItem = WindowBackdrop.None;
        Compact.Checked += (_, _) => palette.Density = ThemeDensity.Compact;
        Compact.Unchecked += (_, _) => palette.Density = ThemeDensity.Normal;
        DockPanel.SetDock(toolbar, Dock.Top);
        body.Children.Add(toolbar);
        body.Children.Add(Tabs);
        Add("Controls", Basic);
        Add("Specialized editors", More);
        Add("Buttons and cards", Surfaces);
        Add("Settings", Settings);
        Content = body;
    }

    internal async Task VerifySurfaces()
    {
        Tabs.SelectedIndex = 2;
        Mode.SelectedItem = PaletteMode.Light;
        await Surfaces.Verify(palette);
        Tabs.SelectedIndex = 3;
        await Settings.Verify(palette);
    }

    private void Add(string title, UserControl page) =>
        Tabs.Items.Add(new TabItem { Header = title, Padding = new Thickness(12, 6, 12, 6),
            Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
}
