using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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

    private const string DirectPathModel = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public enum DisplayState : short { @event = -1, Active = 4 }
        public enum DisplayAlias { First = 4, AlsoFirst = 4 }
        [Flags] public enum DisplayBits { A = 1, B = 2, C = 4 }
        public sealed class Branch : INotifyPropertyChanged
        {
            private Branch? child;
            private string? name;
            private PropertyChangedEventHandler? changed;
            public Action? BeforeAdd { get; set; }
            public Action? AfterRemove { get; set; }
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { BeforeAdd?.Invoke(); changed += value; }
                remove { changed -= value; AfterRemove?.Invoke(); }
            }
            public int Subscribers => changed?.GetInvocationList().Length ?? 0;
            public int Reads { get; private set; }
            public int PriceReads { get; private set; }
            public int ChildReads { get; private set; }
            public void SetNameSilently(string value) => name = value;
            public void SetChildSilently(Branch? value) => child = value;
            public void Raise(string? property) => changed?.Invoke(this, new(property));
            public bool Fail { get; set; }
            public Branch? ReplaceOnRead { get; set; }
            public Branch? Child
            {
                get
                {
                    ChildReads++;
                    if (Fail) throw new InvalidOperationException("Unavailable child");
                    var current = child;
                    if (ReplaceOnRead is { } replacement)
                    {
                        ReplaceOnRead = null;
                        Child = replacement;
                    }
                    return current;
                }
                set { child = value; Raise(nameof(Child)); }
            }
            public string? Name { get { Reads++; return name; } set { name = value; Raise(nameof(Name)); } }
            public int Count => -42;
            public decimal? Price { get { PriceReads++; return 1234.56m; } }
            public decimal? Amount { get; set; }
            public double Rate { get; set; }
            public int? Code { get; set; }
            public DisplayState? State => (DisplayState?)Code;
            public DisplayAlias? Alias => (DisplayAlias?)Code;
            public DisplayBits? Bits => (DisplayBits?)Code;
            public Branch? @class => child;
            public string? @event => name;
        }
        public sealed class BranchVm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public ObservableCollection<Branch> Rows { get; } =
            [
                new Branch { Name = "Root", Child = new Branch { Name = "Middle", Child = new Branch { Name = "Leaf" } } }
            ];
            public Branch Other { get; } = new Branch { Child = new Branch { Child = new Branch { Name = "Other" } } };
            public ObservableCollection<PlainRow> PlainRows { get; } = [new PlainRow()];
        }
        public record PlainRow
        {
            public Branch Child { get; } = new Branch { Name = "Plain" };
        }
        """;

    private static NativeFixture PrepareDirectPathGrid(string columns, int columnCount, string rows = "Rows",
        string language = "en-US", bool direct = true)
    {
        var source = "{Bind " + rows + "}";
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid x:Name="Grid" ItemsSource="{{source}}" CanUserAddRows="False" Language="{{language}}">
                {{columns}}
            </DataGrid>
            """, dataType: "local:BranchVm", extraSource: DirectPathModel,
            implicitProperties: true, implicitExtensions: true, directBindings: direct);
        fixture.AssertSuccess(columnCount + 1);
        return fixture;
    }

    private static void RunDirectPathGrid(string columns, int columnCount, Action<dynamic, DataGrid, DataGridRow> test,
        string rows = "Rows", string language = "en-US")
    {
        var fixture = PrepareDirectPathGrid(columns, columnCount, rows, language);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            using var host = new HwndSource(new HwndSourceParameters("DirectPathGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row);
            foreach (var column in grid.Columns)
            {
                var text = Assert.IsAssignableFrom<TextBlock>(column.GetCellContent(row));
                Assert.False(BindingOperations.IsDataBound(text, TextBlock.TextProperty));
            }
            test(vm, grid, row);
        });
    }

    [Fact]
    public void Direct_DataGrid_reads_each_display_value_once_when_the_cell_inherits_its_row()
    {
        RunDirectPathGrid("""
            <Column Bind="Name" />
            <Column Bind="Child.Name" />
            <Column Bind="Child.Price" Format="N2" />
            """, 3, (vm, grid, row) =>
        {
            Assert.Equal("Root", ((TextBlock)grid.Columns[0].GetCellContent(row)).Text);
            Assert.Equal("Middle", ((TextBlock)grid.Columns[1].GetCellContent(row)).Text);
            Assert.Equal("1.234,56", ((TextBlock)grid.Columns[2].GetCellContent(row)).Text);
            Assert.Equal(1, (int)vm.Rows[0].Reads);
            Assert.Equal(1, (int)vm.Rows[0].Child.Reads);
            Assert.Equal(1, (int)vm.Rows[0].Child.PriceReads);

            vm.Rows[0].Child.SetNameSilently("Changed");
            grid.Language = XmlLanguage.GetLanguage("en-US");
            Assert.Equal("Changed", ((TextBlock)grid.Columns[1].GetCellContent(row)).Text);
            Assert.Equal("1,234.56", ((TextBlock)grid.Columns[2].GetCellContent(row)).Text);
        }, language: "de-DE");
    }

    [Fact]
    public void Direct_DataGrid_number_text_tracks_scale_signed_zero_overrides_and_language()
    {
        RunDirectPathGrid("""
            <Column Bind="Child.Amount" Format="G" />
            <Column Bind="Child.Amount" Format="N2" />
            <Column Bind="Child.Rate" Format="G" />
            <Column Bind="Child.Amount" />
            """, 4, (vm, grid, row) =>
        {
            dynamic child = vm.Rows[0].Child;
            TextBlock Cell(int slot) => (TextBlock)grid.Columns[slot].GetCellContent(row);
            Assert.Empty(Cell(0).Text);
            // Dynamic call sites can reuse numerically equal literal arguments.
            child.Amount = new decimal(10, 0, 0, false, 1);
            child.Raise("");
            Assert.Equal("1.0", Cell(0).Text);
            Assert.Equal("1.0", Cell(3).Text);
            Assert.Equal("0", Cell(2).Text);
            child.Amount = new decimal(100, 0, 0, false, 2);
            child.Rate = BitConverter.Int64BitsToDouble(long.MinValue);
            Assert.Equal(2, ((decimal)child.Amount).Scale);
            Assert.True(double.IsNegative((double)child.Rate));
            child.Raise(null);
            Assert.Equal("1.00", Cell(0).Text);
            Assert.Equal("1.00", Cell(3).Text);
            Assert.Equal("-0", Cell(2).Text);
            Cell(1).Text = "Changed by the application";
            child.Raise("Amount");
            Assert.Equal("1.00", Cell(1).Text);
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("1,00", Cell(1).Text);
            child.Amount = null;
            child.Raise("Amount");
            Assert.Empty(Cell(1).Text);
            child.Amount = new decimal(100, 0, 0, false, 2);
            child.Raise("Amount");
            Assert.Equal("1,00", Cell(1).Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_enum_names_preserve_flags_aliases_undefined_and_nullable_values()
    {
        RunDirectPathGrid("""
            <Column Bind="State" />
            <Column Bind="Bits" />
            <Column Bind="Alias" />
            """, 3, (vm, grid, row) =>
        {
            dynamic item = vm.Rows[0];
            var state = (TextBlock)grid.Columns[0].GetCellContent(row);
            var bits = (TextBlock)grid.Columns[1].GetCellContent(row);
            var alias = (TextBlock)grid.Columns[2].GetCellContent(row);
            foreach (var code in new int?[] { -1, 3, 4, 15, null, 4 })
            {
                item.Code = code;
                item.Raise("");
                Assert.Equal(((object?)item.State)?.ToString() ?? "", state.Text);
                Assert.Equal(((object?)item.Bits)?.ToString() ?? "", bits.Text);
                Assert.Equal(((object?)item.Alias)?.ToString() ?? "", alias.Text);
            }
        });
    }

    [Fact]
    public void Direct_DataGrid_missing_value_still_takes_precedence_over_a_style_text_setter()
    {
        RunDirectPathGrid("""<Column Bind="Child.Child.Child.Name" />""", 1, (vm, grid, row) =>
        {
            var column = (DataGridTextColumn)grid.Columns[0];
            Assert.Empty(((TextBlock)column.GetCellContent(row)).Text);
            var style = new Style(typeof(TextBlock), column.ElementStyle);
            style.Setters.Add(new Setter(TextBlock.TextProperty, "Style text"));
            column.ElementStyle = style;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var text = (TextBlock)column.GetCellContent(row);
            Assert.Empty(text.Text);
            vm.Rows[0].Child.Child.Child = vm.Rows[0];
            Assert.Equal("Root", text.Text);
            vm.Rows[0].Child.Child.Child = null;
            Assert.Empty(text.Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_observes_a_styled_cell_context_before_the_grid_is_loaded()
    {
        var fixture = PrepareDirectPathGrid("""
            <Column Bind="Child.Child.Name" />
            <Column Bind="Name" />
            """, 2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            var grid = (DataGrid)view.FindName("Grid");
            var column = (DataGridTextColumn)grid.Columns[0];
            var style = new Style(typeof(TextBlock), column.ElementStyle);
            style.Setters.Add(new Setter(FrameworkElement.DataContextProperty, (object)vm.Other));
            column.ElementStyle = style;
            var empty = (DataGridTextColumn)grid.Columns[1];
            var emptyStyle = new Style(typeof(TextBlock), empty.ElementStyle);
            emptyStyle.Setters.Add(new Setter(FrameworkElement.DataContextProperty, null));
            emptyStyle.Setters.Add(new Setter(TextBlock.TextProperty, "Style text"));
            empty.ElementStyle = emptyStyle;
            view.DataContext = vm;
            view.Measure(new Size(600, 300));
            view.Arrange(new Rect(0, 0, 600, 300));
            view.UpdateLayout();
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var text = (TextBlock)column.GetCellContent(row);
            Assert.False(text.IsLoaded);
            Assert.Same((object)vm.Other, text.DataContext);
            Assert.Equal("Other", text.Text);
            vm.Other.Child.Child.Name = "Styled";
            vm.Rows[0].Child.Child.Name = "Original";
            Assert.Equal("Styled", text.Text);
            var blank = (TextBlock)empty.GetCellContent(row);
            Assert.Null(blank.DataContext);
            Assert.Empty(blank.Text);
            empty.ElementStyle = null;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Root", ((TextBlock)empty.GetCellContent(row)).Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_respects_in_place_changes_before_the_binding_is_used()
    {
        var fixture = PrepareDirectPathGrid("""
            <Column Bind="Child.Name" Width="110" />
            <Column Bind="Child.Name" Width="110" Editable="True" />
            <Column Bind="Child.Name" Width="110" />
            <Column Bind="Child.Name" Width="110" />
            """, 4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            var grid = (DataGrid)view.FindName("Grid");
            Binding At(int i) => (Binding)((DataGridTextColumn)grid.Columns[i]).Binding;
            At(0).StringFormat = "Custom {0}";
            At(1).Path = new PropertyPath("Name");
            At(2).Source = vm.Other.Child;
            At(3).TargetNullValue = "(empty)";
            At(3).FallbackValue = "(unavailable)";
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("FormattedGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            string Display(int i) => ((TextBlock)grid.Columns[i].GetCellContent(row)).Text;
            Assert.Equal("Custom Middle", Display(0));
            Assert.Equal("Root", Display(1));
            Assert.Equal("Other", Display(2));
            Assert.Equal("Middle", Display(3));
            vm.Rows[0].Child.Name = "Changed";
            Assert.Equal("Custom Changed", Display(0));
            vm.Rows[0].Child.Name = null;
            Assert.Equal("(empty)", Display(3));
            vm.Rows[0].Child = null;
            Assert.Equal("(unavailable)", Display(3));
            Assert.Equal("Root", Display(1));
            Assert.Equal("Other", Display(2));
            var rebound = grid.Columns[1];
            grid.CurrentCell = new DataGridCellInfo((object)vm.Rows[0], rebound);
            grid.UpdateLayout();
            Assert.True(grid.BeginEdit());
            var editor = Assert.IsAssignableFrom<TextBox>(rebound.GetCellContent(row));
            editor.Text = "Updated";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal("Updated", (string)vm.Rows[0].Name);
            Assert.Equal("Updated", Display(1));
        });
    }

    [Fact]
    public void Direct_DataGrid_distinguishes_an_explicit_null_source_from_an_unset_source()
    {
        var fixture = PrepareDirectPathGrid("""
            <Column Bind="Child.Name" />
            <Column Bind="Child.Name" />
            <Column Bind="Child.Name" />
            """, 3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            Binding At(int i) => (Binding)((DataGridTextColumn)grid.Columns[i]).Binding;
            At(1).Source = null;
            At(2).Source = null;
            At(2).Source = DependencyProperty.UnsetValue;
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            view.DataContext = vm;
            view.Measure(new Size(600, 300));
            view.Arrange(new Rect(0, 0, 600, 300));
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            TextBlock Cell(int i) => (TextBlock)grid.Columns[i].GetCellContent(row);
            Assert.Equal("Middle", Cell(0).Text);
            Assert.Empty(Cell(1).Text);
            Assert.Equal("Middle", Cell(2).Text);
            Assert.False(BindingOperations.IsDataBound(Cell(0), TextBlock.TextProperty));
            Assert.True(BindingOperations.IsDataBound(Cell(1), TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(Cell(2), TextBlock.TextProperty));
            vm.Rows[0].Child.Name = "Changed";
            Assert.Equal("Changed", Cell(0).Text);
            Assert.Empty(Cell(1).Text);
            Assert.Equal("Changed", Cell(2).Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_uses_a_customized_path_parameter_before_first_display()
    {
        var fixture = PrepareDirectPathGrid("""
            <Column Bind="Child.Name" />
            <Column Bind="Child.Count" />
            """, 2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = (DataGrid)view.FindName("Grid");
            var original = (Binding)((DataGridTextColumn)grid.Columns[0]).Binding;
            var other = (Binding)((DataGridTextColumn)grid.Columns[1]).Binding;
            original.Path.PathParameters[1] = other.Path.PathParameters[1];
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!);
            view.Measure(new Size(600, 300));
            view.Arrange(new Rect(0, 0, 600, 300));
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var display = (TextBlock)grid.Columns[0].GetCellContent(row);
            Assert.Equal("-42", display.Text);
            Assert.True(BindingOperations.IsDataBound(display, TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(grid.Columns[1].GetCellContent(row), TextBlock.TextProperty));
        });
    }

    [Fact]
    public void Direct_DataGrid_seals_the_column_binding_after_first_use_like_WPF()
    {
        RunDirectPathGrid("""<Column Bind="Child.Name" />""", 1, (_, grid, row) =>
        {
            var column = (DataGridTextColumn)grid.Columns[0];
            var binding = (Binding)column.Binding;
            Assert.Throws<InvalidOperationException>(() => binding.Path = new PropertyPath("Name"));
            Assert.Throws<InvalidOperationException>(() => binding.StringFormat = "Changed {0}");
            Assert.Equal("Middle", ((TextBlock)column.GetCellContent(row)).Text);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Direct_DataGrid_checks_the_actual_edit_receiver_independently_of_the_display_context(
        bool direct, bool hasReceiver)
    {
        var fixture = PrepareDirectPathGrid("""<Column Bind="Child.Child.Name" Editable="True" />""", 1,
            direct: direct);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            dynamic item = vm.Rows[0], original = item.Child;
            if (hasReceiver)
            {
                item.Child = null;
                vm.Other.Child = null;
            }
            var grid = (DataGrid)view.FindName("Grid");
            var column = (DataGridTextColumn)grid.Columns[0];
            var style = new Style(typeof(TextBlock), column.ElementStyle);
            style.Setters.Add(new Setter(FrameworkElement.DataContextProperty, (object)vm.Other));
            column.ElementStyle = style;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("StyledEditGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var display = (TextBlock)column.GetCellContent(row);
            Assert.Same((object)vm.Other, display.DataContext);
            Assert.Equal(hasReceiver ? "" : "Other", display.Text);
            Assert.Equal(!direct, BindingOperations.IsDataBound(display, TextBlock.TextProperty));

            grid.CurrentCell = new DataGridCellInfo((object)item, column);
            grid.UpdateLayout();
            // Swap the real receiver without refreshing the styled display first.
            item.SetChildSilently(hasReceiver ? original : null);
            Assert.Equal(hasReceiver, grid.BeginEdit());
            if (!hasReceiver) return;
            var editor = Assert.IsAssignableFrom<TextBox>(column.GetCellContent(row));
            Assert.Equal("Leaf", editor.Text);
            editor.Text = "Written";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal("Written", (string)item.Child.Child.Name);
            Assert.Null((object?)vm.Other.Child);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Direct_DataGrid_replacing_the_column_binding_switches_display_copy_and_edit_together(bool beforeLayout)
    {
        var fixture = PrepareDirectPathGrid("""<Column Bind="Child.Name" Editable="True" />""", 1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            dynamic root = vm.Rows[0], previous = root.Child;
            var grid = (DataGrid)view.FindName("Grid");
            var column = (DataGridTextColumn)grid.Columns[0];
            var replacement = new Binding("Name") { Mode = BindingMode.TwoWay };
            if (beforeLayout) column.Binding = replacement;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("ReboundGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            if (!beforeLayout)
            {
                var direct = (TextBlock)column.GetCellContent(row);
                Assert.Equal("Middle", direct.Text);
                Assert.False(BindingOperations.IsDataBound(direct, TextBlock.TextProperty));
                column.Binding = replacement;
                grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            Assert.Equal("Root", ((TextBlock)column.GetCellContent(row)).Text);
            previous.Name = "Old path";
            root.Name = "Current";
            root.Child = null;
            Assert.Equal("Current", ((TextBlock)column.GetCellContent(row)).Text);
            Assert.Equal("Current", column.OnCopyingCellClipboardContent((object)root));
            grid.CurrentCell = new DataGridCellInfo((object)root, column);
            grid.UpdateLayout();
            Assert.True(grid.BeginEdit());
            var editor = Assert.IsAssignableFrom<TextBox>(column.GetCellContent(row));
            Assert.Equal("Current", editor.Text);
            editor.Text = "Edited";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal("Edited", (string)root.Name);
            Assert.Equal("Old path", (string)previous.Name);
            Assert.Equal("Edited", ((TextBlock)column.GetCellContent(row)).Text);

            root.Child = previous;
            column.Binding = null;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Empty(((TextBlock)column.GetCellContent(row)).Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_TX0241_counts_flat_and_dotted_columns_once_alongside_WPF_checkboxes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
                <Column Bind="Name" />
                <Column Bind="Child.Child.Name" />
                <Column Bind="Child.Price" Format="N2" />
                <Column Bind="Child.Fail" />
            </DataGrid>
            """, dataType: "local:BranchVm", extraSource: DirectPathModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);
        fixture.AssertSuccess(5);
        var summary = Assert.Single(fixture.Result.Diagnostics,
            d => d.Id == "TX0241" && d.Message.StartsWith("Direct bindings:", StringComparison.Ordinal));
        Assert.Equal("Direct bindings: 4/5 (80%) — 1 fell back to stock WPF Binding.", summary.Message);
        var directColumns = fixture.Result.BindingExplanations.Where(e => e.ReasonCode == "direct-column").ToArray();
        Assert.Equal(new[] { "Name", "Child.Child.Name", "Child.Price" },
            directColumns.Select(e => fixture.Input.Text.Substring(e.Span.Start, e.Span.Length)));
        Assert.Contains("Child.Child.Name", directColumns[1].Message);
        Assert.Contains("Child.Price (format 'N2')", directColumns[2].Message);
    }

    [Fact]
    public void Direct_DataGrid_plain_records_preserve_one_time_display_even_when_children_notify()
    {
        RunDirectPathGrid("""
            <Column Bind="Child.Name" />
            <Column Bind="Child.Name" Editable="True" />
            """, 2, (vm, grid, row) =>
        {
            var snapshot = (TextBlock)grid.Columns[0].GetCellContent(row);
            var editable = (TextBlock)grid.Columns[1].GetCellContent(row);
            dynamic child = vm.PlainRows[0].Child;
            Assert.Equal("Plain", snapshot.Text);
            Assert.Equal(1, (int)child.Subscribers);
            child.Name = "New";
            Assert.Equal("Plain", snapshot.Text);
            Assert.Equal("New", editable.Text);
        }, rows: "PlainRows");
    }

    [Fact]
    public void Direct_DataGrid_one_time_cells_refresh_on_language_or_style_changes_but_not_host_reattachment()
    {
        RunDirectPathGrid("""<Column Bind="Child.Name" />""", 1, (vm, grid, row) =>
        {
            var column = (DataGridTextColumn)grid.Columns[0];
            dynamic child = vm.PlainRows[0].Child;
            string Display() => ((TextBlock)column.GetCellContent(row)).Text;
            Assert.Equal("Plain", Display());
            child.Name = "Language";
            Assert.Equal("Plain", Display());
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Language", Display());
            child.Name = "Style";
            var style = new Style(typeof(TextBlock), column.ElementStyle);
            style.Setters.Add(new Setter(TextBlock.FontSizeProperty, 17d));
            column.ElementStyle = style;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Style", Display());

            child.Name = "Unobserved";
            var source = (HwndSource)PresentationSource.FromVisual(grid);
            var root = source.RootVisual;
            source.RootVisual = null;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            source.RootVisual = root;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Style", Display());
        }, rows: "PlainRows");
    }

    [Fact]
    public void Direct_DataGrid_refreshes_only_the_notified_suffix_on_the_UI_thread_and_rechecks_workers()
    {
        RunDirectPathGrid("""<Column Bind="Child.Child.Name" />""", 1, (vm, grid, row) =>
        {
            dynamic root = vm.Rows[0], middle = root.Child, leaf = middle.Child;
            var text = (TextBlock)grid.Columns[0].GetCellContent(row);
            int rootReads = root.ChildReads, middleReads = middle.ChildReads;
            root.Fail = true;
            leaf.Name = "Live";
            Assert.Equal("Live", text.Text);
            Assert.Equal(rootReads, (int)root.ChildReads);
            Assert.Equal(middleReads, (int)middle.ChildReads);

            dynamic next = vm.Other.Child.Child;
            middle.Child = next;
            Assert.Equal("Other", text.Text);
            Assert.Equal(rootReads, (int)root.ChildReads);
            Assert.Equal(middleReads + 1, (int)middle.ChildReads);
            Assert.Equal(0, (int)leaf.Subscribers);

            // WPF revalidates the whole path on the dispatcher for worker changes.
            root.Fail = false;
            middle.SetChildSilently(leaf);
            next.Name = "Still observed";
            Assert.Equal("Still observed", text.Text);
            Task.Run(() => { next.Name = "Stale"; }).GetAwaiter().GetResult();
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Live", text.Text);
            Assert.Equal(0, (int)next.Subscribers);
            Assert.Equal(1, (int)leaf.Subscribers);
        });
    }

    [Fact]
    public void Direct_DataGrid_uses_the_latest_row_when_subscription_accessors_change_the_context()
    {
        RunDirectPathGrid("""<Column Bind="Child.Name" />""", 1, (vm, grid, row) =>
        {
            var cell = (TextBlock)grid.Columns[0].GetCellContent(row);
            dynamic a = vm.Rows[0], b = vm.Other, c = a.Child;
            a.AfterRemove = (Action)(() =>
            {
                a.AfterRemove = null;
                cell.DataContext = c;
            });
            cell.DataContext = b;
            Assert.Same((object)c, cell.DataContext);
            Assert.Equal("Leaf", cell.Text);
            Assert.Equal(0, (int)b.Subscribers);
            Assert.Equal(1, (int)c.Subscribers);

            // Change away and back before the custom add accessor installs the delegate.
            b.BeforeAdd = (Action)(() =>
            {
                b.BeforeAdd = null;
                cell.DataContext = a;
                cell.DataContext = b;
            });
            cell.DataContext = b;
            Assert.Same((object)b, cell.DataContext);
            Assert.Equal(1, (int)b.Subscribers);
            Assert.Equal(0, (int)c.Subscribers);
            b.Child.Name = "Latest";
            Assert.Equal("Latest", cell.Text);
            cell.DataContext = null;
            Assert.Equal(0, (int)b.Subscribers);
        });
    }

    [Fact]
    public void Direct_DataGrid_recovers_after_failed_and_reentrant_getters_without_observing_stale_children()
    {
        RunDirectPathGrid("""<Column Bind="Child.Child.Name" Editable="True" />""", 1, (vm, grid, row) =>
        {
            var text = (TextBlock)grid.Columns[0].GetCellContent(row);
            dynamic root = vm.Rows[0], middle = root.Child, leaf = middle.Child;
            grid.CurrentCell = new DataGridCellInfo((object)root, grid.Columns[0]);
            grid.UpdateLayout();
            middle.Fail = true;
            middle.Raise("Child");
            Assert.Equal("", text.Text);
            Assert.Equal(0, (int)leaf.Subscribers);
            Assert.False(grid.BeginEdit());
            middle.Fail = false;
            middle.Raise("Child");
            Assert.Equal("Leaf", text.Text);

            int reads = leaf.Reads;
            middle.ReplaceOnRead = vm.Other.Child.Child;
            middle.Raise("Child");
            Assert.Equal("Other", text.Text);
            Assert.Equal(0, (int)leaf.Subscribers);
            Assert.Equal(reads, (int)leaf.Reads);
            middle.Child.Name = "Current";
            Assert.Equal("Current", text.Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_tracks_each_path_owner_through_nulls_cycles_and_worker_replacements()
    {
        RunDirectPathGrid("""<Column Bind="Child.Child.Name" />""", 1, (vm, grid, row) =>
        {
            var text = (TextBlock)grid.Columns[0].GetCellContent(row);
            dynamic root = vm.Rows[0], middle = root.Child, leaf = middle.Child;
            Assert.Equal("Leaf", text.Text);
            Assert.Equal(1, (int)leaf.Subscribers);
            int reads = leaf.Reads;
            root.Raise("Name");
            middle.Raise("Name");
            leaf.Raise("Child");
            Assert.Equal(reads, (int)leaf.Reads);
            middle.Raise(null);
            leaf.Raise("");
            Assert.Equal(reads + 2, (int)leaf.Reads);
            leaf.Name = null;
            Assert.Equal("", text.Text);
            leaf.Name = "Renamed";
            Assert.Equal("Renamed", text.Text);

            Task.Run(() =>
            {
                for (int i = 0; i < 100; i++) leaf.Name = "Old-" + i;
                middle.Child = vm.Other.Child.Child;
                middle.Child.Name = "Newest";
            }).GetAwaiter().GetResult();
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Newest", text.Text);
            Assert.Equal(0, (int)leaf.Subscribers);
            Assert.Equal(1, (int)middle.Child.Subscribers);
            middle.Child = null;
            Assert.Equal("", text.Text);
            middle.Child = leaf;
            Assert.Equal("Old-99", text.Text);
            root.Child = null;
            Assert.Equal("", text.Text);
            Assert.Equal(0, (int)leaf.Subscribers);
            Assert.Equal(0, (int)middle.Subscribers);

            int rootSubscriptions = root.Subscribers;
            root.Child = root;
            Assert.Equal("Root", text.Text);
            Assert.Equal(rootSubscriptions, (int)root.Subscribers);
            root.Name = "Loop";
            Assert.Equal("Loop", text.Text);
            root.Child = middle;
            Assert.Equal("Old-99", text.Text);
            middle.Child = middle;
            Assert.Equal("Middle", text.Text);
            Assert.Equal(1, (int)middle.Subscribers);
            Assert.Equal(0, (int)leaf.Subscribers);
            root.Child = null;
            Assert.Equal(0, (int)middle.Subscribers);
        });
    }

    private static (TextBlock Cell, dynamic Model) LoadDetachedPathCell(NativeFixture fixture)
    {
        var (asm, view) = LoadLiveView(fixture);
        dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
        view.DataContext = vm;
        var grid = (DataGrid)view.FindName("Grid");
        view.Measure(new Size(600, 300));
        view.Arrange(new Rect(0, 0, 600, 300));
        view.UpdateLayout();
        grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var cell = (TextBlock)grid.Columns[0].GetCellContent(container);
        Assert.False(cell.IsLoaded);
        Assert.False(BindingOperations.IsDataBound(cell, TextBlock.TextProperty));
        Assert.Equal("Leaf", cell.Text);
        return (cell, vm);
    }

    [Fact]
    public void Direct_DataGrid_dispatcher_shutdown_detaches_live_paths_on_the_owner_thread()
    {
        var fixture = PrepareDirectPathGrid("""<Column Bind="Child.Child.Name" />""", 1);
        RunOnSta(() =>
        {
            var (cell, vm) = LoadDetachedPathCell(fixture);
            dynamic root = vm.Rows[0], middle = root.Child, leaf = middle.Child;
            var ownerThread = Environment.CurrentManagedThreadId;
            var removedOn = 0;
            leaf.AfterRemove = (Action)(() => removedOn = Environment.CurrentManagedThreadId);
            Assert.Equal(1, (int)leaf.Subscribers);
            cell.Dispatcher.InvokeShutdown();
            Assert.Equal(ownerThread, removedOn);
            Assert.Equal(0, (int)root.Subscribers);
            Assert.Equal(0, (int)middle.Subscribers);
            Assert.Equal(0, (int)leaf.Subscribers);
            GC.KeepAlive(cell);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Direct_DataGrid_purges_discarded_never_mounted_cells_on_the_ui_thread(bool retainModel, bool notifyFromWorker)
    {
        var fixture = PrepareDirectPathGrid("""<Column Bind="Child.Child.Name" />""", 1);
        RunOnSta(() =>
        {
            var (cell, row, middle, retained) = DiscardGrid(fixture, retainModel);
            var ownerThread = Environment.CurrentManagedThreadId;
            var removedOn = 0;
            dynamic source = retained;
            dynamic leaf = retainModel ? source.Rows[0].Child.Child : source;
            leaf.AfterRemove = (Action)(() => removedOn = Environment.CurrentManagedThreadId);
            for (var i = 0; i < 8 && (cell.IsAlive || !retainModel && (row.IsAlive || middle.IsAlive)); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                PumpDispatcher(10);
            }
            Assert.False(cell.IsAlive, "A retained source kept the unmounted cell alive.");
            if (!retainModel)
            {
                Assert.False(row.IsAlive, "A retained leaf kept the discarded row alive.");
                Assert.False(middle.IsAlive, "A retained leaf kept its former parent alive.");
            }

            if (notifyFromWorker)
                Task.Run(() => { leaf.Raise("Name"); }).GetAwaiter().GetResult();
            else
                ScheduleWeakListenerCleanup();
            int Handlers() => retainModel
                ? (int)source.Rows[0].Subscribers + (int)source.Rows[0].Child.Subscribers +
                    (int)source.Rows[0].Child.Child.Subscribers
                : (int)source.Subscribers;
            for (var i = 0; i < 50 && Handlers() != 0; i++)
                PumpDispatcher(20);
            Assert.Equal(0, Handlers());
            Assert.Equal(ownerThread, removedOn);
            GC.KeepAlive(retained);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Cell, WeakReference Row, WeakReference Middle, object Retained)
            DiscardGrid(NativeFixture fixture, bool retainModel)
        {
            var (cell, vm) = LoadDetachedPathCell(fixture);
            dynamic row = vm.Rows[0], middle = row.Child, leaf = middle.Child;
            Assert.True((int)leaf.Subscribers > 0);
            return (new WeakReference(cell), new WeakReference((object)row), new WeakReference((object)middle),
                retainModel ? (object)vm : (object)leaf);
        }
    }

    [Fact]
    public void Direct_DataGrid_recycling_equal_labels_switches_the_listener_without_a_transient_blank()
    {
        var fixture = PrepareDirectPathGrid("""<Column Bind="Child.Name" />""", 1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.BranchVm", true)!)!;
            var branch = asm.GetType("NativePrepareFixture.Branch", true)!;
            for (var i = 1; i < 128; i++)
            {
                dynamic item = Activator.CreateInstance(branch)!;
                item.Child = (dynamic)Activator.CreateInstance(branch)!;
                item.Child.Name = "Middle";
                vm.Rows.Add(item);
            }
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            grid.RowHeight = 24;
            VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Item);
            VirtualizingPanel.SetCacheLength(grid, new VirtualizationCacheLength(0));
            VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
            void Layout()
            {
                view.Measure(new Size(600, 300));
                view.Arrange(new Rect(0, 0, 600, 300));
                view.UpdateLayout();
                grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
            }
            Layout();
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var text = (TextBlock)grid.Columns[0].GetCellContent(row);
            Assert.Equal("Middle", text.Text);
            dynamic previous = vm.Rows[0].Child;
            var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            var writes = 0;
            void Changed(object? sender, EventArgs e) => writes++;
            descriptor.AddValueChanged(text, Changed);
            try
            {
                var panel = Assert.IsAssignableFrom<IScrollInfo>(VisualTreeHelper.GetParent(row));
                panel.SetVerticalOffset(80);
                Layout();
                panel.SetVerticalOffset(110);
                Layout();
                Assert.True(row.GetIndex() >= 110, $"Row 0 recycled to {row.GetIndex()}, panel at {panel.VerticalOffset}.");
                Assert.Same(text, grid.Columns[0].GetCellContent(row));
                Assert.Equal(0, (int)previous.Subscribers);
                Assert.Equal(0, writes);
                dynamic current = row.Item;
                Assert.Equal(1, (int)current.Child.Subscribers);
                previous.Name = "Detached";
                Assert.Equal("Middle", text.Text);
                current.Child.Name = "Fresh";
                Assert.Equal("Fresh", text.Text);
                current.Child = null;
                Assert.Empty(text.Text);
                current.Child = previous;
                Assert.Equal("Detached", text.Text);
                ((DataGridCell)text.Parent).DataContext = BindingOperations.DisconnectedSource;
                Assert.Empty(text.Text);
                Assert.Equal(0, (int)previous.Subscribers);
            }
            finally { descriptor.RemoveValueChanged(text, Changed); }
        });
    }

    [Fact]
    public void Direct_DataGrid_detaches_old_paths_on_recycle_and_ignores_queued_work_after_unload()
    {
        RunDirectPathGrid("""<Column Bind="Child.Child.Name" />""", 1, (vm, grid, row) =>
        {
            var text = (TextBlock)grid.Columns[0].GetCellContent(row);
            dynamic root = vm.Rows[0], other = vm.Other;
            Task.Run(() => { root.Child.Child.Name = "Pending"; }).GetAwaiter().GetResult();
            text.DataContext = other;
            Assert.Equal("Other", text.Text);
            Assert.Equal(0, (int)root.Child.Subscribers);
            Assert.Equal(0, (int)root.Child.Child.Subscribers);
            int reads = other.Child.Child.Reads;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(reads, (int)other.Child.Child.Reads);

            Task.Run(() => { other.Child.Child.Name = "Detached"; }).GetAwaiter().GetResult();
            text.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            text.DataContext = root;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, (int)other.Subscribers);
            Assert.Equal(0, (int)other.Child.Subscribers);
            Assert.Equal(0, (int)other.Child.Child.Subscribers);
            Assert.Equal(0, (int)root.Child.Child.Subscribers);
            text.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("Pending", text.Text);
            root.Child.Child.Name = "Live";
            Assert.Equal("Live", text.Text);
            text.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal("", text.Text);
            Assert.Equal(0, (int)root.Child.Child.Subscribers);
        });
    }

    [Fact]
    public void Direct_DataGrid_dotted_paths_keep_WPF_copy_sort_and_guarded_two_way_editing()
    {
        RunDirectPathGrid("""
            <Column Bind="Child.Child.Name" Editable="True" />
            <Column Bind="Child.Name" Editable="True" />
            """, 2, (vm, grid, row) =>
        {
            dynamic root = vm.Rows[0];
            var column = grid.Columns[0];
            Assert.Equal("Child.Child.Name", column.SortMemberPath);
            Assert.Equal("Leaf", column.OnCopyingCellClipboardContent((object)root));
            grid.CurrentCell = new DataGridCellInfo((object)root, column);
            grid.UpdateLayout();
            Assert.True(grid.BeginEdit());
            var editor = Assert.IsAssignableFrom<TextBox>(column.GetCellContent(row));
            Assert.True(BindingOperations.IsDataBound(editor, TextBox.TextProperty));
            editor.Text = "Edited";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal("Edited", (string)root.Child.Child.Name);
            var text = (TextBlock)column.GetCellContent(row);
            Assert.False(BindingOperations.IsDataBound(text, TextBlock.TextProperty));
            Assert.Equal("Edited", text.Text);
            // Editing must consult the actual row even before a worker refresh runs.
            Task.Run(() => { root.Child.Child = null; }).GetAwaiter().GetResult();
            Assert.False(grid.BeginEdit());
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("", text.Text);
            grid.CurrentCell = new DataGridCellInfo((object)root, grid.Columns[1]);
            grid.UpdateLayout();
            Assert.True(grid.BeginEdit());
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
        });
    }

    [Fact]
    public void Direct_DataGrid_escapes_keyword_segments_and_refreshes_signed_and_formatted_values_on_language_changes()
    {
        RunDirectPathGrid("""
            <Column Bind="class.event" />
            <Column Bind="Child.Count" />
            <Column Bind="Child.Price" Format="N2" />
            """, 3, (vm, grid, row) =>
        {
            var keyword = (TextBlock)grid.Columns[0].GetCellContent(row);
            Assert.Equal("Middle", keyword.Text);
            vm.Rows[0].Child.Name = "Keyword";
            vm.Rows[0].Child.Raise("EVENT");
            Assert.Equal("Keyword", keyword.Text);
            vm.Other.Child.Name = "Replaced";
            vm.Rows[0].Child = vm.Other.Child;
            vm.Rows[0].Raise("Class");
            Assert.Equal("Replaced", keyword.Text);
            var signed = (TextBlock)grid.Columns[1].GetCellContent(row);
            var formatted = (TextBlock)grid.Columns[2].GetCellContent(row);
            Assert.Equal("-42", signed.Text);
            Assert.Equal("1,234.56", formatted.Text);
            grid.Language = XmlLanguage.GetLanguage("sv-SE");
            var culture = grid.Language.GetSpecificCulture();
            Assert.Equal((-42).ToString(culture), signed.Text);
            Assert.Equal(1234.56m.ToString("N2", culture), formatted.Text);
            Assert.Equal(formatted.Text, grid.Columns[2].OnCopyingCellClipboardContent((object)vm.Rows[0]));
        });
    }

    [Fact]
    public void Direct_DataGrid_changing_one_column_font_does_not_clear_unrelated_cell_values()
    {
        RunDirectPathGrid("""<Column Bind="Child.Name" />""", 1, (_, grid, row) =>
        {
            var column = (DataGridTextColumn)grid.Columns[0];
            var text = (TextBlock)column.GetCellContent(row);
            text.Foreground = Brushes.Green;
            text.FontStyle = FontStyles.Italic;
            var initialSize = text.FontSize;
            column.FontSize = initialSize + 5;
            Assert.Equal(initialSize + 5, text.FontSize);
            Assert.Same(Brushes.Green, text.Foreground);
            Assert.Equal(FontStyles.Italic, text.FontStyle);
            column.ClearValue(DataGridTextColumn.FontSizeProperty);
            Assert.Equal(initialSize, text.FontSize);
            Assert.Same(Brushes.Green, text.Foreground);
            Assert.Equal(FontStyles.Italic, text.FontStyle);
        });
    }

    [Fact]
    public void Direct_DataGrid_clearing_column_fonts_restores_inherited_cell_values()
    {
        RunDirectPathGrid("""<Column Bind="Child.Name" />""", 1, (_, grid, row) =>
        {
            var column = (DataGridTextColumn)grid.Columns[0];
            var text = (TextBlock)column.GetCellContent(row);
            grid.FontSize = 16;
            column.FontFamily = new FontFamily("Consolas");
            column.FontSize = 24;
            column.FontStyle = FontStyles.Italic;
            column.FontWeight = FontWeights.Bold;
            column.Foreground = Brushes.Crimson;
            Assert.Equal(column.FontFamily, text.FontFamily);
            Assert.Equal(24, text.FontSize);
            Assert.Equal(FontStyles.Italic, text.FontStyle);
            Assert.Equal(FontWeights.Bold, text.FontWeight);
            Assert.Same(Brushes.Crimson, text.Foreground);
            column.ClearValue(DataGridTextColumn.FontFamilyProperty);
            column.ClearValue(DataGridTextColumn.FontSizeProperty);
            column.ClearValue(DataGridTextColumn.FontStyleProperty);
            column.ClearValue(DataGridTextColumn.FontWeightProperty);
            column.ClearValue(DataGridTextColumn.ForegroundProperty);
            Assert.Same(DependencyProperty.UnsetValue, text.ReadLocalValue(TextBlock.FontFamilyProperty));
            Assert.Same(DependencyProperty.UnsetValue, text.ReadLocalValue(TextBlock.FontSizeProperty));
            Assert.Same(DependencyProperty.UnsetValue, text.ReadLocalValue(TextBlock.FontStyleProperty));
            Assert.Same(DependencyProperty.UnsetValue, text.ReadLocalValue(TextBlock.FontWeightProperty));
            Assert.Same(DependencyProperty.UnsetValue, text.ReadLocalValue(TextBlock.ForegroundProperty));
            Assert.Equal(16, text.FontSize);
        });
    }

    [Fact]
    public void Direct_DataGrid_and_TextBlock_follow_dependency_properties_on_notifying_owners()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="Label" Text="{Bind Current.Detail.Name}" />
                <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                    <Column Bind="Detail.Name" />
                    <Column Bind="Code" />
                </DataGrid>
            </StackPanel>
            """, dataType: "local:MixedVm", extraSource: """
            using System.ComponentModel;
            using System.Windows;
            namespace NativePrepareFixture;
            public sealed class Detail : DependencyObject, INotifyPropertyChanged
            {
                public static readonly DependencyProperty NameProperty =
                    DependencyProperty.Register(nameof(Name), typeof(string), typeof(Detail), new PropertyMetadata("First"));
                public string Name { get => (string)GetValue(NameProperty); set => SetValue(NameProperty, value); }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class MixedRow : INotifyPropertyChanged
            {
                public string Code => "A";
                public Detail Detail { get; } = new();
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class MixedVm : INotifyPropertyChanged
            {
                public MixedRow Current { get; } = new();
                public MixedRow[] Rows => [Current];
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.MixedVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            var label = (TextBlock)view.FindName("Label");
            using var host = new HwndSource(new HwndSourceParameters("MixedGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var native = (TextBlock)grid.Columns[0].GetCellContent(row);
            var direct = (TextBlock)grid.Columns[1].GetCellContent(row);
            Assert.True(BindingOperations.IsDataBound(label, TextBlock.TextProperty));
            Assert.True(BindingOperations.IsDataBound(native, TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(direct, TextBlock.TextProperty));
            Assert.Equal("First", native.Text);
            vm.Current.Detail.Name = "Second";
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Second", label.Text);
            Assert.Equal("Second", native.Text);
            Assert.Equal(native.Text, grid.Columns[0].OnCopyingCellClipboardContent((object)vm.Current));
        });
    }

    [Fact]
    public void Direct_DataGrid_uses_WPF_for_dotted_paths_needing_native_events_or_validation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Signal.Name" />
                <Column Bind="Validated.Name" Editable="True" />
            </DataGrid>
            """, dataType: "local:SignalVm", extraSource: """
            using System;
            using System.Collections;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class SignalChild
            {
                private string name = "Original";
                public event EventHandler? NameChanged;
                public string Name { get => name; set { name = value; NameChanged?.Invoke(this, EventArgs.Empty); } }
            }
            public sealed class ValidatedChild : INotifyPropertyChanged, INotifyDataErrorInfo
            {
                public string Name { get; set; } = "Checked";
                public event PropertyChangedEventHandler? PropertyChanged;
                public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
                public bool HasErrors => true;
                public IEnumerable GetErrors(string? propertyName) => new[] { "Needs review" };
            }
            public sealed class SignalRow : INotifyPropertyChanged
            {
                public SignalChild Signal { get; } = new();
                public ValidatedChild Validated { get; } = new();
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class SignalVm
            {
                public ObservableCollection<SignalRow> Rows { get; } = [new SignalRow()];
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.SignalVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            using var host = new HwndSource(new HwndSourceParameters("SignalGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var signal = (TextBlock)grid.Columns[0].GetCellContent(row);
            var validated = (TextBlock)grid.Columns[1].GetCellContent(row);
            Assert.True(BindingOperations.IsDataBound(signal, TextBlock.TextProperty));
            Assert.True(BindingOperations.IsDataBound(validated, TextBlock.TextProperty));
            Assert.True(Validation.GetHasError(validated));
            Assert.Equal("Original", signal.Text);
            vm.Rows[0].Signal.Name = "Changed";
            Assert.Equal("Changed", signal.Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_throwing_nested_add_accessor_clears_path_state_and_detaches_cleanly()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Customer.Name" />
            </DataGrid>
            """, dataType: "local:ThrowingAddVm", extraSource: """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class ThrowingCustomer : INotifyPropertyChanged
            {
                private string name;
                private PropertyChangedEventHandler? changed;
                public ThrowingCustomer(string name, bool throwOnAdd) { this.name = name; ThrowOnAdd = throwOnAdd; }
                public bool ThrowOnAdd { get; set; }
                public int RemoveCalls { get; private set; }
                public int Subscribers => changed?.GetInvocationList().Length ?? 0;
                public string Name { get => name; set { name = value; changed?.Invoke(this, new(nameof(Name))); } }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add
                    {
                        if (ThrowOnAdd) throw new InvalidOperationException("Add failed");
                        changed += value;
                    }
                    remove
                    {
                        RemoveCalls++;
                        changed -= value;
                    }
                }
            }
            public sealed class ThrowingOrder : INotifyPropertyChanged
            {
                private ThrowingCustomer? customer;
                private PropertyChangedEventHandler? changed;
                public ThrowingOrder(ThrowingCustomer? customer) => this.customer = customer;
                public int Subscribers => changed?.GetInvocationList().Length ?? 0;
                public ThrowingCustomer? Customer
                {
                    get => customer;
                    set { customer = value; changed?.Invoke(this, new(nameof(Customer))); }
                }
                public void RaiseCustomer() => changed?.Invoke(this, new(nameof(Customer)));
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add => changed += value;
                    remove => changed -= value;
                }
            }
            public sealed class ThrowingAddVm
            {
                public ThrowingCustomer FirstCustomer { get; } = new("Blocked", throwOnAdd: true);
                public ThrowingCustomer SecondCustomer { get; } = new("Second", throwOnAdd: true);
                public ObservableCollection<ThrowingOrder> Rows { get; }
                public ThrowingAddVm() => Rows = [new ThrowingOrder(FirstCustomer)];
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ThrowingAddVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            using var host = new HwndSource(new HwndSourceParameters("ThrowingAddGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row);
            var text = Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(row));
            Assert.False(BindingOperations.IsDataBound(text, TextBlock.TextProperty));

            dynamic order = vm.Rows[0];
            dynamic first = vm.FirstCustomer;
            dynamic second = vm.SecondCustomer;

            // Initial nested add failure must leave no stale owner or unattached link.
            Assert.Equal("", text.Text);
            Assert.Equal(1, (int)order.Subscribers);
            Assert.Equal(0, (int)first.Subscribers);
            Assert.Equal(0, (int)first.RemoveCalls);

            // Detaching after a failed add must not crash or invoke remove on the failed hop.
            text.DataContext = null;
            Assert.Equal(0, (int)order.Subscribers);
            Assert.Equal(0, (int)first.Subscribers);
            Assert.Equal(0, (int)first.RemoveCalls);

            // Reattaching and clearing the failure must subscribe because owners[0] was not left stale.
            text.DataContext = order;
            Assert.Equal("", text.Text);
            Assert.Equal(1, (int)order.Subscribers);
            Assert.Equal(0, (int)first.Subscribers);

            first.ThrowOnAdd = false;
            order.RaiseCustomer();
            Assert.Equal("Blocked", text.Text);
            Assert.Equal(1, (int)first.Subscribers);
            first.Name = "Recovered";
            Assert.Equal("Recovered", text.Text);

            // Switching to another throwing hop detaches the previous hop and clears text cleanly.
            order.Customer = second;
            Assert.Equal("", text.Text);
            Assert.Equal(0, (int)first.Subscribers);
            Assert.Equal(1, (int)first.RemoveCalls);
            Assert.Equal(0, (int)second.Subscribers);
            Assert.Equal(0, (int)second.RemoveCalls);

            first.Name = "Stale";
            Assert.Equal("", text.Text);

            text.DataContext = null;
            Assert.Equal(0, (int)order.Subscribers);
            Assert.Equal(0, (int)first.Subscribers);
            Assert.Equal(0, (int)second.Subscribers);
            Assert.Equal(0, (int)second.RemoveCalls);
        });
    }

    [Fact]
    public void Direct_DataGrid_reentrant_add_accessor_swapping_context_does_not_double_subscribe_or_leak()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Child.Name" />
            </DataGrid>
            """, dataType: "local:ReentrantAddVm", extraSource: """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class ReentrantNode : INotifyPropertyChanged
            {
                private string name;
                private PropertyChangedEventHandler? changed;
                public ReentrantNode(string name) => this.name = name;
                public Action? BeforeAdd { get; set; }
                public Action? AfterAdd { get; set; }
                public int Subscribers => changed?.GetInvocationList().Length ?? 0;
                public ReentrantNode? Child { get; set; }
                public string Name { get => name; set { name = value; changed?.Invoke(this, new(nameof(Name))); } }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add
                    {
                        BeforeAdd?.Invoke();
                        changed += value;
                        AfterAdd?.Invoke();
                    }
                    remove => changed -= value;
                }
            }
            public sealed class ReentrantAddVm
            {
                public ReentrantNode RowA { get; }
                public ReentrantNode RowB { get; }
                public ObservableCollection<ReentrantNode> Rows { get; }
                public ReentrantAddVm()
                {
                    RowA = new ReentrantNode("RowA") { Child = new ReentrantNode("ChildA") };
                    RowB = new ReentrantNode("RowB") { Child = new ReentrantNode("ChildB") };
                    Rows = [RowB];
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ReentrantAddVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            using var host = new HwndSource(new HwndSourceParameters("ReentrantAddGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row);
            var cell = Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(row));
            Assert.False(BindingOperations.IsDataBound(cell, TextBlock.TextProperty));

            dynamic rowA = vm.RowA, childA = rowA.Child;
            dynamic rowB = vm.RowB, childB = rowB.Child;
            Assert.Equal("ChildB", cell.Text);
            Assert.Equal(1, (int)rowB.Subscribers);
            Assert.Equal(1, (int)childB.Subscribers);

            // Nested hop add accessor synchronously swaps DataContext back to RowB after subscribing.
            childA.AfterAdd = (Action)(() =>
            {
                childA.AfterAdd = null;
                cell.DataContext = rowB;
            });
            cell.DataContext = rowA;
            Assert.Same((object)rowB, cell.DataContext);
            Assert.Equal("ChildB", cell.Text);
            Assert.Equal(0, (int)rowA.Subscribers);
            Assert.Equal(0, (int)childA.Subscribers);
            Assert.Equal(1, (int)rowB.Subscribers);
            Assert.Equal(1, (int)childB.Subscribers);
            childA.Name = "StaleA";
            Assert.Equal("ChildB", cell.Text);
            childB.Name = "LiveB";
            Assert.Equal("LiveB", cell.Text);

            // Nested hop add accessor swaps away and back before subscribing; must not double-subscribe.
            childA.BeforeAdd = (Action)(() =>
            {
                childA.BeforeAdd = null;
                cell.DataContext = rowB;
                cell.DataContext = rowA;
            });
            cell.DataContext = rowA;
            Assert.Same((object)rowA, cell.DataContext);
            Assert.Equal("StaleA", cell.Text);
            Assert.Equal(1, (int)rowA.Subscribers);
            Assert.Equal(1, (int)childA.Subscribers);
            Assert.Equal(0, (int)rowB.Subscribers);
            Assert.Equal(0, (int)childB.Subscribers);

            // Row add accessor swaps DataContext back to RowA right after subscribing.
            rowB.AfterAdd = (Action)(() =>
            {
                rowB.AfterAdd = null;
                cell.DataContext = rowA;
            });
            cell.DataContext = rowB;
            Assert.Same((object)rowA, cell.DataContext);
            Assert.Equal("StaleA", cell.Text);
            Assert.Equal(1, (int)rowA.Subscribers);
            Assert.Equal(1, (int)childA.Subscribers);
            Assert.Equal(0, (int)rowB.Subscribers);
            Assert.Equal(0, (int)childB.Subscribers);

            cell.DataContext = null;
            Assert.Equal(0, (int)rowA.Subscribers);
            Assert.Equal(0, (int)childA.Subscribers);
            Assert.Equal(0, (int)rowB.Subscribers);
            Assert.Equal(0, (int)childB.Subscribers);
        });
    }

    [Fact]
    public void Direct_DataGrid_worker_custom_PropertyChangedEventArgs_defers_PropertyName_and_updates_on_ui_thread()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Name" />
                <Column Bind="Child.Name" />
            </DataGrid>
            """, dataType: "local:WorkerArgsVm", extraSource: """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Threading;
            using System.Windows.Threading;
            namespace NativePrepareFixture;
            public sealed class DispatcherCheckedEventArgs : PropertyChangedEventArgs
            {
                private readonly Dispatcher dispatcher;
                public DispatcherCheckedEventArgs(Dispatcher dispatcher, string? propertyName) : base(propertyName) =>
                    this.dispatcher = dispatcher;
                public override string? PropertyName
                {
                    get
                    {
                        if (!dispatcher.CheckAccess())
                            throw new InvalidOperationException("PropertyName accessed off the UI thread.");
                        return base.PropertyName;
                    }
                }
            }
            public sealed class WorkerArgsChild : INotifyPropertyChanged
            {
                private string name = "InitialChild";
                public string Name { get => Volatile.Read(ref name); set => Volatile.Write(ref name, value); }
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Notify(PropertyChangedEventArgs args) => PropertyChanged?.Invoke(this, args);
            }
            public sealed class WorkerArgsRow : INotifyPropertyChanged
            {
                private string name = "InitialRow";
                public string Name { get => Volatile.Read(ref name); set => Volatile.Write(ref name, value); }
                public WorkerArgsChild Child { get; } = new();
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Notify(PropertyChangedEventArgs args) => PropertyChanged?.Invoke(this, args);
            }
            public sealed class WorkerArgsVm
            {
                public ObservableCollection<WorkerArgsRow> Rows { get; } = [new WorkerArgsRow()];
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.WorkerArgsVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            var dispatcher = grid.Dispatcher;
            using var host = new HwndSource(new HwndSourceParameters("WorkerArgsGridHost")
                { WindowStyle = 0, Width = 600, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row);
            var rowText = Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(row));
            var childText = Assert.IsAssignableFrom<TextBlock>(grid.Columns[1].GetCellContent(row));
            Assert.False(BindingOperations.IsDataBound(rowText, TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(childText, TextBlock.TextProperty));
            Assert.Equal("InitialRow", rowText.Text);
            Assert.Equal("InitialChild", childText.Text);

            var argsType = asm.GetType("NativePrepareFixture.DispatcherCheckedEventArgs", true)!;
            var rowArgs = (PropertyChangedEventArgs)Activator.CreateInstance(argsType, dispatcher, "Name")!;
            var childArgs = (PropertyChangedEventArgs)Activator.CreateInstance(argsType, dispatcher, "Name")!;

            Task.Run(() =>
            {
                vm.Rows[0].Name = "FromWorkerRow";
                vm.Rows[0].Notify(rowArgs);
                vm.Rows[0].Child.Name = "FromWorkerChild";
                vm.Rows[0].Child.Notify(childArgs);
            }).GetAwaiter().GetResult();

            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("FromWorkerRow", rowText.Text);
            Assert.Equal("FromWorkerChild", childText.Text);

            // UI-thread notifications with the same custom subclass still update synchronously.
            vm.Rows[0].Child.Name = "FromUiChild";
            vm.Rows[0].Child.Notify((PropertyChangedEventArgs)Activator.CreateInstance(argsType, dispatcher, "Name")!);
            Assert.Equal("FromUiChild", childText.Text);
        });
    }

    private const string ExpressionColumnModel = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public enum ExprRowState { Open, Closed }
        // A synthetic "pricing == null" is ambiguous with the record's own equality.
        public sealed record ExprPricing(string Code, ExprCustomer Partner)
        {
            public static bool operator ==(ExprPricing? pricing, string? code) => pricing?.Code == code;
            public static bool operator !=(ExprPricing? pricing, string? code) => !(pricing == code);
        }
        public sealed class ExprCustomer : INotifyPropertyChanged
        {
            private decimal discount;
            private PropertyChangedEventHandler? changed;
            public ExprCustomer(decimal discount) => this.discount = discount;
            public int Subscribers => changed?.GetInvocationList().Length ?? 0;
            public decimal Discount
            {
                get => discount;
                set { discount = value; changed?.Invoke(this, new(nameof(Discount))); }
            }
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add => changed += value;
                remove => changed -= value;
            }
        }
        public sealed class ExprOrderRow : INotifyPropertyChanged
        {
            private string firstName;
            private string lastName;
            private decimal price;
            private int quantity;
            private ExprRowState status;
            private ExprCustomer? customer;
            public event PropertyChangedEventHandler? PropertyChanged;

            public ExprOrderRow(string firstName, string lastName, decimal price, int quantity, ExprRowState status, ExprCustomer? customer)
            {
                this.firstName = firstName;
                this.lastName = lastName;
                this.price = price;
                this.quantity = quantity;
                this.status = status;
                this.customer = customer;
            }

            public string FirstName { get => Volatile.Read(ref firstName); set { Volatile.Write(ref firstName, value); Raise(nameof(FirstName)); } }
            public string LastName { get => Volatile.Read(ref lastName); set { Volatile.Write(ref lastName, value); Raise(nameof(LastName)); } }
            public decimal Price { get => price; set { price = value; Raise(nameof(Price)); } }
            public int Quantity { get => quantity; set { quantity = value; Raise(nameof(Quantity)); } }
            public ExprRowState Status { get => status; set { status = value; Raise(nameof(Status)); } }
            public ExprCustomer? Customer { get => customer; set { customer = value; Raise(nameof(Customer)); } }
            public ExprPricing? Pricing { get; } = new("base", new ExprCustomer(0.5m));

            private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
        }
        public sealed class ExprOrderVm
        {
            public ObservableCollection<ExprOrderRow> Rows { get; } =
            [
                new ExprOrderRow("Ada", "Lovelace", 125.50m, 4, ExprRowState.Open, new ExprCustomer(0.8m)),
                new ExprOrderRow("Grace", "Hopper", 50.00m, 3, ExprRowState.Closed, null)
            ];
            public ExprCustomer AlternateCustomer { get; } = new ExprCustomer(0.5m);
        }
        """;

    [Fact]
    public void Direct_DataGrid_expression_columns_evaluate_arithmetic_interpolation_conditionals_and_dotted_paths_live()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Header="Total" Bind="{= Price * Quantity}" Format="N2" />
                <Column Header="Full Name" Bind="{= $'{FirstName} {LastName}'}" />
                <Column Header="State" Bind="{= Status == ExprRowState.Closed ? 'Done' : 'Open'}" />
                <Column Header="Discounted" Bind="{= Customer.Discount * Price}" Format="N2" />
                <Column Header="BindExpr" Bind="{Bind = Price * Quantity}" Format="N2" SortMemberPath="Price" />
                <Column Header="TxBindExpr" Bind="{wx:Bind = $'{FirstName}: {Price:N2}'}" />
                <Column Bind="{= FirstName + ' ' + LastName}" />
            </DataGrid>
            """, dataType: "local:ExprOrderVm", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);

        fixture.AssertSuccess(8);
        Assert.Contains("__WXSG_DirectColumn_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        // Verify TX0241 counts all 7 expression columns + ItemsSource as 100% direct.
        var summary = Assert.Single(fixture.Result.Diagnostics,
            d => d.Id == "TX0241" && d.Message.StartsWith("Direct bindings:", StringComparison.Ordinal));
        Assert.Equal("Direct bindings: 8/8 (100%).", summary.Message);

        // Verify SortMemberPath / Header / IsReadOnly metadata in prepared XAML.
        var preparedColumns = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants()
            .Where(e => e.Name.LocalName.StartsWith("__WXSG_DirectColumn_", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(7, preparedColumns.Length);
        Assert.All(preparedColumns, c => Assert.Equal("True", (string?)c.Attribute("IsReadOnly")));
        Assert.Null(preparedColumns[0].Attribute("SortMemberPath"));
        Assert.Null(preparedColumns[1].Attribute("SortMemberPath"));
        Assert.Equal("Price", (string?)preparedColumns[4].Attribute("SortMemberPath"));
        Assert.Null(preparedColumns[6].Attribute("Header"));
        Assert.Null(preparedColumns[6].Attribute("SortMemberPath"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ExprOrderVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("DirectExprGridHost") { WindowStyle = 0, Width = 800, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row0 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var row1 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.NotNull(row0);
            Assert.NotNull(row1);

            TextBlock Cell(DataGridRow row, int index)
            {
                var tb = Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent(row));
                Assert.False(BindingOperations.IsDataBound(tb, TextBlock.TextProperty));
                Assert.Null(BindingOperations.GetBindingExpression(tb, TextBlock.TextProperty));
                Assert.Null(BindingOperations.GetMultiBindingExpression(tb, TextBlock.TextProperty));
                return tb;
            }

            var total0 = Cell(row0, 0);
            var fullName0 = Cell(row0, 1);
            var state0 = Cell(row0, 2);
            var discounted0 = Cell(row0, 3);
            var bindExpr0 = Cell(row0, 4);
            var txBindExpr0 = Cell(row0, 5);
            var concat0 = Cell(row0, 6);

            // Initial values on row 0 (Customer != null)
            Assert.Equal("502.00", total0.Text);
            Assert.Equal("Ada Lovelace", fullName0.Text);
            Assert.Equal("Open", state0.Text);
            Assert.Equal("100.40", discounted0.Text);
            Assert.Equal("502.00", bindExpr0.Text);
            Assert.Equal("Ada: 125.50", txBindExpr0.Text);
            Assert.Equal("Ada Lovelace", concat0.Text);

            // Initial values on row 1 (Customer == null must render empty without throwing)
            var discounted1 = Cell(row1, 3);
            Assert.Equal("150.00", Cell(row1, 0).Text);
            Assert.Equal("Grace Hopper", Cell(row1, 1).Text);
            Assert.Equal("Done", Cell(row1, 2).Text);
            Assert.Equal("", discounted1.Text);

            // Updating either arithmetic operand updates the cell immediately
            vm.Rows[0].Price = 200.00m;
            Assert.Equal("800.00", total0.Text);
            Assert.Equal("160.00", discounted0.Text);
            Assert.Equal("800.00", bindExpr0.Text);
            Assert.Equal("Ada: 200.00", txBindExpr0.Text);

            vm.Rows[0].Quantity = 5;
            Assert.Equal("1,000.00", total0.Text);
            Assert.Equal("1,000.00", bindExpr0.Text);

            // Updating either string interpolation property updates immediately
            vm.Rows[0].FirstName = "Augusta";
            Assert.Equal("Augusta Lovelace", fullName0.Text);
            Assert.Equal("Augusta: 200.00", txBindExpr0.Text);
            Assert.Equal("Augusta Lovelace", concat0.Text);

            vm.Rows[0].LastName = "King";
            Assert.Equal("Augusta King", fullName0.Text);
            Assert.Equal("Augusta King", concat0.Text);

            // Updating enum property updates ternary expression
            var closedEnum = Enum.Parse(asm.GetType("NativePrepareFixture.ExprRowState", true)!, "Closed");
            vm.Rows[0].Status = (dynamic)closedEnum;
            Assert.Equal("Done", state0.Text);

            // Dotted Customer.Discount updates, null transitions detach cleanly, and non-null recovery works
            dynamic originalCustomer = vm.Rows[0].Customer;
            Assert.Equal(1, (int)originalCustomer.Subscribers);
            originalCustomer.Discount = 0.75m;
            Assert.Equal("150.00", discounted0.Text);

            vm.Rows[0].Customer = null;
            Assert.Equal("", discounted0.Text);
            Assert.Equal(0, (int)originalCustomer.Subscribers);
            originalCustomer.Discount = 0.25m;
            Assert.Equal("", discounted0.Text);

            vm.Rows[0].Customer = vm.AlternateCustomer;
            Assert.Equal("100.00", discounted0.Text);
            Assert.Equal(1, (int)vm.AlternateCustomer.Subscribers);
            vm.AlternateCustomer.Discount = 0.60m;
            Assert.Equal("120.00", discounted0.Text);

            // Row 1 recovers cleanly when Customer transitions from null -> non-null
            vm.Rows[1].Customer = originalCustomer;
            Assert.Equal("12.50", discounted1.Text);
            Assert.Equal(1, (int)originalCustomer.Subscribers);

            // Language change updates both Format="N2" and culture-sensitive interpolated strings
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("1.000,00", total0.Text);
            Assert.Equal("120,00", discounted0.Text);
            Assert.Equal("Augusta: 200,00", txBindExpr0.Text);

            // Clipboard copy returns formatted expression text respecting grid Language
            Assert.Equal("1.000,00", grid.Columns[0].OnCopyingCellClipboardContent((object)vm.Rows[0]));
            Assert.Equal("120,00", grid.Columns[3].OnCopyingCellClipboardContent((object)vm.Rows[0]));
            vm.Rows[1].Customer = null;
            Assert.Equal("", grid.Columns[3].OnCopyingCellClipboardContent((object)vm.Rows[1]));

            // Worker-thread updates coalesce cleanly on expression columns
            Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                    vm.Rows[0].FirstName = "Worker-" + i;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Worker-49 King", fullName0.Text);
            Assert.Equal("Worker-49: 200,00", txBindExpr0.Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_expression_copy_honors_WPF_cell_clipboard_handlers_and_custom_bindings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="{= Price * Quantity}" Format="N2" />
                <Column Bind="{= Customer.Discount * Price}" Format="N2" />
                <Column Bind="{= Price * Quantity}" Format="N2" ClipboardContentBinding="{Binding FirstName}" />
            </DataGrid>
            """, dataType: "local:ExprOrderVm", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var modelType = asm.GetType("NativePrepareFixture.ExprOrderVm", true)!;
            dynamic vm = Activator.CreateInstance(modelType)!;
            // Populate enough separate rows for a copy without a realized cell.
            for (var i = 0; i < 64; i++)
            {
                dynamic extra = Activator.CreateInstance(modelType)!;
                vm.Rows.Add(extra.Rows[0]);
            }
            var last = (int)vm.Rows.Count - 1;
            vm.Rows[last].Price = 400m;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            using var host = new HwndSource(new HwndSourceParameters("DirectExprClipboardHost")
            {
                WindowStyle = 0, Width = 600, Height = 200
            });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            void CheckCopy(DataGridColumn column, object row, object expected)
            {
                var calls = 0;
                void Redact(object? sender, DataGridCellClipboardEventArgs args)
                {
                    calls++;
                    Assert.Same(row, args.Item);
                    Assert.Same(column, args.Column);
                    Assert.Equal(expected, args.Content);
                    args.Content = "redacted";
                }
                column.CopyingCellClipboardContent += Redact;
                Assert.Equal("redacted", column.OnCopyingCellClipboardContent(row));
                Assert.Equal(1, calls);
                column.CopyingCellClipboardContent -= Redact;
                Assert.Equal(expected, column.OnCopyingCellClipboardContent(row));
            }

            object first = vm.Rows[0];
            var total = grid.Columns[0];
            CheckCopy(total, first, "502.00");
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            CheckCopy(total, first, "502,00");
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(last));
            CheckCopy(total, (object)vm.Rows[last], "1.600,00");
            CheckCopy(grid.Columns[1], (object)vm.Rows[1], "");
            CheckCopy(grid.Columns[2], first, "Ada");
            var custom = new Binding("Quantity");
            total.ClipboardContentBinding = custom;
            Assert.Same(custom, total.ClipboardContentBinding);
            CheckCopy(total, first, 4);
            total.ClipboardContentBinding = null;
            CheckCopy(total, first, "502,00");
        });
    }

    [Fact]
    public void Direct_DataGrid_expression_columns_emit_csharp73_and_csharp9_compatible_code_without_control_instantiation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Header="Total" Bind="{= Price * Quantity}" Format="N2" />
                <Column Header="Full Name" Bind="{= $'{FirstName} {LastName}'}" />
                <Column Header="Formatted" Bind="{= $'{FirstName}: {Price:N2}'}" />
                <Column Header="State" Bind="{= Status == ExprRowState.Closed ? 'Done' : 'Open'}" />
                <Column Header="Discounted" Bind="{= Customer.Discount * Price}" Format="N2" />
                <Column Header="Partner" Bind="{= Pricing.Partner.Discount * Price}" Format="N2" />
            </DataGrid>
            """, dataType: "local:ExprOrderVm", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(7);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var references = fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference());

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var comp9 = CSharpCompilation.Create(
            "DirectExprColumns9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp9);

        // Verify the emitted __WXSG_DirectColumn_ helper class compiles cleanly under C# 7.3 (net48 compatibility) with zero warnings.
        var columnDecl = tree9.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectColumn_", StringComparison.Ordinal));
        var columnClass = "namespace NativePrepareFixture\n{\n" + columnDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var comp73 = CSharpCompilation.Create(
            "DirectExprColumns73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(columnClass, parse73)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp73);
        Assert.DoesNotContain(comp73.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Direct_DataGrid_expression_columns_diagnose_invalid_expressions_and_editable_expressions()
    {
        NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
                <Column Header="Broken" Bind="{= UnknownProp * Quantity}" Format="N2" />
            </DataGrid>
            """, dataType: "local:ExprOrderVm", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true).AssertFailure("TX0201");

        NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
                <Column Header="EditableExpr" Bind="{= Price * Quantity}" Editable="True" />
            </DataGrid>
            """, dataType: "local:ExprOrderVm", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true).AssertFailure("TX0215");
    }

    private const string FormatCacheModel = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture
        {
            public sealed class FormatCacheRow : INotifyPropertyChanged
            {
                private decimal amount;
                private int count;
                private double rate;
                private DateTime stamp;
                private DateTime? optionalStamp;
                private decimal? optionalAmount;
                public event PropertyChangedEventHandler? PropertyChanged;

                public FormatCacheRow(decimal amount, int count, double rate, DateTime stamp, DateTime? optionalStamp, decimal? optionalAmount)
                {
                    this.amount = amount;
                    this.count = count;
                    this.rate = rate;
                    this.stamp = stamp;
                    this.optionalStamp = optionalStamp;
                    this.optionalAmount = optionalAmount;
                }

                public decimal Amount { get => amount; set { amount = value; Raise(nameof(Amount)); } }
                public int Count { get => count; set { count = value; Raise(nameof(Count)); } }
                public double Rate { get => rate; set { rate = value; Raise(nameof(Rate)); } }
                public DateTime Stamp { get => stamp; set { stamp = value; Raise(nameof(Stamp)); } }
                public DateTime? OptionalStamp { get => optionalStamp; set { optionalStamp = value; Raise(nameof(OptionalStamp)); } }
                public decimal? OptionalAmount { get => optionalAmount; set { optionalAmount = value; Raise(nameof(OptionalAmount)); } }
                public uint UnsignedCode { get; set; } = 424242u;

                private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
            }
            public sealed class FormatCacheVm
            {
                public ObservableCollection<FormatCacheRow> Rows { get; } =
                [
                    new FormatCacheRow(100m, 12345, 3.5, new DateTime(2028, 2, 29), new DateTime(2028, 2, 29), 100m),
                    new FormatCacheRow(100m, 12345, 3.5, new DateTime(2028, 2, 29), null, null)
                ];
            }
        }
        """;

    [Fact]
    public void Direct_DataGrid_format_cache_reuses_strings_across_rows_alternating_updates_cultures_and_long_formats()
    {
        const string longDateFormat = "yyyy-MM-dd-yyyy-MM-dd-yyyy-MM-dd-yyyy-MM-dd-yyyy-MM-dd-yyyy-MM-dd-yyyy-MM-dd";
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Amount" Format="N2" />
                <Column Bind="Count" Format="N0" />
                <Column Bind="Rate" Format="F2" />
                <Column Bind="Stamp" Format="yyyy-MM-dd" />
                <Column Bind="Amount" Format="F65" />
                <Column Bind="Stamp" Format="{{longDateFormat}}" />
                <Column Bind="OptionalStamp" Format="yyyy-MM-dd" />
                <Column Bind="OptionalAmount" Format="N2" />
                <Column Bind="UnsignedCode" />
            </DataGrid>
            """, dataType: "local:FormatCacheVm", extraSource: FormatCacheModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(10);
        Assert.Contains("private static readonly string[] formatCache", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("FormatEntry", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("FormatCached", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("stackalloc char[64]", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FormatCacheVm", true)!)!;
            view.DataContext = vm;
            var grid = (DataGrid)view.FindName("Grid");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("DirectFormatCacheHost") { WindowStyle = 0, Width = 800, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var row0 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var row1 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.NotNull(row0);
            Assert.NotNull(row1);

            TextBlock Cell(DataGridRow row, int index)
            {
                var tb = Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent(row));
                Assert.False(BindingOperations.IsDataBound(tb, TextBlock.TextProperty));
                return tb;
            }

            var amount0 = Cell(row0, 0).Text;
            var count0 = Cell(row0, 1).Text;
            var rate0 = Cell(row0, 2).Text;
            var stamp0 = Cell(row0, 3).Text;
            var unsigned0 = Cell(row0, 8).Text;

            Assert.Equal("100.00", amount0);
            Assert.Equal("12,345", count0);
            Assert.Equal("3.50", rate0);
            Assert.Equal("2028-02-29", stamp0);
            Assert.Equal("424242", unsigned0);
            Assert.Equal("424242", Cell(row1, 8).Text);

            // Different rows with equal formatted values share the exact same string reference (zero-alloc cache hit).
            Assert.True(ReferenceEquals(amount0, Cell(row1, 0).Text));
            Assert.True(ReferenceEquals(count0, Cell(row1, 1).Text));
            Assert.True(ReferenceEquals(rate0, Cell(row1, 2).Text));
            Assert.True(ReferenceEquals(stamp0, Cell(row1, 3).Text));

            // Nullable temporal and numeric columns handle null -> non-null and reuse cached references.
            Assert.Equal("2028-02-29", Cell(row0, 6).Text);
            Assert.Equal("", Cell(row1, 6).Text);
            Assert.Equal("100.00", Cell(row0, 7).Text);
            Assert.Equal("", Cell(row1, 7).Text);
            vm.Rows[1].OptionalStamp = new DateTime(2028, 2, 29);
            vm.Rows[1].OptionalAmount = 100m;
            Assert.True(ReferenceEquals(Cell(row0, 6).Text, Cell(row1, 6).Text));
            Assert.True(ReferenceEquals(Cell(row0, 7).Text, Cell(row1, 7).Text));

            // Values longer than 64 chars gracefully fall back to ToString(format, culture) without throwing.
            var expectedLongNumber = "100." + new string('0', 65);
            var expectedLongDate = string.Join("-", Enumerable.Repeat("2028-02-29", 7));
            Assert.True(expectedLongNumber.Length > 64);
            Assert.True(expectedLongDate.Length > 64);
            Assert.Equal(expectedLongNumber, Cell(row0, 4).Text);
            Assert.Equal(expectedLongDate, Cell(row0, 5).Text);

            // Alternating updates (100m -> 200m -> 100m, etc.) return the original cached string reference.
            vm.Rows[0].Amount = 200m;
            Assert.Equal("200.00", Cell(row0, 0).Text);
            vm.Rows[0].Amount = 100m;
            Assert.True(ReferenceEquals(amount0, Cell(row0, 0).Text));

            vm.Rows[0].Count = 67890;
            Assert.Equal("67,890", Cell(row0, 1).Text);
            vm.Rows[0].Count = 12345;
            Assert.True(ReferenceEquals(count0, Cell(row0, 1).Text));

            vm.Rows[0].Rate = 9.25;
            Assert.Equal("9.25", Cell(row0, 2).Text);
            vm.Rows[0].Rate = 3.5;
            Assert.True(ReferenceEquals(rate0, Cell(row0, 2).Text));

            vm.Rows[0].Stamp = new DateTime(2029, 3, 1);
            Assert.Equal("2029-03-01", Cell(row0, 3).Text);
            vm.Rows[0].Stamp = new DateTime(2028, 2, 29);
            Assert.True(ReferenceEquals(stamp0, Cell(row0, 3).Text));

            // Switching Language (en-US -> de-DE) formats with the new culture and never returns a stale en-US cached string.
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            var amountDe0 = Cell(row0, 0).Text;
            var countDe0 = Cell(row0, 1).Text;
            var rateDe0 = Cell(row0, 2).Text;
            Assert.Equal("100,00", amountDe0);
            Assert.Equal("12.345", countDe0);
            Assert.Equal("3,50", rateDe0);
            Assert.False(ReferenceEquals(amount0, amountDe0));
            Assert.False(ReferenceEquals(count0, countDe0));
            Assert.True(ReferenceEquals(amountDe0, Cell(row1, 0).Text));
            Assert.True(ReferenceEquals(countDe0, Cell(row1, 1).Text));
            Assert.True(ReferenceEquals(rateDe0, Cell(row1, 2).Text));
            Assert.True(ReferenceEquals(stamp0, Cell(row0, 3).Text));
            Assert.Equal("100," + new string('0', 65), Cell(row0, 4).Text);

            // Switching back to en-US returns en-US formatting again.
            grid.Language = XmlLanguage.GetLanguage("en-US");
            Assert.Equal("100.00", Cell(row0, 0).Text);
            Assert.Equal("12,345", Cell(row0, 1).Text);
            Assert.Equal("3.50", Cell(row0, 2).Text);
        });
    }

    [Fact]
    public void Direct_DataGrid_format_cache_compiles_cleanly_on_csharp9_csharp73_and_net48_without_ISpanFormattable()
    {
        const string gridXaml = """
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Amount" Format="N2" />
                <Column Bind="Count" />
                <Column Bind="Rate" Format="F2" />
                <Column Bind="Stamp" Format="yyyy-MM-dd" />
                <Column Bind="OptionalStamp" Format="yyyy-MM-dd" />
                <Column Bind="OptionalAmount" Format="N2" />
                <Column Bind="UnsignedCode" />
            </DataGrid>
            """;

        // 1. Modern .NET (ISpanFormattable present): FormatCache emitted and compiles cleanly under C# 9 and C# 7.3 with 0 warnings.
        var modernFixture = NativeTestSchema.Prepare(gridXaml, dataType: "local:FormatCacheVm", extraSource: FormatCacheModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        modernFixture.AssertSuccess(8);
        Assert.Contains("private static readonly string[] formatCache", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("FormatEntry", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("FormatCached", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("stackalloc char[64]", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);

        var modernRefs = modernFixture.Compilation.References.Append(modernFixture.Compilation.ToMetadataReference());
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(modernFixture.Result.GeneratedSource, parse9);
        var comp9 = CSharpCompilation.Create(
            "DirectFormatCache9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            modernRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp9);

        var modernColumnDecl = tree9.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectColumn_", StringComparison.Ordinal));
        var modernColumnClass = "namespace NativePrepareFixture\n{\n" + modernColumnDecl.ToFullString() + "\n}\n";

        var comp9Column = CSharpCompilation.Create(
            "DirectFormatCacheCol9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(modernColumnClass, parse9)],
            modernRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp9Column);
        Assert.DoesNotContain(comp9Column.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var comp73Column = CSharpCompilation.Create(
            "DirectFormatCacheCol73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(modernColumnClass, parse73)],
            modernRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp73Column);
        Assert.DoesNotContain(comp73Column.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

        // 2. net48 simulation (ISpanFormattable & MemoryMarshal unavailable from referenced assemblies):
        // FormatCache is omitted and emitted code compiles cleanly under C# 7.3 with 0 warnings.
        var net48Source = FormatCacheModel + """

            namespace System
            {
                internal interface ISpanFormattable { }
            }
            namespace System.Runtime.InteropServices
            {
                internal static class MemoryMarshal { }
            }
            """;
        var net48Fixture = NativeTestSchema.Prepare(gridXaml, dataType: "local:FormatCacheVm", extraSource: net48Source,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        net48Fixture.AssertSuccess(8);
        Assert.DoesNotContain("FormatCached", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("FormatEntry", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ISpanFormattable", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("stackalloc", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var net48Refs = net48Fixture.Compilation.References.Append(net48Fixture.Compilation.ToMetadataReference());
        var net48Tree = CSharpSyntaxTree.ParseText(net48Fixture.Result.GeneratedSource, parse9);
        var net48ColumnDecl = net48Tree.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectColumn_", StringComparison.Ordinal));
        var net48ColumnClass = "namespace NativePrepareFixture\n{\n" + net48ColumnDecl.ToFullString() + "\n}\n";
        var net48Comp73 = CSharpCompilation.Create(
            "DirectFormatCacheNet48_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(net48ColumnClass, parse73)],
            net48Refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(net48Comp73);
        Assert.DoesNotContain(net48Comp73.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

        // 3. Non-numeric / non-temporal grids do not emit FormatCache at all.
        var stringOnlyFixture = PrepareDirectPathGrid("""<Column Bind="Name" />""", 1);
        Assert.DoesNotContain("FormatCached", stringOnlyFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("formatCache", stringOnlyFixture.Result.GeneratedSource, StringComparison.Ordinal);

        // 4. Plain unformatted integer columns (int, uint) do not emit FormatCached or formatCache.
        var plainIntFixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Count" />
                <Column Bind="UnsignedCode" />
            </DataGrid>
            """, dataType: "local:FormatCacheVm", extraSource: FormatCacheModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        plainIntFixture.AssertSuccess(3);
        Assert.DoesNotContain("FormatCached", plainIntFixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("formatCache", plainIntFixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    private const string FastCellModel = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture
        {
            public sealed class FastCellChild : INotifyPropertyChanged
            {
                private string name;
                private PropertyChangedEventHandler? changed;
                public FastCellChild(string name) => this.name = name;
                public int Subscribers => changed?.GetInvocationList().Length ?? 0;
                public string Name { get => Volatile.Read(ref name); set { Volatile.Write(ref name, value); changed?.Invoke(this, new(nameof(Name))); } }
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add => changed += value;
                    remove => changed -= value;
                }
            }
            public sealed class FastCellRow : INotifyPropertyChanged
            {
                private string name;
                private decimal price;
                private DateTime stamp;
                private FastCellChild child;
                private string editableNote;
                private string styledLabel;
                private PropertyChangedEventHandler? changed;

                public FastCellRow(string name, decimal price, DateTime stamp, FastCellChild child, string editableNote, string styledLabel)
                {
                    this.name = name;
                    this.price = price;
                    this.stamp = stamp;
                    this.child = child;
                    this.editableNote = editableNote;
                    this.styledLabel = styledLabel;
                }

                public int Subscribers => changed?.GetInvocationList().Length ?? 0;
                public string Name { get => Volatile.Read(ref name); set { Volatile.Write(ref name, value); Raise(nameof(Name)); } }
                public decimal Price { get => price; set { price = value; Raise(nameof(Price)); } }
                public DateTime Stamp { get => stamp; set { stamp = value; Raise(nameof(Stamp)); } }
                public FastCellChild Child { get => child; set { child = value; Raise(nameof(Child)); } }
                public string EditableNote { get => editableNote; set { editableNote = value; Raise(nameof(EditableNote)); } }
                public string StyledLabel { get => styledLabel; set { styledLabel = value; Raise(nameof(StyledLabel)); } }

                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add => changed += value;
                    remove => changed -= value;
                }

                private void Raise(string propertyName) => changed?.Invoke(this, new(propertyName));
            }
            public sealed class FastCellVm
            {
                public ObservableCollection<FastCellRow> Rows { get; } =
                [
                    new FastCellRow("Pump", 1234.50m, new DateTime(2028, 2, 29), new FastCellChild("North"), "Note-0", "Styled-0"),
                    new FastCellRow("Valve", 1234.50m, new DateTime(2028, 2, 29), new FastCellChild("South"), "Note-1", "Styled-1")
                ];
            }
        }
        """;

    [Fact]
    public void Direct_DataGrid_fast_cells_render_expose_automation_skip_remeasure_reuse_format_cache_detach_and_fallback()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Name" Width="140" />
                <Column Bind="Price" Format="N2" Width="100" />
                <Column Bind="Stamp" Format="yyyy-MM-dd" Width="100" />
                <Column Bind="Child.Name" Width="100" />
                <Column Bind="{= Price * 2}" Format="N2" Width="100" />
                <Column Bind="EditableNote" Editable="True" Width="100" />
                <Column Bind="StyledLabel" Width="100" />
            </DataGrid>
            """, dataType: "local:FastCellVm", extraSource: FastCellModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true,
            defines: ["TYPEDXAML_WPF_DIRECT_RENDER_CELLS"]);

        fixture.AssertSuccess(8);
        Assert.Contains("#if TYPEDXAML_WPF_DIRECT_RENDER_CELLS", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("class FastCell", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var definedFixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_DIRECT_RENDER_CELLS\n" + fixture.Result.GeneratedSource
            }
        };

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(definedFixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FastCellVm", true)!)!;
            var grid = (DataGrid)view.FindName("Grid");

            // Explicit null ElementStyle on column 0 and custom ElementStyle on column 6 before layout.
            ((DataGridTextColumn)grid.Columns[0]).ElementStyle = null;
            var styledColumn = (DataGridTextColumn)grid.Columns[6];
            var customStyle = new Style(typeof(TextBlock), styledColumn.ElementStyle);
            customStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
            styledColumn.ElementStyle = customStyle;

            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("FastCellHost") { WindowStyle = 0, Width = 840, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var row0 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var row1 = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.NotNull(row0);
            Assert.NotNull(row1);

            FrameworkElement FastCellAt(DataGridRow row, int index)
            {
                var element = grid.Columns[index].GetCellContent(row);
                Assert.NotNull(element);
                Assert.False(element is TextBlock, $"Expected FastCell (not TextBlock) for column {index}, got {element.GetType().FullName}.");
                Assert.Contains("Fast", element.GetType().Name, StringComparison.Ordinal);
                return element;
            }

            static AutomationPeer PeerOf(FrameworkElement element)
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
                Assert.NotNull(peer);
                Assert.Equal(AutomationControlType.Text, peer.GetAutomationControlType());
                return peer;
            }

            // Read-only columns without custom ElementStyle realize FastCell (not TextBlock).
            var nameCell0 = FastCellAt(row0, 0);
            var priceCell0 = FastCellAt(row0, 1);
            var stampCell0 = FastCellAt(row0, 2);
            var childCell0 = FastCellAt(row0, 3);
            var exprCell0 = FastCellAt(row0, 4);
            var priceCell1 = FastCellAt(row1, 1);
            var stampCell1 = FastCellAt(row1, 2);

            // Editable column (IsReadOnly == false) and custom ElementStyle column fall back to CellText (TextBlock).
            var editableCell0 = Assert.IsAssignableFrom<TextBlock>(grid.Columns[5].GetCellContent(row0));
            Assert.False(BindingOperations.IsDataBound(editableCell0, TextBlock.TextProperty));
            Assert.Equal("Note-0", editableCell0.Text);

            var styledCell0 = Assert.IsAssignableFrom<TextBlock>(grid.Columns[6].GetCellContent(row0));
            Assert.False(BindingOperations.IsDataBound(styledCell0, TextBlock.TextProperty));
            Assert.Equal("Styled-0", styledCell0.Text);
            Assert.Equal(FontWeights.Bold, styledCell0.FontWeight);

            // OnRender executed and produced drawings; AutomationPeer exposes live text.
            Assert.True(nameCell0.ActualWidth > 0 && nameCell0.ActualHeight > 0);
            Assert.NotNull(VisualTreeHelper.GetDrawing(nameCell0));
            Assert.NotNull(VisualTreeHelper.GetDrawing(priceCell0));

            var namePeer0 = PeerOf(nameCell0);
            var pricePeer0 = PeerOf(priceCell0);
            var stampPeer0 = PeerOf(stampCell0);
            var childPeer0 = PeerOf(childCell0);
            var exprPeer0 = PeerOf(exprCell0);
            var pricePeer1 = PeerOf(priceCell1);
            var stampPeer1 = PeerOf(stampCell1);

            Assert.Equal("Pump", namePeer0.GetName());
            Assert.Equal("1,234.50", pricePeer0.GetName());
            Assert.Equal("2028-02-29", stampPeer0.GetName());
            Assert.Equal("North", childPeer0.GetName());
            Assert.Equal("2,469.00", exprPeer0.GetName());

            // FormatCache string reuse across rows and alternating updates.
            var initialPriceText = pricePeer0.GetName();
            var initialStampText = stampPeer0.GetName();
            Assert.True(ReferenceEquals(initialPriceText, pricePeer1.GetName()));
            Assert.True(ReferenceEquals(initialStampText, stampPeer1.GetName()));

            dynamic row0Model = vm.Rows[0];
            row0Model.Price = 500.00m;
            Assert.Equal("500.00", pricePeer0.GetName());
            row0Model.Price = 1234.50m;
            Assert.True(ReferenceEquals(initialPriceText, pricePeer0.GetName()));

            // Live UI-thread updates do NOT invalidate measure (IsMeasureValid stays true).
            view.UpdateLayout();
            Assert.True(nameCell0.IsMeasureValid);
            Assert.True(priceCell0.IsMeasureValid);
            Assert.True(childCell0.IsMeasureValid);
            Assert.True(exprCell0.IsMeasureValid);

            row0Model.Name = "Updated-Longer-Pump-Name";
            Assert.Equal("Updated-Longer-Pump-Name", namePeer0.GetName());
            Assert.True(nameCell0.IsMeasureValid);

            row0Model.Price = 9876.54m;
            Assert.Equal("9,876.54", pricePeer0.GetName());
            Assert.Equal("19,753.08", exprPeer0.GetName());
            Assert.True(priceCell0.IsMeasureValid);
            Assert.True(exprCell0.IsMeasureValid);

            row0Model.Child.Name = "East";
            Assert.Equal("East", childPeer0.GetName());
            Assert.True(childCell0.IsMeasureValid);

            // Language change updates culture-sensitive formatting.
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("9.876,54", pricePeer0.GetName());
            Assert.Equal("19.753,08", exprPeer0.GetName());
            grid.Language = XmlLanguage.GetLanguage("en-US");
            Assert.Equal("9,876.54", pricePeer0.GetName());

            // Font and foreground sync on RefreshCellContent.
            var priceColumn = (DataGridTextColumn)grid.Columns[1];
            priceColumn.FontSize = 18d;
            priceColumn.Foreground = Brushes.DarkBlue;
            Assert.Equal(18d, TextElement.GetFontSize(priceCell0));
            Assert.Same(Brushes.DarkBlue, TextElement.GetForeground(priceCell0));

            // Worker-thread burst coalescing without invalidating measure.
            view.UpdateLayout();
            Assert.True(nameCell0.IsMeasureValid);
            Task.Run(() =>
            {
                for (var i = 0; i < 100; i++)
                    row0Model.Name = "Worker-" + i;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Normal);
            Assert.Equal("Worker-99", namePeer0.GetName());
            Assert.True(nameCell0.IsMeasureValid);

            // Setting a custom ElementStyle at runtime falls back from FastCell to CellText (TextBlock).
            var stampColumn = (DataGridTextColumn)grid.Columns[2];
            var runtimeStyle = new Style(typeof(TextBlock), stampColumn.ElementStyle);
            runtimeStyle.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
            stampColumn.ElementStyle = runtimeStyle;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var fallbackStamp = Assert.IsAssignableFrom<TextBlock>(stampColumn.GetCellContent(row0));
            Assert.Equal("2028-02-29", fallbackStamp.Text);
            Assert.Equal(FontStyles.Italic, fallbackStamp.FontStyle);

            // Listener detachment on DisconnectedSource and Unloaded.
            Assert.True((int)row0Model.Subscribers > 0);
            Assert.Equal(1, (int)row0Model.Child.Subscribers);

            childCell0.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal(0, (int)row0Model.Child.Subscribers);
            Assert.Equal("", childPeer0.GetName());
            childCell0.ClearValue(FrameworkElement.DataContextProperty);
            Assert.Equal(1, (int)row0Model.Child.Subscribers);
            Assert.Equal("East", childPeer0.GetName());

            host.RootVisual = null;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, (int)row0Model.Subscribers);
            Assert.Equal(0, (int)row0Model.Child.Subscribers);

            // Re-attaching visual tree resumes live updates cleanly.
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            row0Model.Name = "Reloaded";
            Assert.Equal("Reloaded", namePeer0.GetName());
        });
    }

    [Fact]
    public void Direct_DataGrid_fast_cells_compile_cleanly_on_csharp9_csharp73_and_net48_with_and_without_symbol()
    {
        const string gridXaml = """
            <DataGrid x:Name="Grid" ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Name" Width="120" />
                <Column Bind="Price" Format="N2" Width="100" />
                <Column Bind="Stamp" Format="yyyy-MM-dd" Width="100" />
                <Column Bind="Child.Name" Width="100" />
                <Column Bind="{= Price * 2}" Format="N2" Width="100" />
                <Column Bind="EditableNote" Editable="True" Width="100" />
            </DataGrid>
            """;

        static void AssertColumnCompilesZeroWarnings(string generatedSource, System.Collections.Generic.IEnumerable<MetadataReference> refs,
            LanguageVersion langVersion, params string[] defines)
        {
            var extractParse = new CSharpParseOptions(LanguageVersion.CSharp9).WithPreprocessorSymbols(defines);
            var fullTree = CSharpSyntaxTree.ParseText(generatedSource, extractParse);
            var columnDecl = fullTree.GetRoot().DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectColumn_", StringComparison.Ordinal));
            var columnSource = "namespace NativePrepareFixture\n{\n" + columnDecl.ToFullString() + "\n}\n";
            var parse = new CSharpParseOptions(langVersion).WithPreprocessorSymbols(defines);
            var comp = CSharpCompilation.Create(
                "DirectFastCell_" + langVersion + "_" + Guid.NewGuid().ToString("N"),
                [CSharpSyntaxTree.ParseText(columnSource, parse)],
                refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            NativeFixture.AssertCompiles(comp);
            Assert.DoesNotContain(comp.GetDiagnostics(TestContext.Current.CancellationToken),
                d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        }

        // 1. Modern .NET (ISpanFormattable + MemoryMarshal present): C# 9 & C# 7.3 with and without TYPEDXAML_WPF_DIRECT_RENDER_CELLS.
        var modernFixture = NativeTestSchema.Prepare(gridXaml, dataType: "local:FastCellVm", extraSource: FastCellModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true,
            defines: ["TYPEDXAML_WPF_DIRECT_RENDER_CELLS"]);
        modernFixture.AssertSuccess(7);
        Assert.DoesNotContain("new global::System.Windows.Controls", modernFixture.Result.GeneratedSource, StringComparison.Ordinal);

        var modernRefs = modernFixture.Compilation.References.Append(modernFixture.Compilation.ToMetadataReference()).ToArray();
        AssertColumnCompilesZeroWarnings(modernFixture.Result.GeneratedSource, modernRefs, LanguageVersion.CSharp9, "TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
        AssertColumnCompilesZeroWarnings(modernFixture.Result.GeneratedSource, modernRefs, LanguageVersion.CSharp7_3, "TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
        AssertColumnCompilesZeroWarnings(modernFixture.Result.GeneratedSource, modernRefs, LanguageVersion.CSharp9);
        AssertColumnCompilesZeroWarnings(modernFixture.Result.GeneratedSource, modernRefs, LanguageVersion.CSharp7_3);

        // 2. net48 simulation (without ISpanFormattable & MemoryMarshal): C# 7.3 with and without TYPEDXAML_WPF_DIRECT_RENDER_CELLS.
        var net48Source = FastCellModel + """

            namespace System
            {
                internal interface ISpanFormattable { }
            }
            namespace System.Runtime.InteropServices
            {
                internal static class MemoryMarshal { }
            }
            """;
        var net48Fixture = NativeTestSchema.Prepare(gridXaml, dataType: "local:FastCellVm", extraSource: net48Source,
            implicitProperties: true, implicitExtensions: true, directBindings: true,
            defines: ["TYPEDXAML_WPF_DIRECT_RENDER_CELLS"]);
        net48Fixture.AssertSuccess(7);
        Assert.DoesNotContain("FormatCached", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ISpanFormattable", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("stackalloc", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", net48Fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var net48Refs = net48Fixture.Compilation.References.Append(net48Fixture.Compilation.ToMetadataReference()).ToArray();
        AssertColumnCompilesZeroWarnings(net48Fixture.Result.GeneratedSource, net48Refs, LanguageVersion.CSharp7_3, "TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
        AssertColumnCompilesZeroWarnings(net48Fixture.Result.GeneratedSource, net48Refs, LanguageVersion.CSharp7_3);

        // 3. String-only grid (no NumberCell / FastNumberCell / FormatCache): C# 7.3 with TYPEDXAML_WPF_DIRECT_RENDER_CELLS.
        var stringOnlyFixture = PrepareDirectPathGrid("""<Column Bind="Name" />""", 1);
        var stringOnlyRefs = stringOnlyFixture.Compilation.References.Append(stringOnlyFixture.Compilation.ToMetadataReference()).ToArray();
        AssertColumnCompilesZeroWarnings(stringOnlyFixture.Result.GeneratedSource, stringOnlyRefs, LanguageVersion.CSharp7_3, "TYPEDXAML_WPF_DIRECT_RENDER_CELLS");
    }
}
