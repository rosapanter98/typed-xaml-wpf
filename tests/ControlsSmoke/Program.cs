using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--gallery"] or [])
            return new Application().Run(new GalleryWindow());
        if (args is not ["--verify-controls" or "--measure-form-edits" or "--measure-grid-fill"] ||
            !EquipmentCheckout.Verification.CheckoutProbeDesktop.IsPrivate())
            throw new InvalidOperationException("Run through eng/Test-Controls.ps1 on the private test desktop.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (args is ["--measure-form-edits" or "--measure-grid-fill"])
                {
                    if (args[0] == "--measure-grid-fill") GridFillBenchmark.Run();
                    else await FormEditingProbe.Run();
                    app.Shutdown(0);
                    return;
                }
                await VerifyGallery();
                await VerifyThemes();
                LayoutChecks.Run();
                await StateChecks.Run();
                await DetailChecks.Run();
                await GridPasteChecks.Run();
                await GridFillChecks.Run();
                await PagedRowsChecks.Run();
                await PagingChecks.Run();
                await InputChecks.Run();
                await FormChecks.Run();
                await GuardedCommandChecks.Run();
                await FormValidationChecks.Run();
                await FormHandlerChecks.Run();
                await FormNavigationChecks.Run();
                await FormDraftChecks.Run();
                await PendingInputChecks.Run();
                await EditorBehaviorChecks.Run();
                await SearchChecks.Run();
                await ControlTextChecks.Run();
                await Navigation27Checks.Run();
                await CommandPaletteChecks.Run();
                await AuthoringChecks.Run();
                await FeedbackChecks.Run();
                await SpecializedChecks.Run();
                await ExtrasChecks.Run();
                LifetimeChecks.Run();
                Console.WriteLine("Controls smoke passed.");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        return app.Run();
    }

    private static async Task VerifyThemes()
    {
        var theme = new Theme();
        foreach (string name in theme.MergedDictionaries.Single().Keys.OfType<string>().Where(key => key.StartsWith("Tx.", StringComparison.Ordinal)))
            Require(theme[name] is Style style && ReferenceEquals(style, theme[Theme.Key(name[3..])]), $"Scoped style alias {name}");
        Require(!theme.Contains(typeof(DataGrid)), "Stock styles are opt-in by default");
        theme.ApplyToStockControls = true;
        Require(theme[typeof(DataGrid)] is Style dgStyle && ReferenceEquals(dgStyle, theme["Tx.DataGrid"]) &&
                theme[typeof(TabControl)] is Style && theme[typeof(ScrollBar)] is Style,
            "ApplyToStockControls wires implicit styles for stock WPF controls");
        theme.ApplyToStockControls = false;
        Require(!theme.Contains(typeof(DataGrid)), "Disabling ApplyToStockControls removes implicit styles");
        var window = new GalleryWindow { ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight };
        window.Mode.SelectedItem = PaletteMode.Dark;
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var gallery = window.Basic;
        Require(gallery.Inspector.Fields.Count() == 3 && gallery.Inspector.Fields.Any(f => f.Unit == "pcs"), "Inferred editor settings");
        var dark = gallery.Background;
        Render(gallery, "dark");
        window.Compact.IsChecked = true;
        window.Mode.SelectedItem = PaletteMode.Light;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(SystemParameters.HighContrast || !Equals(dark, gallery.Background), "Live palette switch");
        Render(gallery, "compact");
        window.Compact.IsChecked = false;
        window.Tabs.SelectedIndex = 1;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var more = window.More;
        Require(Input.GetIcon(more.Lookup) == InputIcon.Search &&
                System.Windows.Automation.AutomationProperties.GetHelpText(more.Lookup) == "Find equipment" &&
                Input.GetPrefix(more.Cost) == "NOK" && Input.GetSuffix(more.Cost) == "per day" && more.Cost.Text == "150",
            "Stock TextBox adornments must preserve editable text");
        more.Messages.Show("The kit is ready for pickup.", Severity.Success, TimeSpan.Zero);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Render(more, "specialized");
        window.Mode.SelectedItem = PaletteMode.Dark;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Render(more, "specialized-dark");
        window.Mode.SelectedItem = PaletteMode.HighContrast;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(((SolidColorBrush)more.Foreground).Color == SystemColors.WindowTextColor, "High contrast text");
        window.ShowXaml.IsChecked = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(window.SnippetPanel.Visibility == Visibility.Visible && window.SnippetText.Text.Contains("DateTimePicker", StringComparison.Ordinal),
            "Gallery XAML snippet panel updates for active tab");
        window.ShowXaml.IsChecked = false;
        await window.VerifySurfaces();
        window.Close();
    }

    private static async Task VerifyGallery()
    {
        var gallery = new Gallery();
        var window = new Window { Content = gallery, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Render(gallery, "controls");
        var rail = (ListBox)Part(gallery.Pages, "Rail");
        var pages = gallery.Pages;
        var pane = (ToggleButton)pages.Template.FindName("PaneToggle", pages);
        Require(Equals(rail.SelectedItem, "Loans") && !pane.IsVisible && pages.IsPaneOpen, "Default navigation");
        pages.IsPaneToggleVisible = true;
        pages.PaneToggleText = "Show pages";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(pane.Focus() && AutomationProperties.GetName(pane) == "Show pages", "Pane label");
        Render(gallery, "navigation-open");
        var toggle = new ToggleButtonAutomationPeer(pane);
        ((IToggleProvider)toggle).Toggle();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!pages.IsPaneOpen && !rail.IsVisible && pane.IsKeyboardFocused && Equals(pages.SelectedItem, "Loans"),
            "Collapsing retains focus and page");
        Render(gallery, "navigation-closed");
        pages.IsPaneOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var item = (ListBoxItem)rail.ItemContainerGenerator.ContainerFromIndex(rail.SelectedIndex);
        Require(item.Focus(), "Focus a navigation item before externally collapsing");
        pages.IsPaneOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(pane.IsKeyboardFocused && Equals(pages.SelectedItem, "Loans"),
            "Closing the pane from the model moves focus out of the hidden rail");
        pages.IsPaneOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var outside = (Button)Part(gallery.Action, "More");
        Require(outside.Focus(), "Focus an unrelated action");
        pages.IsPaneOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(outside.IsKeyboardFocused, "Closing the pane must not steal focus from an unrelated action");
        pages.IsPaneOpen = true;
        pages.IsPaneToggleVisible = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(rail.IsVisible && pane.IsChecked == true && Equals(rail.SelectedItem, "Loans"), "Reopen the pane");
        rail.SelectedIndex = 2;
        Require(Equals(gallery.Pages.SelectedItem, "Returns"), "Selection written through");
        var input = (TextBox)Part(gallery.Search, "Input");
        Require(input.Focus(), "Autocomplete keyboard focus");
        input.Text = "Laser";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var suggestions = (Popup)Part(gallery.Search, "DropDown");
        var results = (ListBox)Part(gallery.Search, "Results");
        Require(suggestions.IsOpen && results.IsVisible &&
            (suggestions.Child == results || suggestions.Child.IsAncestorOf(results)) &&
            results.Items.Cast<string>().SequenceEqual(["Laser level", "Laser measure"]),
            "The open suggestions popup must show both matching items in source order");
        Render(suggestions.Child, "suggestions");
        rail.Focus();
        var states = VisualStateManager.GetVisualStateGroups((FrameworkElement)VisualTreeHelper.GetChild(gallery.Tags, 0))
            .OfType<VisualStateGroup>().Single(group => group.Name == "DropDownStates");
        Require(states.CurrentState?.Name == "Closed", "Selection initial state");
        Require(states.Transitions.OfType<VisualTransition>().Count(t =>
            t.GeneratedDuration == new Duration(TimeSpan.FromMilliseconds(100))) == 2, "Both dropdown transitions are generated");
        Render((UIElement)VisualTreeHelper.GetChild(gallery.Tags, 0), "tag-closed", 2);
        gallery.Tags.IsDropDownOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var popup = (Popup)Part(gallery.Tags, "DropDown");
        Require(popup.IsOpen && states.CurrentState?.Name == "Open", "Selection popup and state");
        var arrow = (ToggleButton)Part(gallery.Tags, "Arrow");
        async Task WaitForArrow(double angle)
        {
            for (var attempt = 0; attempt < 50; attempt++)
            {
                if (arrow.RenderTransform is RotateTransform rotation && rotation.Angle == angle) return;
                await Task.Delay(20);
            }
            throw new InvalidOperationException($"Selection arrow did not reach {angle} degrees.");
        }
        await WaitForArrow(180);
        Render((UIElement)VisualTreeHelper.GetChild(gallery.Tags, 0), "tag-open", 2);
        Render(popup.Child, "selections");
        gallery.Tags.IsDropDownOpen = false;
        Require(states.CurrentState?.Name == "Closed", "Selection returns to closed state");
        gallery.Notice.Severity = Severity.Error;
        gallery.Notice.Message = "Could not save the loan. Try again.";
        Click(gallery.Action, "More");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(gallery.Action.Menu?.IsOpen == true, "Split menu");
        Render(gallery.Action.Menu!, "menu");
        gallery.Action.Menu!.IsOpen = false;
        await WaitForArrow(0);
        Render(gallery, "changed");
        var dialog = new ContentDialog { Title = "Confirm" };
        foreach (var confirm in new[] { false, true })
        {
            _ = window.Dispatcher.InvokeAsync(() => Click(dialog, confirm ? "Confirm" : "Cancel"),
                DispatcherPriority.ApplicationIdle);
            Require(dialog.ShowDialog(window) == confirm, "Modal result and reuse");
        }
        window.Close();
    }

    private static object Part(Control parent, string name) =>
        parent.Template.FindName("PART_" + name, parent) ?? throw new InvalidOperationException(name);

    private static void Click(Control parent, string name) =>
        ((Button)Part(parent, name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    internal static void Render(UIElement visual, string name, int scale = 1)
    {
        if (Environment.GetEnvironmentVariable("TYPEDXAML_GALLERY") is not { Length: > 0 } directory) return;
        visual.UpdateLayout();
        var size = visual.RenderSize;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        Require(pixels.AsSpan().ContainsAnyExcept((byte)0), $"Empty gallery capture: {name}");
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(stream);
    }
}
