using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Shared_dispatcher_queue_triggers_share_one_post_and_recover_after_abort(bool shared, bool includeCell)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
                {{(includeCell ? """
                <DataGrid x:Name="Grid" wx:RowType="local:ExprOrderRow" CanUserAddRows="False">
                    <Column Bind="FirstName" />
                </DataGrid>
                """ : "")}}
                <ItemsControl x:Name="Templates">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:ExprOrderRow}">
                            <TextBlock x:Name="Badge" />
                            <DataTemplate.Triggers>
                                <MultiDataTrigger>
                                    <MultiDataTrigger.Conditions>
                                        <Condition Binding="{Bind FirstName}" Value="Ready" />
                                        <Condition Binding="{Bind Quantity}" Value="12" />
                                    </MultiDataTrigger.Conditions>
                                    <Setter TargetName="Badge" Property="Opacity" Value="0.5" />
                                </MultiDataTrigger>
                            </DataTemplate.Triggers>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>
            """, dataType: null, extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = PrepareQueuedTargets(fixture, shared);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ExprOrderVm", true)!)!;
            dynamic first = model.Rows[0], second = model.Rows[1];
            var template = ((ItemsControl)view.FindName("Templates")).ItemTemplate;
            var a = new ContentPresenter { Content = first, ContentTemplate = template };
            var b = new ContentPresenter { Content = second, ContentTemplate = template };
            a.ApplyTemplate();
            b.ApplyTemplate();
            var firstBadge = (TextBlock)template.FindName("Badge", a);
            var secondBadge = (TextBlock)template.FindName("Badge", b);
            var dispatcher = view.Dispatcher;
            void Pump() => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            TextBlock? cell = null;
            if (includeCell)
            {
                var grid = (DataGrid)view.FindName("Grid");
                grid.ItemsSource = model.Rows;
                view.Measure(new Size(500, 300));
                view.Arrange(new Rect(0, 0, 500, 300));
                view.UpdateLayout();
                Pump();
                var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
                cell = (TextBlock)grid.Columns[0].GetCellContent(row);
                Assert.Equal("Ada", cell.Text);
                Assert.False(BindingOperations.IsDataBound(cell, TextBlock.TextProperty));
            }
            int posts = 0;
            bool abort = false;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (dispatcher.CheckAccess() || e.Operation.Priority != DispatcherPriority.Normal) return;
                Interlocked.Increment(ref posts);
                if (abort) e.Operation.Abort();
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                Task.Run(() =>
                {
                    first.Quantity = 12;
                    second.FirstName = "Ready";
                    first.FirstName = "Ready";
                    second.Quantity = 12;
                }).GetAwaiter().GetResult();
                Assert.Equal(1, posts);
                Assert.Equal(1, firstBadge.Opacity);
                Pump();
                Assert.Equal(0.5, firstBadge.Opacity);
                Assert.Equal(0.5, secondBadge.Opacity);
                if (cell != null) Assert.Equal("Ready", cell.Text);

                abort = true;
                Task.Run(() => { first.Quantity = 7; }).GetAwaiter().GetResult();
                Pump();
                Assert.Equal(0.5, firstBadge.Opacity);
                abort = false;
                Task.Run(() => { first.Quantity = 8; }).GetAwaiter().GetResult();
                Pump();
                Assert.Equal(1, firstBadge.Opacity);

                Task.Run(() => { first.Quantity = 12; }).GetAwaiter().GetResult();
                a.DataContext = BindingOperations.DisconnectedSource;
                a.DataContext = second;
                Task.Run(() => { second.Quantity = 3; }).GetAwaiter().GetResult();
                Pump();
                Assert.Equal(1, firstBadge.Opacity);
                Assert.Equal(1, secondBadge.Opacity);
                second.Quantity = 12;
                Assert.Equal(0.5, firstBadge.Opacity);
                Assert.Equal(0.5, secondBadge.Opacity);
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
        });
    }
}
