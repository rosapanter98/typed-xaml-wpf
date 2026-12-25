using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.SourceAssembly)]

namespace TypedXaml.Wpf.Controls;

public enum PaletteMode { System, Light, Dark, HighContrast }
public enum ThemeDensity { Normal, Compact }

/// <summary>Locally scoped palette. Only the controls using its keys are styled.</summary>
public sealed class Theme : ResourceDictionary
{
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly ResourceDictionary styles;
    private PaletteMode mode;
    private ThemeDensity density;
    private bool applyToStockControls;
    private Color accent = Color.FromRgb(35, 91, 196);

    private static readonly (Type ControlType, string Key)[] StockStyleBindings =
    [
        (typeof(Button), "Tx.Button"),
        (typeof(TextBox), "Tx.TextBox"),
        (typeof(ListBox), "Tx.ListBox"),
        (typeof(ComboBox), "Tx.ComboBox"),
        (typeof(CheckBox), "Tx.CheckBox"),
        (typeof(RadioButton), "Tx.RadioButton"),
        (typeof(TabControl), "Tx.TabControl"),
        (typeof(TabItem), "Tx.TabItem"),
        (typeof(DataGrid), "Tx.DataGrid"),
        (typeof(ScrollBar), "Tx.ScrollBar"),
        (typeof(ToolTip), "Tx.ToolTip"),
        (typeof(ContextMenu), "Tx.ContextMenu"),
        (typeof(MenuItem), "Tx.MenuItem")
    ];

    public Theme()
    {
        styles = new ResourceDictionary
        {
            Source = new Uri("/TypedXaml.Wpf.Controls;component/Themes/Primitives.xaml", UriKind.Relative)
        };
        MergedDictionaries.Add(styles);
        foreach (string name in styles.Keys.OfType<string>().Where(name => name.StartsWith("Tx.", StringComparison.Ordinal)))
            this[Key(name[3..])] = new StyleAlias(styles, name);
        Set("Font", fontFamily);
        RefreshDensity();
        RefreshColors();
        Preferences.Watch(this);
    }

    private sealed record StyleAlias(ResourceDictionary Source, string Key);

    // Keep WPF's BAML entries deferred until the matching scoped key is read.
    protected override void OnGettingValue(object key, ref object value, out bool canCache)
    {
        if (value is StyleAlias alias)
        {
            value = alias.Source[alias.Key];
            canCache = true;
            return;
        }
        base.OnGettingValue(key, ref value, out canCache);
    }

    public PaletteMode Mode
    {
        get => mode;
        set
        {
            if (mode == value) return;
            mode = value;
            if (ResolveMode() != EffectiveMode) RefreshColors();
        }
    }

    public ThemeDensity Density
    {
        get => density;
        set { if (density != value) { density = value; RefreshDensity(); } }
    }

    private FontFamily fontFamily = new("Segoe UI");
    private double? fontSize;
    private double? spacing;

    public FontFamily FontFamily
    {
        get => fontFamily;
        set { fontFamily = value ?? throw new ArgumentNullException(nameof(value)); Set("Font", value); }
    }

    /// <summary>Leave unset to inherit the host's text size.</summary>
    public double? FontSize
    {
        get => fontSize;
        set
        {
            if (value is double size && (!double.IsFinite(size) || size <= 0 || size > 35791))
                throw new ArgumentOutOfRangeException(nameof(value));
            fontSize = value;
            if (value.HasValue) Set("FontSize", value.Value);
            else { Remove(Key("FontSize")); Remove("Tx.FontSize"); }
        }
    }

    /// <summary>Card header gap in DIPs. Null follows the density preset.</summary>
    public double? Spacing
    {
        get => spacing;
        set
        {
            if (value is double gap && (!double.IsFinite(gap) || gap < 0))
                throw new ArgumentOutOfRangeException(nameof(value));
            spacing = value;
            RefreshSpacing();
        }
    }

    private void RefreshSpacing()
    {
        double gap = spacing ?? (density == ThemeDensity.Compact ? 8 : 12);
        Set("Spacing", gap);
        Set("HeaderMargin", new Thickness(0, 0, 0, gap));
        Set("CardPadding", new Thickness(1.5 * gap));
    }

    private bool useSystemAccent;

    /// <summary>Follow Windows colorization, keeping Accent for when this option is turned off.</summary>
    public bool UseSystemAccent
    {
        get => useSystemAccent;
        set { if (useSystemAccent != value) { useSystemAccent = value; RefreshColors(); } }
    }

    /// <summary>When true, applies themed implicit styles to stock WPF controls in scope.</summary>
    public bool ApplyToStockControls
    {
        get => applyToStockControls;
        set
        {
            if (applyToStockControls == value) return;
            applyToStockControls = value;
            foreach (var (controlType, key) in StockStyleBindings)
            {
                if (value) this[controlType] = new StyleAlias(styles, key);
                else Remove(controlType);
            }
        }
    }

    public Color Accent
    {
        get => accent;
        set { if (accent != value) { accent = value; RefreshColors(); } }
    }

    public PaletteMode EffectiveMode { get; private set; }

    internal event EventHandler? EffectiveModeChanged;

    public static ComponentResourceKey Key(string name) => new(typeof(Theme), name);

    private void Set(string name, object value)
    {
        this[Key(name)] = value;
        this["Tx." + name] = value;
    }

