using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string GridFindSource = LookupSource + """

        public sealed class FindModel : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            private string term = "", filter = "";
            public string Term { get => term; set { term = value; PropertyChanged?.Invoke(this, new(nameof(Term))); } }
            public string Filter { get => filter; set { filter = value; PropertyChanged?.Invoke(this, new(nameof(Filter))); } }
            public DepartmentList Departments { get; } = [new(1, "Finance"), new(2, "Operations")];
            public ObservableCollection<Assignment> Rows { get; private set; } =
            [
                new() { Label = "B2", DepartmentId = 1, Department = new(20, "Oslo") },
                new() { Label = "A3", DepartmentId = 2, Department = new(30, "Bergen") },
                new() { Label = "A1", DepartmentId = 1, Department = null }
            ];
            public void Replace(int count)
            {
                Rows = [];
                for (int i = 0; i < count; i++)
                    Rows.Add(new() { Label = i.ToString("D5"), DepartmentId = 2 });
                PropertyChanged?.Invoke(this, new(nameof(Rows)));
            }
        }
        """;

    private const string GridFindMarkup = """
        <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Term}" SearchMode="Find"
                  Virtualize="True" CanUserAddRows="False">
          <Column Bind="Label" Sort="Ascending" Editable="True" Searchable="True" Filter="{Bind Filter}" />
          <Column Bind="Department.Name" Searchable="True" />
          <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name" SelectedValuePath="Id" Searchable="True" />
        </DataGrid>
        """;

    private static void WithFindGrid(Action<dynamic, DataGrid, HwndSource, AdornerDecorator> test,
        Action<DataGrid, dynamic>? configure = null)
    {
        var fixture = NativeTestSchema.Prepare(GridFindMarkup, dataType: "local:FindModel",
            implicitProperties: true, implicitExtensions: true, extraSource: GridFindSource, directBindings: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FindModel", true)!)!;
            configure?.Invoke(grid, model);
            view.DataContext = model;
            var decorator = new AdornerDecorator { Child = view };
            using var host = new HwndSource(new HwndSourceParameters("Find") { WindowStyle = 0, Width = 450, Height = 150 })
                { RootVisual = decorator };
            decorator.Measure(new Size(450, 150));
            decorator.Arrange(new Rect(0, 0, 450, 150));
            DrainFind();
            test(model, grid, host, decorator);
        });
    }

    private static void DrainFind() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    // Synthesize modifier state on this test's STA. Never read or change physical keys.
    private sealed class FindKeyboard(ModifierKeys modifiers) : KeyboardDevice(InputManager.Current)
    {
        protected override KeyStates GetKeyStatesFromSystem(Key key) =>
            (key == Key.LeftShift && modifiers.HasFlag(ModifierKeys.Shift)) ||
            (key == Key.LeftCtrl && modifiers.HasFlag(ModifierKeys.Control)) ? KeyStates.Down : KeyStates.None;
    }

    private static bool SendFindKey(DataGrid grid, HwndSource host, ModifierKeys modifiers = ModifierKeys.None)
    {
        var args = new KeyEventArgs(new FindKeyboard(modifiers), host, 0, Key.F3) { RoutedEvent = Keyboard.KeyDownEvent };
        grid.RaiseEvent(args);
        DrainFind();
        return args.Handled;
    }

    private static Adorner? FindOutline(DataGrid grid, int index)
    {
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(index));
        return AdornerLayer.GetAdornerLayer(row)?.GetAdorners(row)?.SingleOrDefault(a => !a.IsHitTestVisible);
    }

    [Fact]
    public void NativeGridFind_navigates_nested_and_lookup_labels_in_the_visible_order_without_resetting_the_view()
    {
        WithFindGrid((model, grid, host, _) =>
        {
            grid.SelectedIndex = 1;
            grid.CurrentCell = new DataGridCellInfo(grid.Items[1], grid.Columns[0]);
            var selected = grid.SelectedItem;
            var current = grid.CurrentCell;
            var currency = grid.Items.CurrentItem;
            var changes = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) => changes++;
            Assert.False(SendFindKey(grid, host));
            model.Term = "  FiNanCe  ";
            DrainFind();
            Assert.Equal("Match in row 1 of 3", AutomationProperties.GetItemStatus(grid));
            var marker = Assert.IsAssignableFrom<Adorner>(FindOutline(grid, 0));
            Assert.False(marker.Focusable);
            Assert.True(SendFindKey(grid, host));
            Assert.Equal("Match in row 3 of 3", AutomationProperties.GetItemStatus(grid));
            Assert.Null(FindOutline(grid, 0));
            Assert.NotNull(FindOutline(grid, 2));
            Assert.True(SendFindKey(grid, host));
            Assert.Equal("Match in row 1 of 3", AutomationProperties.GetItemStatus(grid));
            Assert.False(SendFindKey(grid, host, ModifierKeys.Control));
            Assert.True(SendFindKey(grid, host, ModifierKeys.Shift));
            Assert.Equal("Match in row 3 of 3", AutomationProperties.GetItemStatus(grid));
            model.Term = "slO";
            DrainFind();
            Assert.Equal("Match in row 3 of 3", AutomationProperties.GetItemStatus(grid));
            Assert.Same(selected, grid.SelectedItem);
            Assert.Equal(current, grid.CurrentCell);
            Assert.Same(currency, grid.Items.CurrentItem);
            Assert.Equal(0, changes);

            model.Filter = "A";
            DrainFind();
            Assert.Equal(2, grid.Items.Count);
            Assert.Equal("No matches", AutomationProperties.GetItemStatus(grid));
            Assert.Null(FindOutline(grid, 0));
            model.Departments[1].Rename("Oslo");
            DrainFind();
            Assert.Equal("Match in row 2 of 2", AutomationProperties.GetItemStatus(grid));
            model.Departments[1].Rename("West");
            DrainFind();
            Assert.Equal("No matches", AutomationProperties.GetItemStatus(grid));
            model.Term = "  ";
            DrainFind();
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid)));
            Assert.False(SendFindKey(grid, host));
        });
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, ScrollUnit.Item)]
    [InlineData(false, ScrollUnit.Pixel)]
    [InlineData(true, ScrollUnit.Item)]
    [InlineData(true, ScrollUnit.Pixel)]
    public void NativeGridFind_reveals_the_right_occurrence_of_a_repeated_item(bool customPanel, ScrollUnit? starColumns) =>
        WithRepeatedRows(customPanel, !customPanel, starColumns, CheckLastMatch);

    [Theory]
    [InlineData(null)]
    [InlineData(ScrollUnit.Item)]
    [InlineData(ScrollUnit.Pixel)]
    public void NativeGridFind_reports_without_scrolling_an_unsafe_custom_panel(ScrollUnit? starColumns)
    {
        WithRepeatedRows(true, true, starColumns, grid =>
        {
            var first = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            var rows = Assert.IsType<VirtualizingStackPanel>(VisualTreeHelper.GetParent(first));
            Assert.Equal(0, rows.VerticalOffset);
            Assert.Null(FindOutline(grid, 0));
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(99));

            // The app can switch off column virtualization and scroll manually.
            // Find should still mark the requested occurrence when it appears.
            grid.EnableColumnVirtualization = false;
            DrainFind();
            rows.SetVerticalOffset(rows.ExtentHeight);
            DrainFind();
            CheckLastMatch(grid);
        });
    }

    private static void CheckLastMatch(DataGrid grid)
    {
        Assert.NotNull(FindOutline(grid, 99));
        var last = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(99));
        Assert.Equal("00000", Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(last)).Text);
    }

    private static void WithRepeatedRows(bool customPanel, bool virtualizeColumns, ScrollUnit? starColumns, Action<DataGrid> check)
    {
        WithFindGrid((model, grid, host, _) =>
        {
            model.Term = "00000";
            DrainFind();
            Assert.Equal("Match in row 1 of 100", AutomationProperties.GetItemStatus(grid));
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(99));
            Assert.True(grid.CellsPanelHorizontalOffset > 0);
            var panel = grid.ItemsPanel;
            Assert.True(SendFindKey(grid, host, ModifierKeys.Shift));
            Assert.Equal("Match in row 100 of 100", AutomationProperties.GetItemStatus(grid));
            Assert.Same(panel, grid.ItemsPanel);
            Assert.Equal(virtualizeColumns, grid.EnableColumnVirtualization);
            if (starColumns is { } unit)
            {
                Assert.Equal(unit, VirtualizingPanel.GetScrollUnit(grid));
                Assert.All(grid.Columns, column => Assert.True(column.Width.IsStar));
                Assert.Equal(55, grid.RowHeaderWidth);
            }
            check(grid);
        }, (grid, model) =>
        {
            // Set up before the first layout. WPF can fail on a later collection
            // reset with this custom panel even without a search in progress.
            model.Replace(1);
            var rows = (System.Collections.IList)model.Rows;
            for (var i = 1; i < 100; i++) rows.Add(rows[0]);
            if (customPanel)
                grid.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            if (!virtualizeColumns) grid.EnableColumnVirtualization = false;
            grid.RowHeaderWidth = 55;
            if (starColumns is not { } unit) return;
            VirtualizingPanel.SetScrollUnit(grid, unit);
            grid.RowHeight = 31;
            grid.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
            foreach (var column in grid.Columns) column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        });
    }

    [Fact]
    public void NativeGridFind_cancels_stale_scans_and_restores_the_marker_after_recycling_and_reload()
    {
        WithFindGrid((model, grid, host, decorator) =>
        {
            model.Replace(1600);
            model.Term = "01599";
            DrainFind();
            Assert.Equal("Match in row 1600 of 1600", AutomationProperties.GetItemStatus(grid));
            Assert.NotNull(FindOutline(grid, 1599));
            grid.ScrollIntoView(grid.Items[0]);
            DrainFind();
            Assert.Null(FindOutline(grid, 0));
            grid.ScrollIntoView(grid.Items[1599]);
            DrainFind();
            Assert.NotNull(FindOutline(grid, 1599));

            model.Term = "01589";
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                model.Replace(12);
                model.Term = "00003";
            }));
            DrainFind();
            Assert.Equal("Match in row 4 of 12", AutomationProperties.GetItemStatus(grid));
            Assert.NotNull(FindOutline(grid, 3));
            host.RootVisual = null;
            DrainFind();
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid)));
            model.Term = "00000";
            host.RootVisual = decorator;
            DrainFind();
            Assert.Equal("Match in row 1 of 12", AutomationProperties.GetItemStatus(grid));
            Assert.NotNull(FindOutline(grid, 0));
        });
    }

    [Fact]
    public void NativeGridFind_status_observer_can_clear_the_query_and_an_edit_can_remove_the_match_in_place()
    {
        WithFindGrid((model, grid, _, _) =>
        {
            var descriptor = DependencyPropertyDescriptor.FromProperty(AutomationProperties.ItemStatusProperty, typeof(DataGrid));
            void ClearTerm(object? sender, EventArgs args)
            {
                if (!string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid))) model.Term = "";
            }
            descriptor.AddValueChanged(grid, ClearTerm);
            try
            {
                model.Term = "Oslo";
                DrainFind();
                Assert.Equal("", (string)model.Term);
                Assert.Null(FindOutline(grid, 2));
                Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid)));
            }
            finally { descriptor.RemoveValueChanged(grid, ClearTerm); }

            model.Term = "B2";
            DrainFind();
            Assert.Equal("Match in row 3 of 3", AutomationProperties.GetItemStatus(grid));
            var view = (IEditableCollectionView)grid.Items;
            view.EditItem(grid.Items[2]);
            model.Rows[0].Label = "C5";
            view.CommitEdit();
            DrainFind();
            Assert.Equal("No matches", AutomationProperties.GetItemStatus(grid));
            Assert.Null(FindOutline(grid, 2));
        });
    }

    [Fact]
    public void NativeGridFind_skips_edit_transactions_and_preserves_status_bindings_and_later_app_values()
    {
        WithFindGrid((model, grid, host, _) =>
        {
            var view = (IEditableCollectionView)grid.Items;
            view.EditItem(grid.Items[0]);
            model.Term = "Bergen";
            DrainFind();
            Assert.False(SendFindKey(grid, host));
            Assert.True(view.IsEditingItem);
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid)));
            view.CommitEdit();
            DrainFind();
            Assert.Equal("Match in row 2 of 3", AutomationProperties.GetItemStatus(grid));

            grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[0]);
            Assert.True(grid.BeginEdit());
            DrainFind();
            var draft = Assert.IsAssignableFrom<TextBox>(grid.Columns[0].GetCellContent(grid.Items[0]));
            draft.SetCurrentValue(TextBox.TextProperty, "Uncommitted");
            model.Term = "Oslo";
            DrainFind();
            Assert.False(SendFindKey(grid, host));
            Assert.True(view.IsEditingItem);
            Assert.Equal("Uncommitted", draft.Text);
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            DrainFind();
            Assert.Equal("Match in row 3 of 3", AutomationProperties.GetItemStatus(grid));

            var property = AutomationProperties.ItemStatusProperty;
            var expression = grid.SetBinding(property, new Binding("Filter") { Mode = BindingMode.OneWay });
            model.Term = "finance";
            DrainFind();
            Assert.Same(expression, grid.ReadLocalValue(property));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(grid)));
            Assert.NotNull(FindOutline(grid, 0));
            model.Term = "";
            DrainFind();
            Assert.Same(expression, grid.ReadLocalValue(property));
            AutomationProperties.SetItemStatus(grid, "App status");
            model.Term = "no result";
            DrainFind();
            Assert.Equal("App status", AutomationProperties.GetItemStatus(grid));
        });
    }
}
