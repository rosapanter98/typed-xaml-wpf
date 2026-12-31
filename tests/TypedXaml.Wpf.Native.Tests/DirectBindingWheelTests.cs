using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData("<DataGrid CoalesceWheel='fast'/>")]
    [InlineData("<DataGrid wx:DataGrid.CoalesceWheel='{Binding Enabled}'/>")]
    [InlineData("<ListBox wx:DataGrid.CoalesceWheel='True'/>")]
    [InlineData("<DataGrid CoalesceWheel='True' wx:DataGrid.CoalesceWheel='False'/>")]
    public void Wheel_option_requires_one_boolean_on_a_grid(string markup) =>
        NativeTestSchema.Prepare(markup, implicitProperties: true).AssertFailure("TX0218");

    [Fact]
    public void Wheel_option_compiles_alongside_typed_columns_and_is_opt_in()
    {
        NativeTestSchema.Prepare("<DataGrid Virtualize='True'/>", implicitProperties: true).AssertSuccess(0);
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid Virtualize="True" CoalesceWheel="True" wx:DataGrid.RowType="local:Order">
                <Column Bind="Name" Editable="True" />
            </DataGrid>
            """, implicitProperties: true, extraSource: """
            namespace NativePrepareFixture
            {
                public class Order : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Name { get; set; } = "";
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                }
            }
            """);
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("wx:DataGrid.CoalesceWheel", false)]
    [InlineData("CoalesceWheel", true)]
    public void Wheel_bursts_keep_their_distance_and_leave_nested_scrollers_alone(string attribute, bool shorthand)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid x:Name="Rows" {attribute}="True" CanUserAddRows="False" AutoGenerateColumns="False"
                      RowHeight="24" EnableRowVirtualization="True" ScrollViewer.CanContentScroll="True">
                <DataGrid.Columns>
                    <DataGridTemplateColumn Header="Order" Width="150">
                        <DataGridTemplateColumn.CellTemplate>
                            <DataTemplate><ScrollViewer><TextBlock Text="Order"/></ScrollViewer></DataTemplate>
                        </DataGridTemplateColumn.CellTemplate>
                    </DataGridTemplateColumn>
                </DataGrid.Columns>
            </DataGrid>
            """, dataType: null, implicitProperties: shorthand);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Rows");
            grid.ItemsSource = Enumerable.Range(0, 1000).ToList();
            using var host = new HwndSource(new HwndSourceParameters("Wheel") { WindowStyle = 0, Width = 420, Height = 260 })
                { RootVisual = view };
            PumpDispatcher(40);
            var viewer = (ScrollViewer)grid.Template.FindName("DG_ScrollViewer", grid);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            bool Wheel(UIElement element, int delta)
            {
                var input = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                    { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                element.RaiseEvent(input);
                return input.Handled;
            }

            var presenter = (ContentPresenter)grid.Columns[0].GetCellContent(row);
            var nested = (ScrollViewer)System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0);
            Assert.False(Wheel(nested, -120));
            var lines = SystemParameters.WheelScrollLines;
            if (lines < 0) lines = (int)viewer.ViewportHeight;
            for (int i = 0; i < 64; i++) Assert.True(Wheel(row, -15));
            for (int i = 0; i < 8; i++) Assert.True(Wheel(row, 15));
            PumpDispatcher(70);
            Assert.Equal(7d * lines, viewer.VerticalOffset);
            Assert.NotNull(grid.ItemContainerGenerator.ContainerFromIndex((int)viewer.VerticalOffset));

            row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex((int)viewer.VerticalOffset);
            VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
            Assert.False(Wheel(row, -120));
        });
    }
}
