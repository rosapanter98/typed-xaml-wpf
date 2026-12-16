using System.IO;
using System.Windows;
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
        if (args is ["--gallery"])
            return new Application().Run(new GalleryWindow());
        if (args is not ["--verify-controls"] || !EquipmentCheckout.Verification.CheckoutProbeDesktop.IsPrivate())
            throw new InvalidOperationException("Run through eng/Test-Controls.ps1 on the private test desktop.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await VerifyGallery();
                await VerifyThemes();
                LayoutChecks.Run();
                await StateChecks.Run();
                await DetailChecks.Run();
                await InputChecks.Run();
                await FormChecks.Run();
                await FormValidationChecks.Run();
                await FormNavigationChecks.Run();
                await SearchChecks.Run();
                await Navigation27Checks.Run();
                await CommandPaletteChecks.Run();
                await AuthoringChecks.Run();
                await FeedbackChecks.Run();
                await SpecializedChecks.Run();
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
        Require(Equals(rail.SelectedItem, "Loans"), "Initial page");
        rail.SelectedIndex = 2;
        Require(Equals(gallery.Pages.SelectedItem, "Returns"), "Selection written through");
        var input = (TextBox)Part(gallery.Search, "Input");
        Require(input.Focus(), "Autocomplete keyboard focus");
        input.Text = "Laser";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var suggestions = (Popup)Part(gallery.Search, "DropDown");
        Require(suggestions.IsOpen && suggestions.Child is ListBox { Items.Count: 2 }, "Filtered suggestions");
        Render(suggestions.Child, "suggestions");
        rail.Focus();
        gallery.Tags.IsDropDownOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var popup = (Popup)Part(gallery.Tags, "DropDown");
        Require(popup.IsOpen, "Selection popup");
        Render(popup.Child, "selections");
        gallery.Tags.IsDropDownOpen = false;
        gallery.Notice.Severity = Severity.Error;
        gallery.Notice.Message = "Could not save the loan. Try again.";
        Click(gallery.Action, "More");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(gallery.Action.Menu?.IsOpen == true, "Split menu");
        Render(gallery.Action.Menu!, "menu");
        gallery.Action.Menu!.IsOpen = false;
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
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(stream);
    }
}
