using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private sealed class ShiftedCalendar : GregorianCalendar
    {
        public int Shift { get; set; }
        public override int GetYear(DateTime time) => base.GetYear(time) + Shift;
    }

    [Fact]
    public void Direct_DataGrid_copy_resumes_reuse_after_distinct_prices_and_observes_mutable_culture()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="{= Amount * 1m}" Format="N2" />
                <Column Bind="{= Stamp}" Format="yyyy/MM/dd" />
            </DataGrid>
            """, dataType: "local:FormatCacheVm", extraSource: FormatCacheModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FormatCacheVm", true)!)!;
            var grid = (DataGrid)view.FindName("Grid");
            view.DataContext = vm;
            object row = vm.Rows[0];
            string Copy(int index, CultureInfo culture)
            {
                var binding = Assert.IsType<Binding>(grid.Columns[index].ClipboardContentBinding);
                return Assert.IsType<string>(binding.Converter.Convert(row, typeof(string), null, culture));
            }

            var en = CultureInfo.GetCultureInfo("en-US");
            for (int i = 0; i < 128; i++)
            {
                decimal price = 4000.25m + i;
                vm.Rows[0].Amount = price;
                Assert.Equal(price.ToString("N2", en), Copy(0, en));
            }
            vm.Rows[0].Amount = 1.25m;
            var original = Copy(0, en);
            vm.Rows[0].Amount = 2.50m;
            Assert.Equal("2.50", Copy(0, en));
            vm.Rows[0].Amount = 1.25m;
            Assert.Same(original, Copy(0, en));

            // A changing raw measurement can settle to one displayed price.
            // Reuse should recover even if the raw values never repeat.
            for (int i = 0; i < 256; i++)
            {
                decimal price = i < 64 ? 5000m + i : 123.45m + i / 100000m;
                vm.Rows[0].Amount = price;
                Assert.Equal(price.ToString("N2", en), Copy(0, en));
            }
            var rounded = Copy(0, en);
            vm.Rows[0].Amount = 123.453m;
            Assert.Same(rounded, Copy(0, en));

            // Scroll through a long range of distinct prices, then stay
            // on the same viewport and change the two alternating values.
            for (int i = 0; i < 2048; i++)
            {
                decimal price = 10000.25m + i;
                vm.Rows[0].Amount = price;
                Assert.Equal(price.ToString("N2", en), Copy(0, en));
            }
            for (int i = 0; i < 64; i++)
            {
                vm.Rows[0].Amount = (i & 1) == 0 ? 1.25m : 2.50m;
                Assert.Equal((i & 1) == 0 ? "1.25" : "2.50", Copy(0, en));
            }
            var warmPrice = Copy(0, en);
            vm.Rows[0].Amount = 1.25m;
            Assert.Equal("1.25", Copy(0, en));
            vm.Rows[0].Amount = 2.50m;
            Assert.Same(warmPrice, Copy(0, en));

            vm.Rows[0].Amount = 1.25m;
            var de = CultureInfo.GetCultureInfo("de-DE");
            for (var i = 0; i < 10; i++)
            {
                Assert.Equal("1,25", Copy(0, de));
                Assert.Equal("1.25", Copy(0, en));
            }

            var custom = (CultureInfo)en.Clone();
            Assert.Equal("1.25", Copy(0, custom));
            Assert.Equal("2028/02/29", Copy(1, custom));
            custom.NumberFormat.NumberDecimalSeparator = ",";
            custom.DateTimeFormat.DateSeparator = ".";
            Assert.Equal("1,25", Copy(0, custom));
            Assert.Equal("2028.02.29", Copy(1, custom));
            custom.NumberFormat.NumberDecimalSeparator = "·";
            Assert.Equal("1·25", Copy(0, CultureInfo.ReadOnly(custom)));
            Assert.Equal("1.25", Copy(0, en));
            Assert.Equal("1,25", Copy(0, de));
            Assert.Equal("2028/02/29", Copy(1, en));

            var dated = (CultureInfo)en.Clone();
            dated.DateTimeFormat.Calendar = new ShiftedCalendar();
            dated = CultureInfo.ReadOnly(dated);
            var calendar = Assert.IsType<ShiftedCalendar>(dated.DateTimeFormat.Calendar);
            Assert.True(calendar.IsReadOnly);
            Assert.Equal("2028/02/29", Copy(1, dated));
            calendar.Shift = 4;
            Assert.Equal("2032/02/29", Copy(1, dated));
        });
    }

    [Fact]
    public void Direct_DataGrid_displays_clock_time_for_equal_instants_with_different_offsets()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Stamp" Format="yyyy-MM-dd HH:mm" />
            </DataGrid>
            """, dataType: "local:Schedule", extraSource: """
                using System;
                namespace NativePrepareFixture;
                public sealed class Arrival(DateTimeOffset stamp)
                {
                    public DateTimeOffset Stamp => stamp;
                }
                public sealed class Schedule
                {
                    private static readonly DateTimeOffset Utc = new(2028, 2, 29, 23, 30, 0, TimeSpan.Zero);
                    public Arrival[] Rows { get; } = [new(Utc), new(Utc.ToOffset(TimeSpan.FromHours(2))), new(Utc)];
                }
                """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Schedule", true)!);
            using var host = new HwndSource(new HwndSourceParameters("OffsetClock")
            {
                WindowStyle = 0, Width = 430, Height = 240
            });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            string Clock(int index)
            {
                var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(index));
                return Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(row)).Text;
            }
            Assert.Equal("2028-02-29 23:30", Clock(0));
            Assert.Equal("2028-03-01 01:30", Clock(1));
            Assert.Same(Clock(0), Clock(2));
        });
    }
}