    private PaletteMode ResolveMode() => SystemParameters.HighContrast ? PaletteMode.HighContrast :
        mode != PaletteMode.System ? mode : SystemUsesLight() ? PaletteMode.Light : PaletteMode.Dark;

    private void RefreshColors()
    {
        var previousMode = EffectiveMode;
        EffectiveMode = ResolveMode();
        bool contrast = EffectiveMode == PaletteMode.HighContrast;
        bool dark = EffectiveMode == PaletteMode.Dark;
        void Brush(string name, int light, int night, Color system)
        {
            var rgb = dark ? night : light;
            var color = contrast ? system : Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            Set(name, Frozen(color));
        }

        Brush("Background", 0xF5F7FA, 0x121720, SystemColors.WindowColor);
        Brush("Surface", 0xFFFFFF, 0x202733, SystemColors.WindowColor);
        Brush("SurfaceAlt", 0xEEF2F7, 0x19202B, SystemColors.ControlColor);
        Brush("Text", 0x182338, 0xF2F5FC, SystemColors.WindowTextColor);
        Brush("Muted", 0x50617B, 0xB5C1D4, SystemColors.WindowTextColor);
        Brush("Border", 0xABB9CB, 0x647691, SystemColors.WindowTextColor);
        Brush("Hover", 0xEBF0F8, 0x313D50, SystemColors.ControlColor);
        Brush("Selected", 0xDDEBFF, 0x253F67, SystemColors.HighlightColor);
        Brush("Success", 0x116641, 0x8AE5BC, SystemColors.WindowTextColor);
        Brush("SuccessSurface", 0xDEF6E9, 0x103C32, SystemColors.WindowColor);
        Brush("Warning", 0x874D09, 0xFFDA86, SystemColors.WindowTextColor);
        Brush("WarningSurface", 0xFFF0D2, 0x503916, SystemColors.WindowColor);
        Brush("Error", 0xA0293C, 0xFFB4BE, SystemColors.WindowTextColor);
        Brush("ErrorSurface", 0xFFE8EB, 0x4A2332, SystemColors.WindowColor);
        Brush("Info", 0x194F9E, 0xACD4FF, SystemColors.WindowTextColor);
        Brush("InfoSurface", 0xE5F0FF, 0x203D62, SystemColors.WindowColor);
        var color = useSystemAccent && !contrast ? SystemParameters.WindowGlassColor : accent;
        var primary = contrast ? SystemColors.HighlightColor : Color.FromRgb(color.R, color.G, color.B);
        var foreground = contrast ? SystemColors.HighlightTextColor : Luminance(primary) > .179 ? Colors.Black : Colors.White;
        Set("Accent", Frozen(primary));
        Set("OnAccent", Frozen(foreground));
        Set("Focus", Frozen(contrast ? SystemColors.HighlightColor : dark && Luminance(primary) < .33
            ? Color.FromRgb(146, 193, 255) : !dark && Luminance(primary) > .3 ? Color.FromRgb(31, 78, 152) : primary));
        Set("SelectionText", contrast ? SystemColors.HighlightTextBrush : this["Tx.Text"]);
        if (EffectiveMode != previousMode) EffectiveModeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshDensity()
    {
        bool compact = density == ThemeDensity.Compact;
        Set("Radius", new CornerRadius(compact ? 4 : 6));
        Set("Padding", compact ? new Thickness(8, 3, 8, 3) : new Thickness(11, 6, 11, 6));
        Set("Height", compact ? 29d : 36d);
        Set("SmallHeight", compact ? 24d : 30d);
        Set("LargeHeight", compact ? 36d : 44d);
        Set("SmallPadding", compact ? new Thickness(6, 2, 6, 2) : new Thickness(9, 3, 9, 3));
        Set("LargePadding", compact ? new Thickness(12, 5, 12, 5) : new Thickness(16, 8, 16, 8));
        RefreshSpacing();
        Set("CardRadius", new CornerRadius(compact ? 6 : 10));
    }

    private static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static bool SystemUsesLight()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is not 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return Luminance(SystemColors.WindowColor) > .5;
        }
    }

    // A static system event must never root a window's resource dictionary.
    private static class Preferences
    {
        private static readonly List<WeakReference<Theme>> Watchers = [];

        static Preferences()
        {
            SystemEvents.UserPreferenceChanged += Changed;
            SystemParameters.StaticPropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SystemParameters.WindowGlassColor)) Refresh(accentOnly: true);
            };
        }

        internal static void Watch(Theme theme)
        {
            lock (Watchers)
            {
                Watchers.RemoveAll(item => !item.TryGetTarget(out _));
                Watchers.Add(new(theme));
            }
        }

        private static void Changed(object sender, UserPreferenceChangedEventArgs args) => Refresh(accentOnly: false);

        private static void Refresh(bool accentOnly)
        {
            lock (Watchers)
            {
                for (int i = Watchers.Count - 1; i >= 0; i--)
                {
                    if (!Watchers[i].TryGetTarget(out var theme))
                    {
                        Watchers.RemoveAt(i);
                        continue;
                    }
                    if ((!accentOnly || theme.useSystemAccent) && !theme.dispatcher.HasShutdownStarted)
                        theme.dispatcher.InvokeAsync(theme.RefreshColors, DispatcherPriority.Background);
                }
            }
        }
    }
}

/// <summary>Resolve a key from a local palette or the assembly's fallback theme.</summary>
[MarkupExtensionReturnType(typeof(ComponentResourceKey))]
public sealed class ThemeKeyExtension(string name) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Theme.Key(name);
}
