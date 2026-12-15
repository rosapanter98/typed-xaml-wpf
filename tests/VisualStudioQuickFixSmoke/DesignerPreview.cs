using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyDesignerAsync(Project project, string owner, string path, CancellationToken token)
    {
        await VerifyConditionalCompletionAsync(project, owner, path, token).ConfigureAwait(false);

        static string Theme(string variant)
        {
            using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream(variant + "CompactTheme.xaml")!);
            return reader.ReadToEnd();
        }

        const string style = """
            <UserControl.Resources><tx:Style TargetType="Button" Padding="12,6"/></UserControl.Resources>
            """;
        var source = EditorXaml.Replace("<UserControl ", "<UserControl xmlns:tx=\"urn:typed-xaml\" tx:Scope.PreviewBindings=\"True\" tx:Scope.DataType=\"local:ViewModel\" ")
            .Replace("<TextBlock", style + "<TextBlock").Replace("{Binding Name}", "{tx:Bind Name}");
        var line = source.Substring(0, source.IndexOf(style, StringComparison.Ordinal)).Count(c => c == '\n') + 1;
        var preview = await XamlDesignerAction.PrepareAsync(project, path, source, line, token);
        Require(preview is not null && preview.Contains("d:DataContext=") && preview.Contains("tx:Scope.PreviewBindings=") &&
            preview.Contains("{tx:Bind Name}") && preview.Contains("Property=\"Padding\"") && !preview.Contains("x:Class="),
            "The compact snapshot lost design hints, changed design model access or failed to lower an unsaved style.");
        Require(await XamlDesignerAction.PrepareAsync(project, path, source.Replace("Padding", "Pading"), line, token) is null,
            "A broken compact declaration produced a preview.");
        Require(await XamlDesignerAction.PrepareAsync(project, path, source, 1, token) is null,
            "An unrelated line offered a compact preview.");

        var previews = new Dictionary<string, string>
        {
            ["Stock"] = XamlDesignerAction.PreviewDictionary(XElement.Parse(Theme("Stock")))!.ToString()
        };
        var config = project.AnalyzerConfigDocuments.Single().Id;
        foreach (var variant in new[] { "Compiled", "Implicit" })
        {
            var dictionary = project.Solution.WithAnalyzerConfigDocumentText(config, SourceText.From(
                CreateConfig(path, itemGroup: "WxsgNativeResourceDictionary", implicitProperties: variant == "Implicit")))
                .GetProject(project.Id)!;
            var text = Theme(variant);
            var templateLine = text.Substring(0, text.IndexOf("SaveTemplate", StringComparison.Ordinal)).Count(c => c == '\n') + 1;
            var result = await XamlDesignerAction.PrepareAsync(dictionary, path, text, templateLine, token);
            Require(result is not null, "No preview for " + variant + " Checkout dictionary.");
            previews.Add(variant, result!);
        }

        var target = Path.Combine(Path.GetDirectoryName(owner)!, Guid.NewGuid().ToString("N") + ".preview.xaml");
        try
        {
            Require(XamlDesignerAction.WriteSnapshot(target, previews["Stock"]) &&
                XamlDesignerAction.WriteSnapshot(target, previews["Compiled"]) &&
                !XamlDesignerAction.WriteSnapshot(target, previews["Compiled"]) &&
                File.ReadAllText(target).EndsWith(previews["Compiled"], StringComparison.Ordinal),
                "A clean snapshot should request a Designer reload only when markup changes.");
            File.AppendAllText(target, "<!-- Edited -->");
            var changed = File.ReadAllText(target);
            try { XamlDesignerAction.WriteSnapshot(target, previews["Stock"]); }
            catch (IOException) { }
            Require(File.ReadAllText(target) == changed, "The Designer overwrote an edited snapshot.");
        }
        finally { File.Delete(target); }

        // A locked desktop can leave the STA without an active monitor.
        AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                VerifyPreviewStates();
                var reference = RenderTheme("Stock", previews["Stock"]);
                foreach (var variant in new[] { "Compiled", "Implicit" })
                    Require(reference.SequenceEqual(RenderTheme(variant, previews[variant])),
                        "The " + variant + " preview did not render the same pixels as the stock Checkout theme.");
            }
            catch (Exception ex) { failed = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null) throw new InvalidOperationException("Checkout Designer smoke failed.", failed);
    }

    private static List<Control> PreviewControls(UserControl view) =>
        ((StackPanel)view.Content).Children.OfType<StackPanel>()
            .SelectMany(g => g.Children.OfType<DockPanel>()).SelectMany(row => row.Children.OfType<Control>()).ToList();

    private static void VerifyPreviewStates()
    {
        var preview = XamlDesignerAction.PreviewDictionary(XElement.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Style TargetType="CheckBox">
                    <Style.Triggers>
                        <Trigger Property="IsChecked" Value="True"><Setter Property="Opacity" Value="0.6"/></Trigger>
                    </Style.Triggers>
                </Style>
                <Style TargetType="RadioButton"/>
                <Style TargetType="ToggleButton"/>
                <Style TargetType="TextBox"/>
                <Style TargetType="ComboBoxItem"/>
                <Style TargetType="ListViewItem"/>
            </ResourceDictionary>
            """));
        var view = (UserControl)XamlReader.Parse(preview!.ToString());
        var controls = PreviewControls(view);
        Require(controls.OfType<CheckBox>().Single(c => c.IsChecked == true).Opacity == 0.6 &&
            controls.OfType<RadioButton>().Single(c => c.IsChecked == true).IsEnabled &&
            controls.OfType<ToggleButton>().Any(c =>
                c.GetType() == typeof(ToggleButton) && c.IsChecked == true) &&
            controls.OfType<TextBox>().Single(c => c.IsReadOnly).IsEnabled &&
            controls.OfType<ComboBoxItem>().Single(c => c.IsSelected).IsEnabled &&
            controls.OfType<ListViewItem>().Single(c => c.IsSelected).IsEnabled &&
            controls.Count(c => !c.IsEnabled) == 6, "The Designer missed typed states or skipped their style triggers.");
    }

    private static byte[] RenderTheme(string variant, string markup)
    {
        // Only load embedded Checkout fixtures. Production XAML runs in Visual Studio's Designer, never in devenv.
        var view = (UserControl)XamlReader.Parse(markup);
        view.Measure(new Size(360, double.PositiveInfinity));
        view.Arrange(new Rect(view.DesiredSize));
        view.UpdateLayout();
        var controls = PreviewControls(view);
        var button = controls.OfType<Button>().Single(b => Equals(b.Content, "PrimaryButton") && !b.IsEnabled);
        Require(button.Padding == new Thickness(14, 8, 14, 8) && button.Opacity == 0.5 &&
            ((SolidColorBrush)button.Background).Color == Colors.SteelBlue, variant + " lost its BasedOn or disabled style.");
        var rows = controls.OfType<ListBoxItem>().Where(r => Equals(r.Content, "ListBoxItem")).ToArray();
        static Color Background(ListBoxItem row) =>
            ((SolidColorBrush)((Border)row.Template.FindName("RowChrome", row)).Background).Color;
        Require(Background(rows.Single(r => r.IsSelected)) == Colors.LightBlue &&
            Background(rows.Single(r => !r.IsEnabled)) == Colors.Silver, variant + " lost named template trigger setters.");

        var bitmap = new RenderTargetBitmap(360, (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        Require(pixels.Any(b => b != 0), "Checkout preview was transparent.");
        return pixels;
    }
}
