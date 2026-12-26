using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Direct_DataGrid_columns_bypass_BindingExpression_format_zero_boxing_and_update_from_worker_threads()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Name" />
                <Column Bind="Price" Format="N2" />
                <Column Bind="Status" />
                <Column Bind="Due" Format="yyyy-MM-dd" />
            </DataGrid>
            """, dataType: "local:DirectGridVm", extraSource: """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Threading;
            namespace NativePrepareFixture;
            public enum RowState { Pending, Done }
            public sealed class DirectRow : INotifyPropertyChanged
            {
                private string name;
                private decimal price;
                private RowState status;
                private DateOnly? due;
                public event PropertyChangedEventHandler? PropertyChanged;
                public DirectRow(string name, decimal price, RowState status, DateOnly? due)
                {
                    this.name = name; this.price = price; this.status = status; this.due = due;
                }
                public string Name { get => Volatile.Read(ref name); set { Volatile.Write(ref name, value); PropertyChanged?.Invoke(this, new(nameof(Name))); } }
                public decimal Price { get => price; set { price = value; PropertyChanged?.Invoke(this, new(nameof(Price))); } }
                public RowState Status { get => status; set { status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
                public DateOnly? Due { get => due; set { due = value; PropertyChanged?.Invoke(this, new(nameof(Due))); } }
            }
            public sealed class DirectGridVm
            {
                public ObservableCollection<DirectRow> Rows { get; } =
                [
                    new DirectRow("Pump", 1234.5m, RowState.Pending, new DateOnly(2028, 2, 29)),
                    new DirectRow("Valve", 42m, RowState.Done, null)
                ];
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(5);
        Assert.Contains("__WXSG_DirectColumn_", fixture.Result.PreparedXaml);
        Assert.Contains("DirectSlot=\"0\"", fixture.Result.PreparedXaml);
        Assert.Contains("DirectSlot=\"1\"", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectGridVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("DirectGridHost") { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row0 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row0);
            var nameText = (TextBlock)grid.Columns[0].GetCellContent(row0);
            var priceText = (TextBlock)grid.Columns[1].GetCellContent(row0);
            var statusText = (TextBlock)grid.Columns[2].GetCellContent(row0);
            var dueText = (TextBlock)grid.Columns[3].GetCellContent(row0);

            // Zero BindingExpression on the direct display TextBlocks!
            Assert.Null(BindingOperations.GetBindingExpression(nameText, TextBlock.TextProperty));
            Assert.Null(BindingOperations.GetBindingExpression(priceText, TextBlock.TextProperty));
            Assert.Null(BindingOperations.GetBindingExpression(statusText, TextBlock.TextProperty));
            Assert.Null(BindingOperations.GetBindingExpression(dueText, TextBlock.TextProperty));

            Assert.Equal("Pump", nameText.Text);
            Assert.Equal("1,234.50", priceText.Text);
            Assert.Equal("Pending", statusText.Text);
            Assert.Equal("2028-02-29", dueText.Text);

            // Live UI-thread update + Language change
            vm.Rows[0].Price = 9876.54m;
            Assert.Equal("9,876.54", priceText.Text);
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("9.876,54", priceText.Text);

            // Worker-thread burst coalescing
            Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                    vm.Rows[0].Name = "Pump-" + i;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Pump-99", nameText.Text);

            // Smart clipboard still works via stock DataGridTextColumn.Binding!
            Assert.Equal("9.876,54", grid.Columns[1].OnCopyingCellClipboardContent(vm.Rows[0]));
        });
    }
}
