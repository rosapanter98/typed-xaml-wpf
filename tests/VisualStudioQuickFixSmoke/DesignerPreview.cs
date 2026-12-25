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
    private static async Task VerifyDesignerAsync(Project project, Project compact, string owner, string path, CancellationToken token)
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

        const string grid = """
            <UserControl x:Class="QuickFixFixture.View" DataType="ViewModel">
                <Grid Rows="Auto,*" RowSpacing="12">
                    <TextBlock Text="Loans"/>
                    <DataGrid Row="1" ItemsSource="{Bind Rows}">
                        <Column Header="Equipment" Bind="LabelText" Editable="True"/>
                        <Column Bind="CanReturn"/>
                        <Column Bind="LabelCode" Format="#,##0.00 'kg'"/>
                    </DataGrid>
                </Grid>
            </UserControl>
            """;
        var companion = compact.AddDocument("Editor.xaml.cs",
            "namespace QuickFixFixture { public partial class Editor : System.Windows.Controls.UserControl { } }",
            filePath: path + ".cs").Project;
        var inferred = grid.Replace(" x:Class=\"QuickFixFixture.View\"", "");
        var inferredPreview = await XamlDesignerAction.PrepareAsync(companion, path, inferred, 2, token);
        Require(inferredPreview is not null && !inferredPreview.Contains("x:Class=") &&
            inferredPreview.Contains("ItemsSource=\"{tx:Bind Rows}\""), "Preview the inferred view without emitting a code-behind reference.");
        var incomplete = inferred.Replace("LabelText", "Lab");
        var completion = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { companion }, new[] { owner },
            path, incomplete, incomplete.IndexOf("Lab\"", StringComparison.Ordinal) + 3, token);
        Require(completion is not null && completion.Members.Contains("LabelText"), "Use the inferred view class in compact member completion.");

        var gridPreview = await XamlDesignerAction.PrepareAsync(compact, path, grid, 2, token);
        Require(gridPreview is not null && gridPreview.Contains("ItemsSource=\"{tx:Bind Rows}\"") &&
            !gridPreview.Contains("x:Class="), "Compact Grid preview needs an explicit Designer extension, without code-behind.");
        Require(await XamlDesignerAction.PrepareAsync(compact, path, grid, 3, token) is null &&
            await XamlDesignerAction.PrepareAsync(compact, path, grid.Replace("Auto,*", "Auto,?"), 2, token) is null &&
            await XamlDesignerAction.PrepareAsync(compact, path, grid.Replace("Rows=\"Auto,*\" RowSpacing=\"12\"", "")
                .Replace("Row=\"1\"", ""), 2, token) is null, "Only a valid compact Grid declaration should offer a preview.");

        const string collection = """
            <UserControl x:Class="QuickFixFixture.View" DataType="ViewModel">
                <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Name}" SearchMembers="LabelText"
                          SortBy="LabelText desc, LabelCode" LiveSorting="True" Loading="{Bind CanEdit}" EmptyText="No results">
                    <Column Bind="LabelText" AutoHeader="True"/>
                </DataGrid>
            </UserControl>
            """;
        var listPreview = await XamlDesignerAction.PrepareAsync(compact, path, collection, 2, token);
        Require(listPreview is not null && listPreview.Contains("ItemsSource=\"{tx:Bind Rows}\"") &&
            listPreview.Contains("Header=\"Label Text\"") && !listPreview.Contains("SearchMembers=") &&
            !listPreview.Contains("Loading=") && !listPreview.Contains("LiveSorting=") && !listPreview.Contains("__WXSG_"),
            "Preview a compact DataGrid using its original design rows and native headers.");
        Require(await XamlDesignerAction.PrepareAsync(compact, path, collection.Replace("LabelText desc", "Unknown"), 2, token) is null &&
            await XamlDesignerAction.PrepareAsync(compact, path, collection, 4, token) is null,
            "Invalid collection paths or an unrelated child must not offer a preview.");
        const string grid34PreviewSource = """
            <UserControl x:Class="QuickFixFixture.View" DataType="ViewModel">
                <DataGrid ItemsSource="{Bind Rows}" Virtualize="True" Search="{Bind Name}" ShowValidation="True" LiveSorting="True" LiveFiltering="True">
                    <Column Bind="LabelText" Searchable="True" Sort="Ascending" Filter="{Bind Name}" Editable="True"/>
                    <Column Bind="LabelCode" Lookup="{Bind Rows}" SelectedValuePath="LabelCode" DisplayMemberPath="LabelText" Filter="{Bind Name}" ClipboardContentBinding="{Bind LabelText}"/>
                    <Column Bind="CanReturn" Filter="{Bind CanEdit}" ClipboardContentBinding="{Binding LabelCode}"/>
                </DataGrid>
            </UserControl>
            """;
        var grid34Preview = await XamlDesignerAction.PrepareAsync(compact, path, grid34PreviewSource, 2, token);
        Require(grid34Preview is not null && grid34Preview.Contains("ItemsSource=\"{tx:Bind Rows}\"") &&
            grid34Preview.Contains("EnableRowVirtualization=\"True\"") &&
            grid34Preview.Contains("ClipboardContentBinding=\"{Binding LabelCode}\"") &&
            !grid34Preview.Contains("ClipboardContentBinding=\"{Bind LabelText}\"") &&
            !grid34Preview.Contains("ShowValidation=") && !grid34Preview.Contains("Searchable=") &&
            !grid34Preview.Contains("Filter=") && !grid34Preview.Contains("Lookup=") &&
            !grid34Preview.Contains("__WXSG_"),
            "Preview a 3.4/3.5 DataGrid cleanly without generated lookup, filter, typed clipboard or validation helpers: " + grid34Preview);
        var adaptive = grid.Replace("Rows=\"Auto,*\" RowSpacing=\"12\"", "MinColumnWidth=\"200\" Spacing=\"12\"")
            .Replace("Row=\"1\"", "");
        var adaptivePreview = await XamlDesignerAction.PrepareAsync(compact, path, adaptive, 2, token);
        Require(adaptivePreview is not null && adaptivePreview.Contains("Grid.RowDefinitions") &&
            !adaptivePreview.Contains("MinColumnWidth") && !adaptivePreview.Contains("__WXSG_"),
            "A responsive grid should preview its initial native layout without a generated resize handler.");

        // This variant can load in a real WPF parser without installing the Designer schema assembly.
        var explicitRow = grid.Replace("<UserControl ", "<UserControl xmlns:local=\"clr-namespace:QuickFixFixture\" ")
            .Replace("ItemsSource=\"{Bind Rows}\"", "tx:DataGrid.RowType=\"local:CheckoutRow\"");
        var stockGrid = await XamlDesignerAction.PrepareAsync(compact, path, explicitRow, 2, token);
        var changedGrid = await XamlDesignerAction.PrepareAsync(compact, path, explicitRow.Replace("Equipment", "Asset"), 2, token);
        Require(stockGrid is not null && changedGrid is not null, "A standalone compact Grid should expand without a style.");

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
            Require(XamlDesignerAction.WriteSnapshot(target, stockGrid!) &&
                XamlDesignerAction.WriteSnapshot(target, changedGrid!) &&
                File.ReadAllText(target).EndsWith(changedGrid!, StringComparison.Ordinal),
                "A changed column header should refresh the Designer snapshot.");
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
                var layout = (Grid)((UserControl)XamlReader.Parse(changedGrid!)).Content;
                var table = layout.Children.OfType<DataGrid>().Single();
                Require(layout.RowDefinitions.Count == 3 && layout.RowDefinitions[1].Height == new GridLength(12) &&
                    Grid.GetRow(table) == 2 && table.Columns.Count == 3 &&
                    table.Columns[0] is DataGridTextColumn { Header: "Asset", IsReadOnly: false } &&
                    table.Columns[1] is DataGridCheckBoxColumn { Header: "CanReturn", IsReadOnly: true } &&
                    table.Columns[2] is DataGridTextColumn { Binding.StringFormat: "{0:#,##0.00 'kg'}" },
                    "The refreshed Grid preview lost layout, column headers or editability.");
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
