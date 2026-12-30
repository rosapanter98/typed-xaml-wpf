using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Core.Emission;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string DirectRenderCells = "TYPEDXAML_WPF_DIRECT_RENDER_CELLS";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Direct_DataGrid_batch_defers_each_cell_merges_paths_and_ignores_recycled_rows(bool render, bool profile)
    {
        const string source = """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class BatchRow : INotifyPropertyChanged
            {
                private string name = "first";
                private BatchRow? child;
                public int Reads;
                public string Name
                {
                    get { ++Reads; return name; }
                    set { name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
                }
                public BatchRow? Child
                {
                    get => child;
                    set { child = value; PropertyChanged?.Invoke(this, new(nameof(Child))); }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """;
        var raw = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" wx:RowType="local:BatchRow" CanUserAddRows="False">
                <Column Bind="Name" Width="140" />
                <Column Bind="Child.Name" Width="140" />
            </DataGrid>
            """, dataType: null, extraSource: source, implicitProperties: true, implicitExtensions: true, directBindings: true);
        const string queue = WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol;
        var fixture = PrepareQueuedTargets(raw, true, profile ? [queue, DirectRenderCells, "DEBUG", DispatchProfileSymbol]
            : render ? [queue, DirectRenderCells] : [queue]);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            var begin = ResolveBeginBatch(asm);
            var dispatcher = view.Dispatcher;
            dynamic Row() => Activator.CreateInstance(asm.GetType("NativePrepareFixture.BatchRow", true)!)!;
            dynamic row = Row(), oldChild = Row(), nextChild = Row(), replacement = Row();
            row.Child = oldChild;
            nextChild.Name = "new child";
            replacement.Name = "replacement";
            grid.ItemsSource = new object[] { row };
            using var host = new HwndSource(new HwndSourceParameters("BatchCells") { WindowStyle = 0, Width = 400, Height = 180 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var name = grid.Columns[0].GetCellContent(container);
            var child = grid.Columns[1].GetCellContent(container);
            Assert.Equal(!render, name is TextBlock);
            static string Read(FrameworkElement element) => element is TextBlock text ? text.Text
                : FrameworkElementAutomationPeer.CreatePeerForElement(element)!.GetName();
            Assert.Equal("first", Read(name));
            row.Reads = 0;
            using (begin(dispatcher))
            {
                for (var i = 1; i <= 500; i++) row.Name = "step " + i;
                using (begin(dispatcher))
                {
                    oldChild.Name = "obsolete";
                    row.Child = nextChild;
                }
                Assert.Equal(0, (int)row.Reads);
                Assert.Equal("first", Read(name));
                Assert.Equal("first", Read(child));
            }
            Assert.Equal(1, (int)row.Reads);
            Assert.Equal("step 500", Read(name));
            Assert.Equal("new child", Read(child));

            using (begin(dispatcher))
            {
                row.Name = "stale";
                name.DataContext = replacement;
                Assert.Equal("replacement", Read(name));
                replacement.Reads = 0;
                replacement.Name = "latest";
                Assert.Equal("replacement", Read(name));
            }
            Assert.Equal("latest", Read(name));
            Assert.Equal(1, (int)replacement.Reads);
            // A queued worker and a subsequent UI write may share one read.
            replacement.Reads = 0;
            if (profile) DispatchCounters(asm).Reset();
            Task.Run(() => replacement.Name = "worker").GetAwaiter().GetResult();
            using (begin(dispatcher)) replacement.Name = "ui";
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("ui", Read(name));
            Assert.Equal(1, (int)replacement.Reads);
            if (profile) AssertDispatch(DispatchCounters(asm).Snapshot(), 1, 1, 0, canceled: 1);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_DataGrid_null_element_style_preserves_implicit_textblock_resources(bool render)
    {
        var raw = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Name" Width="140" />
                <Column Bind="{= Price * 2}" Width="120" />
            </DataGrid>
            """, dataType: "local:FastCellVm", extraSource: FastCellModel, implicitProperties: true,
            implicitExtensions: true, directBindings: true);
        const string queue = WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol;
        var fixture = PrepareQueuedTargets(raw, true, render ? [queue, DirectRenderCells] : [queue]);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.FontSizeProperty, 17d));
            grid.Resources.Add(typeof(TextBlock), style);
            var column = (DataGridTextColumn)grid.Columns[0];
            ((DataGridTextColumn)grid.Columns[1]).ElementStyle = null;
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FastCellVm", true)!)!;
            using var host = new HwndSource(new HwndSourceParameters("StyledCells") { WindowStyle = 0, Width = 380, Height = 150 });
            host.RootVisual = view;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.Equal(17d, Assert.IsAssignableFrom<TextBlock>(grid.Columns[1].GetCellContent(row)).FontSize);
            column.ElementStyle = null;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var name = Assert.IsAssignableFrom<TextBlock>(column.GetCellContent(row));
            Assert.Equal("Pump", name.Text);
            Assert.Equal(17d, name.FontSize);
        });
    }

    private static IEnumerable<(GlyphRunDrawing Glyph, Matrix Matrix)> RenderedGlyphs(Drawing drawing, Matrix matrix)
    {
        if (drawing is GlyphRunDrawing glyph) yield return (glyph, matrix);
        if (drawing is not DrawingGroup group) yield break;
        if (group.Transform is { } transform) matrix.Prepend(transform.Value);
        foreach (var child in group.Children)
            foreach (var run in RenderedGlyphs(child, matrix))
                yield return run;
    }

    [Fact]
    public void Direct_DataGrid_fast_cells_reuse_recurring_prices_after_a_stream_of_distinct_prices()
    {
        var raw = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" RowHeight="32">
                <Column Bind="Price" Format="N2" Width="160" />
            </DataGrid>
            """, dataType: "local:FastCellVm", extraSource: FastCellModel, implicitProperties: true,
            implicitExtensions: true, directBindings: true);
        var fixture = PrepareQueuedTargets(raw, true, DirectRenderCells);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            var model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FastCellVm", true)!)!;
            dynamic first = ((dynamic)model).Rows[0];
            grid.Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US");
            var column = (DataGridTextColumn)grid.Columns[0];
            column.Foreground = Brushes.DarkBlue;
            view.DataContext = model;
            using var host = new HwndSource(new HwndSourceParameters("ScrollingPrices") { WindowStyle = 0, Width = 420, Height = 180 });
            host.RootVisual = view;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var cell = column.GetCellContent((DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.False(cell is TextBlock);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(cell)!;

            // Simulate a long scroll, then a viewport cycling through a small set
            // of prices. Check the actual glyph runs emitted by WPF, outside timing.
            for (int i = 0; i < 400; i++)
            {
                first.Price = 10000.25m + i;
                view.UpdateLayout();
            }
            var runs = new GlyphRun[48];
            int reused = 0;
            for (int pass = 0; pass < 4; pass++)
            {
                for (int i = 0; i < runs.Length; i++)
                {
                    first.Price = 200.50m + i;
                    view.UpdateLayout();
                    Assert.Equal((200 + i) + ".50", peer.GetName());
                    var glyph = RenderedGlyphs(VisualTreeHelper.GetDrawing(cell)!, Matrix.Identity).First().Glyph.GlyphRun;
                    if (pass == 3 && ReferenceEquals(runs[i], glyph)) reused++;
                    runs[i] = glyph;
                }
            }
            // A stale drawing would also look like reuse. Each distinct price
            // must still produce its own run, independent of the accessible text.
            Assert.Equal(runs.Length, runs.Distinct(ReferenceEqualityComparer.Instance).Count());
            // Allow collisions with randomized string hashes, without accepting
            // a cache that keeps redrawing a large fraction of the viewport.
            Assert.InRange(reused, 40, runs.Length);
        });
    }

    [Fact]
    public void Direct_DataGrid_fast_cells_repaint_repeated_labels_when_font_or_foreground_changes()
    {
        var raw = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" RowHeight="32">
                <Column Bind="Name" Width="160" />
                <Column Bind="Price" Format="N2" Width="Auto" />
                <Column Bind="Stamp" Format="yyyy-MM-dd" Width="100" />
            </DataGrid>
            """, dataType: "local:FastCellVm", extraSource: FastCellModel, implicitProperties: true,
            implicitExtensions: true, directBindings: true);
        var fixture = PrepareQueuedTargets(raw, true, DirectRenderCells);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            var model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FastCellVm", true)!)!;
            dynamic first = ((dynamic)model).Rows[0], second = ((dynamic)model).Rows[1];
            var column = (DataGridTextColumn)grid.Columns[0];
            column.Foreground = Brushes.DarkBlue;
            grid.Columns[2].Width = DataGridLength.SizeToCells;
            view.DataContext = model;
            using var host = new HwndSource(new HwndSourceParameters("DrawingCells") { WindowStyle = 0, Width = 720, Height = 240 });
            host.RootVisual = view;
            void Pump()
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
            }
            Pump();
            var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var name = column.GetCellContent(container);
            Assert.False(name is TextBlock);
            Assert.IsAssignableFrom<TextBlock>(grid.Columns[1].GetCellContent(container));
            Assert.IsAssignableFrom<TextBlock>(grid.Columns[2].GetCellContent(container));

            GlyphRunDrawing FirstRun() => RenderedGlyphs(VisualTreeHelper.GetDrawing(name)!, Matrix.Identity).First().Glyph;
            // Repeated values across rows and then on the same row exercise reuse.
            second.Name = "Pump";
            Pump();
            first.Name = "other";
            Pump();
            first.Name = "Pump";
            Pump();
            Assert.Equal(Colors.DarkBlue, Assert.IsType<SolidColorBrush>(FirstRun().ForegroundBrush).Color);
            grid.FlowDirection = FlowDirection.RightToLeft;
            Pump();
            // Map two points in a glyph through any cached drawing and the WPF
            // visual tree. The final glyph must be legible, even in an RTL view.
            foreach (var label in new[] { "Pump", "other", "Pump" })
            {
                first.Name = label;
                Pump();
                var matrix = RenderedGlyphs(VisualTreeHelper.GetDrawing(name)!, Matrix.Identity).First().Matrix;
                var toView = name.TransformToAncestor(view);
                Assert.True(toView.Transform(matrix.Transform(new Point(1, 0))).X >
                            toView.Transform(matrix.Transform(new Point(0, 0))).X);
            }
            grid.FlowDirection = FlowDirection.LeftToRight;
            column.Foreground = Brushes.Red;
            column.FontSize = 19d;
            Pump();
            Assert.Equal(Colors.Red, Assert.IsType<SolidColorBrush>(FirstRun().ForegroundBrush).Color);
            Assert.Equal(19d, FirstRun().GlyphRun.FontRenderingEmSize);
            var brush = new SolidColorBrush(Colors.Green);
            column.Foreground = brush;
            first.Name = "other";
            Pump();
            first.Name = "Pump";
            Pump();
            Assert.False(brush.IsFrozen);
            brush.Color = Colors.Gold;
            Pump();
            Assert.Equal(Colors.Gold, Assert.IsType<SolidColorBrush>(FirstRun().ForegroundBrush).Color);
            Assert.True(name.IsMeasureValid);

            // Oversized glyphs must not bleed into a neighboring row. Updating the
            // font independently must also preserve the application's local brush.
            TextElement.SetForeground(name, Brushes.DarkMagenta);
            grid.RowHeight = 15;
            column.FontSize = 28;
            Pump();
            Assert.Equal(Colors.DarkMagenta, Assert.IsType<SolidColorBrush>(FirstRun().ForegroundBrush).Color);
            var clip = VisualTreeHelper.GetClip(name);
            Assert.NotNull(clip);
            Assert.True(clip.Bounds.Height <= name.RenderSize.Height);
            Assert.True(FirstRun().Bounds.Height > name.RenderSize.Height);

            // A column may be switched from pixels to content sizing while cells are realized.
            column.Width = DataGridLength.SizeToCells;
            Pump();
            var shortWidth = column.ActualWidth;
            first.Name = new string('W', 30);
            Pump();
            Assert.True(column.ActualWidth > shortWidth);
        });
    }
}
