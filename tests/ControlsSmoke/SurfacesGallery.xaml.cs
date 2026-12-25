using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class SurfacesGallery : UserControl
{
    public SurfacesGallery() => InitializeComponent();

    internal async Task Verify(Theme palette)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (ButtonStyle.GetVariant(Save) != ButtonVariant.Primary || ButtonStyle.GetIcon(Save) != ButtonIcon.Save ||
            Save.Template.FindName("ButtonGlyph", Save) is not TextBlock { Text.Length: 1, IsVisible: true } ||
            !Equals(Save.Content, "Save changes") || Edit.MinHeight >= Save.MinHeight ||
            Save.Background != palette["Tx.Accent"] || Delete.Foreground != palette["Tx.Error"])
            throw new InvalidOperationException("The button aliases must select the corresponding glyph, size and color.");
        var custom = new Style(typeof(Button));
        var button = new Button { Style = custom };
        ButtonStyle.SetVariant(button, ButtonVariant.Danger);
        if (button.Style != custom) throw new InvalidOperationException("Explicit styles take precedence.");
        var peer = UIElementAutomationPeer.CreatePeerForElement(Remind);
        if (peer?.GetPattern(PatternInterface.Toggle) is not IToggleProvider toggle || !Remind.Focus())
            throw new InvalidOperationException("Switch is not keyboard and automation accessible.");
        toggle.Toggle();
        if (Remind.IsChecked != false) throw new InvalidOperationException("Toggle must change the checked state.");
        toggle.Toggle();
        var header = (ToggleButton)Options.Template.FindName("HeaderSite", Options);
        header.IsChecked = false;
        UpdateLayout();
        if (Options.IsExpanded || Edit.IsVisible) throw new InvalidOperationException("Collapsed content is visible.");
        Options.IsExpanded = true;
        UpdateLayout();
        if (!Edit.Focus()) throw new InvalidOperationException("Focusable action inside ExpandableSection.");
        Options.IsExpanded = false;
        UpdateLayout();
        if (!header.IsKeyboardFocused) throw new InvalidOperationException("Collapsing ExpandableSection must restore focus to its header.");
        Options.IsExpanded = true;
        Save.Focus();
        foreach (var mode in new[] { PaletteMode.Light, PaletteMode.Dark, PaletteMode.HighContrast })
        {
            palette.Mode = mode;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!Edit.IsVisible || Save.Background != palette["Tx.Accent"] || Delete.Foreground != palette["Tx.Error"] ||
                mode == PaletteMode.HighContrast && ((SolidColorBrush)Save.Foreground).Color != SystemColors.HighlightTextColor)
                throw new InvalidOperationException("Changing palette lost the button or section state.");
            Program.Render(this, "surfaces-" + mode);
        }
        palette.Mode = PaletteMode.Light;
        var scope = new Theme { FontFamily = new FontFamily("Arial"), FontSize = 18, Spacing = 6 };
        Details.Resources.MergedDictionaries.Add(scope);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (Save.FontFamily.Source != "Arial" || Save.FontSize != 18 || Details.Padding != new Thickness(9) ||
            FontSize != 15 || Equals(palette["Tx.Spacing"], scope["Tx.Spacing"]))
            throw new InvalidOperationException("Card typography and spacing should stay inside its own scope.");
        scope.Spacing = 8;
        scope.FontSize = 16;
        Remind.Content = "Send en påminnelse før utlånsperioden går ut";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (Save.FontSize != 16 || Details.Padding != new Thickness(12) || Remind.DesiredSize.Width > Remind.ActualWidth + 1)
            throw new InvalidOperationException("Changing local metrics clipped the translated switch or lost the style.");
        Program.Render(this, "surfaces-scaled", scale: 2);
        Details.Resources.MergedDictionaries.Remove(scope);
        var height = Save.MinHeight;
        palette.Density = ThemeDensity.Compact;
        if (Save.MinHeight >= height) throw new InvalidOperationException("Compact density did not reach the button.");
        palette.Density = ThemeDensity.Normal;
    }
}
