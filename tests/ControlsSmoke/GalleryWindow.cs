using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal sealed class GalleryWindow : Window
{
    internal readonly Gallery Basic = new();
    internal readonly SurfacesGallery Surfaces = new();
    internal readonly SettingsGallery Settings = new();
    internal readonly MoreControls More = new();
    internal readonly ExtrasGallery Extras = new();
    internal readonly TabControl Tabs = new();
    internal readonly ComboBox Mode = new() { ItemsSource = Enum.GetValues<PaletteMode>(), MinWidth = 140 };
    internal readonly ComboBox Backdrop = new() { ItemsSource = Enum.GetValues<WindowBackdrop>(), MinWidth = 110 };
    internal readonly CheckBox Compact = new() { Content = "_Compact", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    internal readonly CheckBox ShowXaml = new() { Content = "Show _XAML", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    internal readonly ComboBox SnippetPicker = new() { MinWidth = 220, DisplayMemberPath = nameof(GallerySnippet.Name) };
    internal readonly TextBox SnippetText = new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
        FontSize = 13,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(10, 8, 10, 8),
        Height = 160
    };
    internal readonly Button CopySnippet = new() { Content = "Copy XAML", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
    internal readonly Border SnippetPanel;
    private readonly Theme palette = new() { ApplyToStockControls = true };
    private readonly DispatcherTimer copyResetTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    internal GalleryWindow()
    {
        Title = "Typed XAML for WPF · Controls";
        Width = 980;
        Height = Math.Min(880, SystemParameters.WorkArea.Height);
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Resources.MergedDictionaries.Add(palette);
        SetResourceReference(BackgroundProperty, Theme.Key("Background"));
        SetResourceReference(ForegroundProperty, Theme.Key("Text"));
        WindowAppearance.SetSyncTitleBar(this, true);

        var body = new DockPanel { Margin = new Thickness(12) };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        toolbar.Children.Add(new Label { Content = "_Theme", Target = Mode });
        toolbar.Children.Add(Mode);
        toolbar.Children.Add(new Label { Content = "_Backdrop", Target = Backdrop, Margin = new Thickness(12, 0, 0, 0) });
        toolbar.Children.Add(Backdrop);
        toolbar.Children.Add(Compact);
        toolbar.Children.Add(ShowXaml);

        Mode.SelectionChanged += (_, _) => palette.Mode = (PaletteMode)Mode.SelectedItem;
        Mode.SelectedItem = PaletteMode.System;
        Backdrop.SelectionChanged += (_, _) =>
        {
            var backdrop = (WindowBackdrop)Backdrop.SelectedItem;
            WindowAppearance.SetBackdrop(this, backdrop);
            if (backdrop == WindowBackdrop.None)
                SetResourceReference(BackgroundProperty, Theme.Key("Background"));
            else
                Background = Brushes.Transparent;
        };
        Backdrop.SelectedItem = WindowBackdrop.None;
        Compact.Checked += (_, _) => palette.Density = ThemeDensity.Compact;
        Compact.Unchecked += (_, _) => palette.Density = ThemeDensity.Normal;

        SnippetPanel = BuildSnippetPanel();
        SnippetPanel.Visibility = Visibility.Collapsed;
        ShowXaml.Checked += (_, _) => SnippetPanel.Visibility = Visibility.Visible;
        ShowXaml.Unchecked += (_, _) => SnippetPanel.Visibility = Visibility.Collapsed;

        Tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, Tabs))
                RefreshSnippets();
        };
        SnippetPicker.SelectionChanged += (_, _) =>
        {
            if (SnippetPicker.SelectedItem is GallerySnippet snippet)
                SnippetText.Text = snippet.Xaml;
        };
        copyResetTimer.Tick += (_, _) =>
        {
            copyResetTimer.Stop();
            CopySnippet.Content = "Copy XAML";
        };
        CopySnippet.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(SnippetText.Text))
                return;
            try
            {
                Clipboard.SetText(SnippetText.Text);
                CopySnippet.Content = "Copied";
                copyResetTimer.Stop();
                copyResetTimer.Start();
            }
            catch
            {
                // Clipboard may be locked by another desktop process.
            }
        };

        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(SnippetPanel, Dock.Bottom);
        body.Children.Add(toolbar);
        body.Children.Add(SnippetPanel);
        body.Children.Add(Tabs);

        Add("Controls", Basic);
        Add("Specialized editors", More);
        Add("Buttons and cards", Surfaces);
        Add("Settings", Settings);
        Add("Extras", Extras);
        Tabs.SelectedIndex = 0;
        RefreshSnippets();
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

    private Border BuildSnippetPanel()
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var label = new Label { Content = "XAML _snippet", Target = SnippetPicker, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(CopySnippet, Dock.Right);
        header.Children.Add(label);
        header.Children.Add(CopySnippet);
        header.Children.Add(SnippetPicker);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(SnippetText);

        var border = new Border
        {
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, Theme.Key("Surface"));
        border.SetResourceReference(Border.BorderBrushProperty, Theme.Key("Border"));
        SnippetText.SetResourceReference(Control.BackgroundProperty, Theme.Key("Background"));
        SnippetText.SetResourceReference(Control.ForegroundProperty, Theme.Key("Text"));
        SnippetText.SetResourceReference(Control.BorderBrushProperty, Theme.Key("Border"));
        CopySnippet.SetResourceReference(FrameworkElement.StyleProperty, Theme.Key("Button"));
        return border;
    }

    private void RefreshSnippets()
    {
        var snippets = GallerySnippets.ForTab(Math.Max(0, Tabs.SelectedIndex));
        SnippetPicker.ItemsSource = snippets;
        if (snippets.Count > 0)
            SnippetPicker.SelectedIndex = 0;
    }

    private void Add(string title, UserControl page) =>
        Tabs.Items.Add(new TabItem { Header = title, Padding = new Thickness(12, 6, 12, 6),
            Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
}
