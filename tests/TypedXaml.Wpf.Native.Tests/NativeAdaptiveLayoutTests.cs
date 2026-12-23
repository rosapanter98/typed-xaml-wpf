using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeAdaptiveLayoutTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Theory]
    [InlineData("MinColumnWidth", "", 0, 0)]
    [InlineData("MinColumnWidth", "ColumnSpacing='10'", 0, 10)]
    [InlineData("MinColumnWidth", "RowSpacing='6'", 6, 0)]
    [InlineData("MinColumnWidth", "Spacing='10'", 10, 10)]
    [InlineData("wx:Grid.MinColumnWidth", "RowSpacing='6' ColumnSpacing='10' AutoRows='Auto'", 6, 10)]
    public void Auto_fit_changes_tracks_at_gap_inclusive_thresholds_without_replacing_children(
        string width, string spacing, int rowGap, int columnGap)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid {{width}}="100" {{spacing}}>
              <TextBox/><TextBox/><TextBox/>
            </Grid>
            """, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.DoesNotContain("StackBelowProperty", fixture.Result.GeneratedSource);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(pe.ToArray());

        // Load the lowered WPF layout offscreen. Loose XAML cannot resolve an
        // assembly-local attached property, so apply that single setter directly.
        var layout = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Grid").Single();
        var setting = layout.Attributes().Single(a => a.Name.LocalName.EndsWith(".MinColumnWidth", StringComparison.Ordinal));
        var owner = assembly.GetTypes().Single(t => t.Name == setting.Name.LocalName.Split('.')[0]);
        setting.Remove();
        InSta(() =>
        {
            var grid = Assert.IsType<Grid>(XamlReader.Parse(layout.ToString()));
            var first = Assert.IsType<TextBox>(grid.Children[0]);
            first.Text = "Uncommitted";
            owner.GetMethod("SetMinColumnWidth")!.Invoke(null, [grid, setting.Value]);
            void Resize(double available)
            {
                grid.Measure(new Size(available, 200));
                grid.Arrange(new Rect(0, 0, available, 200));
                grid.UpdateLayout();
            }
            Resize(199 + columnGap);
            grid.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(rowGap == 0 ? 2 : 4, Grid.GetRow(grid.Children[2]));
            Resize(200 + columnGap);
            Assert.Equal(columnGap == 0 ? 2 : 3, grid.ColumnDefinitions.Count);
            if (columnGap > 0) Assert.Equal((double)columnGap, grid.ColumnDefinitions[1].Width.Value);
            if (rowGap > 0) Assert.Equal((double)rowGap, grid.RowDefinitions[1].Height.Value);
            Assert.Equal(columnGap == 0 ? 1 : 2, Grid.GetColumn(grid.Children[1]));
            Assert.Equal(rowGap == 0 ? 1 : 2, Grid.GetRow(grid.Children[2]));
            var track = grid.ColumnDefinitions[0];
            var row = grid.RowDefinitions[0];
            Resize(299 + 2 * columnGap);
            Assert.Same(track, grid.ColumnDefinitions[0]);
            Resize(300 + 2 * columnGap);
            Assert.Same(track, grid.ColumnDefinitions[0]);
            Assert.Same(row, Assert.Single(grid.RowDefinitions));
            Assert.Equal(columnGap == 0 ? 2 : 4, Grid.GetColumn(grid.Children[2]));
            Assert.Equal(0, Grid.GetRow(grid.Children[2]));
            Resize(1000);
            Assert.Equal(columnGap == 0 ? 3 : 5, grid.ColumnDefinitions.Count);
            Resize(90);
            Assert.Same(track, Assert.Single(grid.ColumnDefinitions));
            Assert.Same(row, grid.RowDefinitions[0]);
            Assert.Equal(rowGap == 0 ? 3 : 5, grid.RowDefinitions.Count);
            if (rowGap > 0) Assert.Equal((double)rowGap, grid.RowDefinitions[3].Height.Value);
            Assert.True(grid.RowDefinitions[^1].Height.IsAuto);
            Assert.Equal(rowGap == 0 ? 2 : 4, Grid.GetRow(grid.Children[2]));
            Assert.Equal(0, Grid.GetColumn(grid.Children[2]));

            // A new setting can change the spacer widths as well as the number of tracks.
            owner.GetMethod("SetMinColumnWidth")!.Invoke(null, [grid, "100;4;8"]);
            grid.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Resize(208);
            Assert.Equal(4d, grid.RowDefinitions[1].Height.Value);
            Assert.Equal(8d, grid.ColumnDefinitions[1].Width.Value);
            Assert.Equal(2, Grid.GetRow(grid.Children[2]));
            Assert.Same(first, grid.Children[0]);
            Assert.Equal("Uncommitted", first.Text);
        });
    }

    [Fact]
    public void Left_labels_share_width_only_for_direct_fields_and_keep_validation_under_the_editor()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid wx:Grid.LabelPosition="Left" AutoRows="Auto">
              <Grid.Children>
                <ComboBox x:Name="Kind" Label="_Kind" Required="True" ShowValidation="True"/>
                <DatePicker wx:DatePicker.Label="_Return date" wx:DatePicker.ShowValidation="True">
                  <DatePicker.Margin>4</DatePicker.Margin>
                </DatePicker>
                <StackPanel><TextBox Label="Nested"/></StackPanel>
              </Grid.Children>
            </Grid>
            """, dataType: null, implicitProperties: true);
        fixture.AssertSuccess(0);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Root!.Element(Wpf + "Grid")!;
        Assert.True((bool)grid.Attribute("Grid.IsSharedSizeScope")!);
        var fields = grid.Element(Wpf + "Grid.Children")!.Elements(Wpf + "Grid").ToArray();
        Assert.Equal(2, fields.Length);
        var groups = fields.Select(f => f.Descendants(Wpf + "ColumnDefinition").First().Attribute("SharedSizeGroup")!.Value);
        Assert.Single(groups.Distinct());
        Assert.Contains("Kind", fields[0].Descendants(Wpf + "Label").Single().Attribute("Target")!.Value);
        Assert.Equal("1", (string?)fields[1].Attribute("Grid.Row"));
        Assert.Equal("4", fields[1].Element(Wpf + "Grid.Margin")!.Value);
        foreach (var field in fields)
        {
            var editor = field.Elements().Single(e => (string?)e.Attribute("Grid.Column") == "1");
            Assert.Single(editor.Descendants(Wpf + "DataTrigger"));
            Assert.Equal("TextBlock", editor.Elements().Last().Name.LocalName);
        }
        Assert.Equal("StackPanel", grid.Descendants(Wpf + "TextBox").Single().Parent!.Name.LocalName);
    }

    [Theory]
    [InlineData("TextBox")]
    [InlineData("DatePicker")]
    [InlineData("ComboBox")]
    public void Required_adds_a_visible_marker_and_automation_metadata_without_validation_rules(string input)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid LabelPosition="Top" AutoRows="Auto">
              <{{input}} wx:{{input}}.Required="True" Label="{StaticResource Caption}"/>
              <{{input}} Label="_Optional" Required="False"/>
              <{{input}} Required="True" Label="_Manual" AutomationProperties.IsRequiredForForm="False"/>
            </Grid>
            """, dataType: null, implicitProperties: true);
        fixture.AssertSuccess(0);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var fields = xml.Descendants(Wpf + input).ToArray();
        Assert.True((bool)fields[0].Attribute("AutomationProperties.IsRequiredForForm")!);
        Assert.Null(fields[1].Attribute("AutomationProperties.IsRequiredForForm"));
        Assert.False((bool)fields[2].Attribute("AutomationProperties.IsRequiredForForm")!);
        Assert.Equal(2, xml.Descendants(Wpf + "TextBlock").Count(e => (string?)e.Attribute("Text") == "*"));
        Assert.Equal("{StaticResource Caption}", (string?)xml.Descendants(Wpf + "Label").First().Attribute("Content"));
        Assert.Empty(xml.Descendants(Wpf + "DataTrigger"));
    }

    [Theory]
    [InlineData("<Grid MinColumnWidth='0'/>")]
    [InlineData("<Grid MinColumnWidth='Infinity'/>")]
    [InlineData("<Grid MinColumnWidth='120' Columns='*,*'/>")]
    [InlineData("<Grid MinColumnWidth='120'><Grid.ColumnDefinitions><ColumnDefinition/></Grid.ColumnDefinitions></Grid>")]
    [InlineData("<Grid MinColumnWidth='120' Rows='*'/>")]
    [InlineData("<Grid MinColumnWidth='120' StackBelow='300'/>")]
    [InlineData("<Grid MinColumnWidth='120'><TextBox Cell='0,0'/></Grid>")]
    [InlineData("<Grid MinColumnWidth='120'><GridSplitter/></Grid>")]
    [InlineData("<Grid LabelPosition='Right'/>")]
    [InlineData("<Grid LabelPosition='Left' Grid.IsSharedSizeScope='False'><ComboBox Label='Kind'/></Grid>")]
    [InlineData("<TextBox Required='True'/>")]
    [InlineData("<DatePicker Required='Yes' Label='Date'/>")]
    [InlineData("<ComboBox Label='Kind' wx:ComboBox.Label='Type'/>")]
    public void Incompatible_form_options_have_a_source_diagnostic(string body) =>
        NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true).AssertFailure("TX0218");

    private static void InSta(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception failure) { error = ExceptionDispatchInfo.Capture(failure); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached layout test did not finish.");
        error?.Throw();
    }
}
