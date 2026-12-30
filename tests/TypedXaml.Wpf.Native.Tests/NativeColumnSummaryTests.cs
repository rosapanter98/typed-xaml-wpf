using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeColumnSummaryTests
{
    private const string ModelSource = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture
        {
            public sealed class NonComparableTag
            {
                public string Label { get; set; } = "";
            }

            public enum Priority { Low, Normal, High }

            public sealed class PlainCost
            {
                public int Fee { get; set; }
            }

            public sealed class NestedCost : INotifyPropertyChanged
            {
                private decimal? fee;
                private NestedCost? parent;
                public event PropertyChangedEventHandler? PropertyChanged;
                public int ObserverCount => PropertyChanged?.GetInvocationList().Length ?? 0;
                public NestedCost? Parent
                {
                    get => parent;
                    set { parent = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Parent))); }
                }
                public decimal? Fee
                {
                    get => fee;
                    set { fee = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Fee))); }
                }
            }

            public sealed class LoanRow : INotifyPropertyChanged
            {
                private string equipment = "";
                private int quantity;
                private decimal unitPrice;
                private double? rating;
                private DateOnly? due;
                private bool returned;
                private Priority priority;
                private NestedCost? extra;

                public event PropertyChangedEventHandler? PropertyChanged;
                private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

                public string Equipment { get => equipment; set { equipment = value; Raise(nameof(Equipment)); } }
                public int ObserverCount => PropertyChanged?.GetInvocationList().Length ?? 0;
                public Exception? NextQuantityFailure;
                public int QuantityReads;
                public int Quantity
                {
                    get
                    {
                        QuantityReads++;
                        if (NextQuantityFailure is Exception failure)
                        {
                            NextQuantityFailure = null;
                            throw failure;
                        }
                        return quantity;
                    }
                    set { quantity = value; Raise(nameof(Quantity)); }
                }
                public void Refresh(int value) { quantity = value; Raise(""); }
                public int DoubleQuantity => Quantity * 2;
                public int PriceReads;
                public decimal UnitPrice { get { PriceReads++; return unitPrice; } set { unitPrice = value; Raise(nameof(UnitPrice)); } }
                public long? Balance { get; set; }
                public ulong Units { get; set; }
                public double? Rating { get => rating; set { rating = value; Raise(nameof(Rating)); } }
                public DateOnly? Due { get => due; set { due = value; Raise(nameof(Due)); } }
                public bool Returned { get => returned; set { returned = value; Raise(nameof(Returned)); } }
                public Priority Priority { get => priority; set { priority = value; Raise(nameof(Priority)); } }
                public NonComparableTag Tag { get; set; } = new NonComparableTag();
                public NestedCost? Extra { get => extra; set { extra = value; Raise(nameof(Extra)); } }
                public void LoadExtra(NestedCost value) => extra = value;
                public PlainCost Cost { get; set; } = new PlainCost();
                public Version Edition { get; set; } = new Version(1, 0);
            }

            public sealed class LoansVm : INotifyPropertyChanged
            {
                private ObservableCollection<LoanRow>? loans = new ObservableCollection<LoanRow>();
                private ObservableCollection<LoanRow> archive = new ObservableCollection<LoanRow>();
                private string search = "";
                private Priority? priorityFilter;

                public event PropertyChangedEventHandler? PropertyChanged;
                private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

                public ObservableCollection<LoanRow>? Loans
                {
                    get => loans;
                    set { loans = value; Raise(nameof(Loans)); }
                }

                public ObservableCollection<LoanRow> Archive
                {
                    get => archive;
                    set { archive = value; Raise(nameof(Archive)); }
                }

                public string Search
                {
                    get => search;
                    set { search = value; Raise(nameof(Search)); }
                }

                public Priority? PriorityFilter
                {
                    get => priorityFilter;
                    set { priorityFilter = value; Raise(nameof(PriorityFilter)); }
                }
            }
        }
        """;

    private static NativeFixture Prepare(string body, bool compact = true, bool direct = false) =>
        NativeTestSchema.Prepare(body, dataType: "local:LoansVm", extraSource: ModelSource,
            implicitProperties: compact, implicitExtensions: compact, directBindings: direct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Expression_totals_follow_filtered_offscreen_rows_and_nested_receivers(bool direct)
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" CanUserAddRows="False" Language="en-US">
                <Column Header="Total" Bind="{= Quantity * UnitPrice}" Format="F2" Summary="Sum" />
                <Column Header="Mean" Bind="{= Extra.Fee * Quantity}" Format="F2" Summary="Average" />
                <Column Header="Low" Bind="{Bind = Extra?.Fee * Quantity}" Summary="Min" />
                <Column Header="High" Bind="{wx:Bind = Extra?.Fee * Quantity}" Summary="Max" />
                <Column Header="Rows" Bind="{= Equipment + '!'}" Summary="Count" />
                <Column Bind="Equipment" Searchable="True" />
            </DataGrid>
            """, direct: direct);
        fixture.AssertSuccess(8);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic first = AddLoan(asm, vm.Loans, "Camera", 1, 1.004m, null, null, "Low", 2m);
            for (int i = 0; i < 70; i++)
                AddLoan(asm, vm.Loans, "Tripod", 0, 0m, null, null, "Low", null);
            dynamic last = AddLoan(asm, vm.Loans, "Light", 2, 0.502m, null, null, "High", 4m);
            view.DataContext = (object)vm;
            using var host = new HwndSource(new HwndSourceParameters("ExpressionTotals") { WindowStyle = 0, Width = 700, Height = 180 })
            {
                RootVisual = view
            };
            void Totals(params string[] values)
            {
                PumpDispatcher(20);
                Assert.Equal(values, grid.Columns.Take(5).Select(c => ReadSummary(summary, c)).ToArray());
            }

            // Each cell rounds to 1.00. The total is computed before formatting.
            Totals("2.01", "5.00", "2", "8", "72");
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
            var cell = Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent(row));
            Assert.Equal(!direct, System.Windows.Data.BindingOperations.IsDataBound(cell, TextBlock.TextProperty));
            Assert.Equal("1.00", cell.Text);
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(71));

            dynamic old = last.Extra;
            System.Threading.Tasks.Task.Run(() =>
            {
                last.UnitPrice = 2.5m;
                last.Quantity = 3;
                old.Fee = 3m;
            }).GetAwaiter().GetResult();
            Totals("8.50", "5.50", "2", "9", "72");
            last.Extra = null;
            Totals("8.50", "2.00", "2", "2", "72");
            last.Extra = first.Extra;
            first.Extra.Fee = 5m;
            Totals("8.50", "10.00", "5", "15", "72");
            int reads = last.QuantityReads;
            old.Fee = 90m;
            PumpDispatcher(20);
            Assert.Equal(reads, (int)last.QuantityReads);

            vm.Search = "Camera";
            Totals("1.00", "5.00", "5", "5", "1");
            last.Quantity = 4;
            first.Extra.Fee = null;
            grid.Language = XmlLanguage.GetLanguage("de-DE");
            Totals("1,00", "", "", "", "1");
            vm.Search = "absent";
            Totals("0,00", "", "", "", "0");
            vm.Search = "";
            Totals("11,00", "", "", "", "72");
        });
    }

    [Fact]
    public void Expression_average_skips_unavailable_values_and_recovers_with_no_realized_cells()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Language="en-US">
                <Column Header="Rate" Bind="{= UnitPrice / Quantity}" Summary="Avg" Format="F2" />
                <Column Header="Fee" Bind="{= ((Extra?.Parent?.Fee ?? 2m) + (Extra?.Fee ?? 0m)) * Quantity}" Summary="Sum" />
                <Column Header="Rows" Bind="{= UnitPrice / Quantity}" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic first = AddLoan(asm, vm.Loans, "A", 2, 8m, null, null, "Low", 3m);
            dynamic second = AddLoan(asm, vm.Loans, "B", 0, 6m, null, null, "Low", null);
            view.DataContext = (object)vm;
            void Check(params string[] expected)
            {
                PumpDispatcher(20);
                Assert.Equal(expected, grid.Columns.Select(c => ReadSummary(summary, c)).ToArray());
            }
            Check("4.00", "10", "2");
            second.Quantity = 3;
            Check("3.00", "16", "2");
            var parent = Activator.CreateInstance(asm.GetType("NativePrepareFixture.NestedCost", true)!)!;
            first.Extra.Parent = (dynamic)parent;
            first.Extra.Parent.Fee = 4m;
            Check("3.00", "20", "2");
            first.Extra.Parent.Fee = 5m;
            Check("3.00", "22", "2");
            first.Extra.Parent = first.Extra;
            Check("3.00", "18", "2");
            Assert.Equal(0, (int)((dynamic)parent).ObserverCount);
            Assert.Equal(1, (int)first.Extra.ObserverCount);
            first.Quantity = second.Quantity = 0;
            Check("", "0", "2");
        });
    }

    [Fact]
    public void Live_summaries_compute_and_update_across_add_remove_search_filter_replace_and_empty()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}">
                <Column Bind="Equipment" Searchable="True" Summary="Count" />
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="UnitPrice" Format="N2" Summary="Avg" />
                <Column Bind="Rating" Format="F1" Summary="Average" />
                <Column Bind="Due" Format="yyyy-MM-dd" Summary="Min" />
                <Column Bind="Due" Header="Latest" Format="yyyy-MM-dd" Summary="Max" />
                <Column Bind="Priority" Filter="{Bind PriorityFilter}" Summary="Max" />
                <Column Bind="Extra.Fee" Format="N2" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(11);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summaryType = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            AddLoan(asm, vm.Loans, "Camera", 2, 100.00m, 4.0, new DateOnly(2026, 4, 10), "Normal", 12.50m);
            AddLoan(asm, vm.Loans, "Tripod", 3, 50.00m, null, new DateOnly(2026, 4, 2), "High", null);
            AddLoan(asm, vm.Loans, "Lens", 5, 300.00m, 5.0, new DateOnly(2026, 4, 25), "Low", 7.50m);

            view.DataContext = (object)vm;
            PumpDispatcher(30);

            // Initial values (ignoring nulls in nullable double/decimal/DateOnly and ignoring NewItemPlaceholder)
            Assert.Equal("3", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("10", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("150.00", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("4.5", ReadSummary(summaryType, grid.Columns[3]));
            Assert.Equal("2026-04-02", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("2026-04-25", ReadSummary(summaryType, grid.Columns[5]));
            Assert.Equal("High", ReadSummary(summaryType, grid.Columns[6]));
            Assert.Equal("20.00", ReadSummary(summaryType, grid.Columns[7]));

            // Add a row live
            var added = AddLoan(asm, vm.Loans, "Camera Bag", 4, 150.00m, 3.0, new DateOnly(2026, 3, 20), "Normal", 5.00m);
            PumpDispatcher(30);
            Assert.Equal("4", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("14", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("150.00", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("4.0", ReadSummary(summaryType, grid.Columns[3]));
            Assert.Equal("2026-03-20", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("2026-04-25", ReadSummary(summaryType, grid.Columns[5]));
            Assert.Equal("25.00", ReadSummary(summaryType, grid.Columns[7]));

            // Search filters down to "Camera" and "Camera Bag" (2 visible rows)
            vm.Search = "Camera";
            PumpDispatcher(30);
            Assert.Equal("2", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("6", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("125.00", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("3.5", ReadSummary(summaryType, grid.Columns[3]));
            Assert.Equal("2026-03-20", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("2026-04-10", ReadSummary(summaryType, grid.Columns[5]));
            Assert.Equal("Normal", ReadSummary(summaryType, grid.Columns[6]));
            Assert.Equal("17.50", ReadSummary(summaryType, grid.Columns[7]));

            // Search matching zero rows -> Count="0", Sum="0"/"0.00", Avg/Min/Max=""
            vm.Search = "Nonexistent";
            PumpDispatcher(30);
            Assert.Equal("0", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("0", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[3]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[5]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[6]));
            Assert.Equal("0.00", ReadSummary(summaryType, grid.Columns[7]));

            // Clear Search and apply typed column Filter
            vm.Search = "";
            var priorityType = asm.GetType("NativePrepareFixture.Priority", true)!;
            vm.PriorityFilter = (dynamic)Enum.Parse(priorityType, "High");
            PumpDispatcher(30);
            Assert.Equal("1", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("3", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("50.00", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[3])); // Tripod has null Rating
            Assert.Equal("2026-04-02", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("High", ReadSummary(summaryType, grid.Columns[6]));
            Assert.Equal("0.00", ReadSummary(summaryType, grid.Columns[7])); // Tripod has null Extra

            // Clear Filter and remove a row
            vm.PriorityFilter = null;
            vm.Loans.Remove(added);
            PumpDispatcher(30);
            Assert.Equal("3", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("10", ReadSummary(summaryType, grid.Columns[1]));

            // Replace ItemsSource with a new collection
            var listType = typeof(System.Collections.ObjectModel.ObservableCollection<>)
                .MakeGenericType(asm.GetType("NativePrepareFixture.LoanRow", true)!);
            dynamic replacement = Activator.CreateInstance(listType)!;
            AddLoan(asm, replacement, "Drone", 7, 800.00m, 4.8, new DateOnly(2026, 5, 1), "High", 40.00m);
            vm.Loans = replacement;
            PumpDispatcher(30);
            Assert.Equal("1", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("7", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("800.00", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("4.8", ReadSummary(summaryType, grid.Columns[3]));
            Assert.Equal("2026-05-01", ReadSummary(summaryType, grid.Columns[4]));
            Assert.Equal("40.00", ReadSummary(summaryType, grid.Columns[7]));

            // Replace ItemsSource with null -> empty summaries
            vm.Loans = null;
            PumpDispatcher(30);
            Assert.Equal("0", ReadSummary(summaryType, grid.Columns[0]));
            Assert.Equal("0", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[2]));
            Assert.Equal("", ReadSummary(summaryType, grid.Columns[4]));
        });
    }

    [Fact]
    public void Summaries_follow_worker_changes_shared_and_replaced_receivers_and_visible_occurrences_only()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" CanUserAddRows="False">
                <Column Bind="Equipment" Searchable="True" Summary="Count" />
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="Extra.Fee" Format="F2" Summary="Sum" />
                <Column Bind="Extra.Fee" Format="F2" Summary="Min" />
            </DataGrid>
            """);
        fixture.AssertSuccess(6);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            string Text(int i) => ReadSummary(summary, grid.Columns[i]);
            dynamic vm = CreateVm(asm);
            var camera = AddLoan(asm, vm.Loans, "Camera", 2, 0m, null, null, "Low", 3m);
            var other = AddLoan(asm, vm.Loans, "Tripod", 1, 0m, null, null, "Low", null);
            vm.Loans.Add(camera);
            dynamic shared = camera.Extra;
            other.Extra = shared;
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("5", Text(1));
            Assert.Equal("9.00", Text(2));

            System.Threading.Tasks.Task.Run(() =>
            {
                camera.Quantity = 5;
                shared.Fee = 4m;
            }).GetAwaiter().GetResult();
            PumpDispatcher(30);
            Assert.Equal("11", Text(1));
            Assert.Equal("12.00", Text(2));
            Assert.Equal("4.00", Text(3));

            dynamic replacement = Activator.CreateInstance(shared.GetType())!;
            replacement.Fee = 7m;
            camera.Extra = replacement;
            PumpDispatcher(30);
            Assert.Equal("18.00", Text(2));
            shared.Fee = 2m;
            PumpDispatcher(30);
            Assert.Equal("16.00", Text(2));
            Assert.Equal("2.00", Text(3));

            vm.Search = "Camera";
            PumpDispatcher(30);
            Assert.Equal("2", Text(0));
            Assert.Equal("14.00", Text(2));
            int previousReads = camera.QuantityReads;
            other.Quantity = 101;
            shared.Fee = 101m;
            PumpDispatcher(30);
            Assert.Equal(previousReads, (int)camera.QuantityReads);
            Assert.Equal("10", Text(1));

            vm.Loans.Remove(camera);
            PumpDispatcher(30);
            camera.Refresh(8);
            replacement.Fee = null;
            PumpDispatcher(30);
            Assert.Equal("8", Text(1));
            Assert.Equal("0.00", Text(2));
            Assert.Equal("", Text(3));
            camera.Extra = null;
            PumpDispatcher(30);
            previousReads = camera.QuantityReads;
            replacement.Fee = 22m;
            PumpDispatcher(30);
            Assert.Equal(previousReads, (int)camera.QuantityReads);
            Assert.Equal("0.00", Text(2));
        });
    }

    [Fact]
    public void Adding_moving_and_removing_columns_and_changing_language_refresh_cached_results()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" Language="de-DE" CanUserAddRows="False">
                <Column Bind="Equipment" Summary="Min" />
                <Column Bind="UnitPrice" Summary="Sum" Format="F2" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            var text = grid.Columns[0];
            var price = grid.Columns[1];
            grid.Columns.Remove(price);
            dynamic vm = CreateVm(asm);
            var first = AddLoan(asm, vm.Loans, "ä", 1, 2.5m, null, null, "Low", null);
            AddLoan(asm, vm.Loans, "z", 1, 3m, null, null, "Low", null);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("ä", ReadSummary(summary, text));
            grid.Columns.Add(price);
            PumpDispatcher(30);
            Assert.Equal("5,50", ReadSummary(summary, price));
            grid.Columns.Move(1, 0);
            grid.Language = XmlLanguage.GetLanguage("sv-SE");
            PumpDispatcher(30);
            Assert.Equal("z", ReadSummary(summary, text));
            grid.Language = XmlLanguage.GetLanguage("en-US");
            PumpDispatcher(30);
            Assert.Equal("ä", ReadSummary(summary, text));
            Assert.Equal("5.50", ReadSummary(summary, price));
            grid.Columns.Remove(price);
            first.UnitPrice = 6m;
            PumpDispatcher(30);
            Assert.Equal("5.50", ReadSummary(summary, price));
            grid.Columns.Add(price);
            PumpDispatcher(30);
            Assert.Equal("9.00", ReadSummary(summary, price));
        });
    }

    [Fact]
    public void Reinserted_rows_refresh_silent_values_and_receiver_subscriptions_before_the_next_render()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Cost.Fee" Editable="True" Summary="Sum" />
                <Column Bind="Extra.Fee" Summary="Sum" />
                <Column Bind="Quantity" Summary="Sum" Sort="Ascending" />
                <Column Bind="Priority" Filter="{Bind PriorityFilter}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(6);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            var row = AddLoan(asm, vm.Loans, "Camera", 2, 0m, null, null, "Low", 3m);
            var first = AddLoan(asm, vm.Loans, "Tripod", 1, 0m, null, null, "Low", null);
            AddLoan(asm, vm.Loans, "Lens", 3, 0m, null, null, "High", 12m);
            vm.PriorityFilter = row.Priority;
            var old = row.Extra;
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Same((object)first, grid.Items[0]);
            Assert.Equal("3", ReadSummary(summary, grid.Columns[1]));

            vm.Loans.RemoveAt(0);
            row.Cost.Fee = 7;
            dynamic current = Activator.CreateInstance(old.GetType())!;
            current.Fee = 9m;
            row.LoadExtra(current);
            vm.Loans.Insert(0, row);
            PumpDispatcher(30);
            Assert.Same((object)row, grid.Items[1]);
            Assert.Equal("7", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("9", ReadSummary(summary, grid.Columns[1]));

            int previousReads = row.QuantityReads;
            old.Fee = 40m;
            PumpDispatcher(30);
            Assert.Equal(previousReads, (int)row.QuantityReads);
            current.Fee = 11m;
            PumpDispatcher(30);
            Assert.Equal("11", ReadSummary(summary, grid.Columns[1]));

            vm.Loans.Clear();
            AddLoan(asm, vm.Loans, "Replacement", 4, 0m, null, null, "Low", 5m);
            AddLoan(asm, vm.Loans, "Hidden", 1, 0m, null, null, "High", 6m);
            PumpDispatcher(30);
            Assert.Equal("5", ReadSummary(summary, grid.Columns[1]));
            vm.PriorityFilter = null;
            PumpDispatcher(30);
            Assert.Equal("11", ReadSummary(summary, grid.Columns[1]));
        });
    }

    [Fact]
    public void Removing_an_extremum_column_releases_its_cached_value_while_other_summaries_stay_live()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Edition" Summary="Max" />
                <Column Bind="Quantity" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            var row = AddLoan(asm, vm.Loans, "Camera", 2, 0m, null, null, "Low", null);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("1.0", ReadSummary(summary, grid.Columns[0]));
            grid.Columns.RemoveAt(0);
            var retired = ReplaceVersion((object)row);
            PumpDispatcher(30);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(retired.IsAlive);
            row.Quantity = 8;
            PumpDispatcher(30);
            Assert.Equal("8", ReadSummary(summary, grid.Columns[0]));
        });

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference ReplaceVersion(dynamic row)
        {
            var retired = new WeakReference((object)row.Edition);
            row.Edition = new Version(2, 0);
            return retired;
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void Failed_summary_refresh_keeps_listening_to_rows_after_the_throwing_getter(bool retry, bool replace, bool expression)
    {
        var bind = expression ? "{= Quantity + (Extra?.Fee ?? 0m)}" : "Quantity";
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="{{bind}}" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            // Keep the grid unhosted so a cell does not read Quantity before the summary.
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            var first = AddLoan(asm, vm.Loans, "Camera", 2, 0m, null, null, "Low", null);
            var later = AddLoan(asm, vm.Loans, "Tripod", 3, 0m, null, null, "Low", 0m);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("5", ReadSummary(summary, grid.Columns[0]));

            var original = later;
            if (replace)
            {
                vm.Loans.Remove(original);
                later = AddLoan(asm, vm.Loans, "Cable", 6, 0m, null, null, "Low", null);
            }
            var failure = new InvalidOperationException("Temporary quantity failure");
            int caught = 0;
            void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs args)
            {
                if (!ReferenceEquals(args.Exception.GetBaseException(), failure)) return;
                caught++;
                args.Handled = true;
            }
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += OnUnhandled;
            try
            {
                first.NextQuantityFailure = failure;
                first.Quantity = 4;
                PumpDispatcher(30);
            }
            finally { dispatcher.UnhandledException -= OnUnhandled; }
            Assert.Equal(1, caught);

            if (replace)
            {
                Assert.Equal(0, (int)original.ObserverCount);
                Assert.Equal(0, (int)original.Extra.ObserverCount);
            }
            if (retry)
            {
                // The first read failed before the second row could be visited.
                if (expression && !replace) later.Extra.Fee = 4m;
                else later.Quantity = 7;
                PumpDispatcher(30);
                Assert.Equal("11", ReadSummary(summary, grid.Columns[0]));
            }
            grid.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.Equal(0, (int)first.ObserverCount);
            Assert.Equal(0, (int)later.ObserverCount);
            Assert.Equal(0, (int)original.Extra.ObserverCount);
        });
    }

    [Theory]
    [InlineData("append", "11")]
    [InlineData("replace row", "9")]
    [InlineData("replace receiver", "7")]
    public void Failed_update_keeps_unvisited_nested_receivers_and_drops_removed_ones(string change, string total)
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="{= Quantity + (Extra?.Fee ?? 0m)}" Summary="Sum" />
                <Column Bind="Extra.Parent.Fee" Summary="Max" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic first = AddLoan(asm, vm.Loans, "Camera", 2, 0m, null, null, "Low", null);
            dynamic later = AddLoan(asm, vm.Loans, "Tripod", 3, 0m, null, null, "Low", 0m);
            dynamic retired = AddLoan(asm, vm.Loans, "Case", 1, 0m, null, null, "Low", 1m);
            dynamic Cost() => Activator.CreateInstance(asm.GetType("NativePrepareFixture.NestedCost", true)!)!;
            later.Extra.Parent = Cost();
            later.Extra.Parent.Fee = 9m;
            dynamic previous = later.Extra.Parent;
            view.DataContext = (object)vm;
            PumpDispatcher(20);
            Assert.Equal("7", ReadSummary(summary, grid.Columns[0]));
            var failure = new InvalidOperationException("Unreadable quantity");
            var dispatcher = Dispatcher.CurrentDispatcher;
            int caught = 0;
            void Handle(object sender, DispatcherUnhandledExceptionEventArgs args)
            {
                if (!ReferenceEquals(args.Exception.GetBaseException(), failure)) return;
                args.Handled = true;
                caught++;
            }
            dispatcher.UnhandledException += Handle;
            try
            {
                if (change == "replace receiver") later.Extra.Parent = Cost();
                else
                {
                    if (change == "replace row") vm.Loans.Remove(retired);
                    AddLoan(asm, vm.Loans, "Light", 4, 0m, null, null, "Low", 0m);
                }
                first.NextQuantityFailure = failure;
                PumpDispatcher(20);
            }
            finally { dispatcher.UnhandledException -= Handle; }
            Assert.Equal(1, caught);
            if (change == "replace row") Assert.Equal(0, (int)retired.Extra.ObserverCount);
            Assert.Equal(1, (int)later.Extra.ObserverCount);
            Assert.Equal(1, (int)later.Extra.Parent.ObserverCount);
            later.Extra.Parent.Fee = 10m;
            PumpDispatcher(20);
            Assert.Equal(total, ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("10", ReadSummary(summary, grid.Columns[1]));
            if (change == "replace receiver") Assert.Equal(0, (int)previous.ObserverCount);
        });
    }

    [Fact]
    public void Isolated_changes_update_large_summaries_without_rereading_the_whole_view()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="Quantity" Summary="Avg" Format="F2" />
                <Column Bind="Quantity" Summary="Max" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            for (var i = 0; i < 500; i++)
                AddLoan(asm, vm.Loans, "Item", 1, 0m, null, null, "Low", null);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("500", ReadSummary(summary, grid.Columns[0]));
            var last = vm.Loans[499];
            int previousReads = last.QuantityReads;
            vm.Loans[0].Quantity = 501;
            PumpDispatcher(30);
            Assert.Equal("1000", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("2.00", ReadSummary(summary, grid.Columns[1]));
            Assert.Equal("501", ReadSummary(summary, grid.Columns[2]));
            Assert.Equal(previousReads, (int)last.QuantityReads);
        });
    }

    [Fact]
    public void Named_changes_refresh_only_dependent_summaries_across_duplicate_rows_and_worker_batches()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="UnitPrice" Summary="Sum" />
                <Column Bind="Quantity" Summary="Max" />
                <Column Bind="{= Quantity + Quantity}" Summary="Sum" />
                <Column Bind="Equipment" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(6);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "Camera", 1, 2m, null, null, "Low", null);
            vm.Loans.Add(loan);
            for (int i = 0; i < 62; i++)
                AddLoan(asm, vm.Loans, "Other", 0, 0m, null, null, "Low", null);
            vm.Loans.Add(loan);
            view.DataContext = (object)vm;
            void Check(params string[] expected)
            {
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(expected, grid.Columns.Select(column => ReadSummary(summary, column)));
            }
            Check("3", "6", "1", "6", "65");
            int priceReads = loan.PriceReads;
            loan.Quantity = 3;
            Check("9", "6", "3", "18", "65");
            Assert.Equal(priceReads, (int)loan.PriceReads);
            int quantityReads = loan.QuantityReads;
            loan.UnitPrice = 4m;
            Check("9", "12", "3", "18", "65");
            Assert.Equal(quantityReads, (int)loan.QuantityReads);

            // Both worker changes reach the same blocks before the dispatcher drains.
            System.Threading.Tasks.Task.WaitAll(
                System.Threading.Tasks.Task.Run(() => { loan.Quantity = 5; }),
                System.Threading.Tasks.Task.Run(() => { loan.UnitPrice = 6m; }));
            Check("15", "18", "5", "30", "65");
            priceReads = loan.PriceReads;
            loan.Refresh(7);
            Check("21", "18", "7", "42", "65");
            Assert.True((int)loan.PriceReads > priceReads);
        });
    }

    [Fact]
    public void Read_only_computed_totals_keep_refreshing_when_a_summarized_input_changes()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="DoubleQuantity" Summary="Sum" />
                <Column Bind="{= DoubleQuantity + 1}" Summary="Max" />
                <Column Bind="UnitPrice" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "Camera", 1, 4m, null, null, "Low", null);
            view.DataContext = (object)vm;
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            int priceReads = loan.PriceReads;
            loan.Quantity = 3;
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("6", ReadSummary(summary, grid.Columns[1]));
            Assert.Equal("7", ReadSummary(summary, grid.Columns[2]));
            Assert.Equal(priceReads, (int)loan.PriceReads);
        });
    }

    [Fact]
    public void Skipping_an_unrelated_summary_keeps_nested_listeners_until_its_owner_changes()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="Extra.Fee" Summary="Sum" />
                <Column Bind="{= UnitPrice * 2m}" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "Camera", 1, 4m, null, null, "Low", 10m);
            var original = loan.Extra;
            view.DataContext = (object)vm;
            void Flush() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Flush();
            int priceReads = loan.PriceReads;
            loan.Quantity = 2;
            Flush();
            Assert.Equal(priceReads, (int)loan.PriceReads);
            Assert.Equal(1, (int)original.ObserverCount);
            original.Fee = 12m;
            Flush();
            Assert.Equal("12", ReadSummary(summary, grid.Columns[1]));
            dynamic other = AddLoan(asm, vm.Archive, "Tripod", 1, 2m, null, null, "Low", 14m);
            loan.Quantity = 3;
            loan.Extra = other.Extra;
            Flush();
            Assert.Equal(0, (int)original.ObserverCount);
            Assert.Equal("3", ReadSummary(summary, grid.Columns[0]));
            other.Extra.Fee = 16m;
            Flush();
            Assert.Equal("16", ReadSummary(summary, grid.Columns[1]));
        });
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public void Wide_grids_refresh_the_last_slot_and_do_not_alias_the_first(int width)
    {
        var columns = string.Concat(Enumerable.Repeat("<Column Bind='Quantity' Summary='Sum'/>", width - 1));
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                {{columns}}
                <Column Bind="UnitPrice" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(width + 1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "Camera", 1, 2m, null, null, "Low", null);
            view.DataContext = (object)vm;
            void Flush() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Flush();
            loan.UnitPrice = 3m;
            Flush();
            Assert.Equal("3", ReadSummary(summary, grid.Columns[width - 1]));
            loan.Quantity = 4;
            Flush();
            Assert.All(grid.Columns.Take(width - 1), column => Assert.Equal("4", ReadSummary(summary, column)));
            Assert.Equal("3", ReadSummary(summary, grid.Columns[width - 1]));
        });
    }

    [Fact]
    public void Tail_batches_keep_the_unchanged_part_of_the_view_and_release_removed_receivers()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Count" />
                <Column Bind="{= Quantity * UnitPrice}" Summary="Sum" />
                <Column Bind="Quantity" Summary="Max" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            for (int i = 0; i < 160; i++)
                AddLoan(asm, vm.Loans, "A", 1, 2m, null, null, "Low", null);
            var observed = new CountingLoanView((System.Collections.IList)vm.Loans);
            grid.ItemsSource = observed;

            void Check(params string[] expected)
            {
                PumpDispatcher(20);
                Assert.Equal(expected, grid.Columns.Select(c => ReadSummary(summary, c)).ToArray());
            }
            Check("160", "320", "1");
            Assert.True(observed.Scans > 0);
            int scans = observed.Scans;
            int prefixReads = vm.Loans[0].QuantityReads;
            for (int i = 0; i < 35; i++)
                AddLoan(asm, vm.Loans, "B", 3, 1m, null, null, "Low", null);
            Check("195", "425", "3");
            Assert.Equal(scans, observed.Scans);
            Assert.Equal(prefixReads, (int)vm.Loans[0].QuantityReads);
            dynamic removed = vm.Loans[194];
            Assert.True((int)removed.ObserverCount > 0);
            for (int i = 0; i < 67; i++) vm.Loans.RemoveAt(vm.Loans.Count - 1);
            Check("128", "256", "1");
            Assert.Equal(0, (int)removed.ObserverCount);
            Assert.Equal(scans, observed.Scans);

            // A removal followed by an append can keep the count unchanged.
            vm.Loans.RemoveAt(127);
            AddLoan(asm, vm.Loans, "C", 7, 3m, null, null, "Low", null);
            Check("128", "275", "7");
            Assert.Equal(scans, observed.Scans);
            Assert.Equal(prefixReads, (int)vm.Loans[0].QuantityReads);

            // An intervening move invalidates the tail assumption for the entire batch.
            vm.Loans.Move(127, 0);
            vm.Loans.RemoveAt(127);
            Check("127", "273", "7");
            Assert.True(observed.Scans > scans);
            vm.Loans[0].Quantity = 2;
            Check("127", "258", "2");
            dynamic kept = vm.Loans[0];
            AddLoan(asm, vm.Loans, "D", 4, 5m, null, null, "Low", null);
            System.Threading.Tasks.Task.Run(() => { kept.Quantity = 10; }).GetAwaiter().GetResult();
            Check("128", "302", "10");
            vm.Loans.Clear();
            Check("0", "0", "");
        });
    }

    [Fact]
    public void Replacing_rows_at_known_positions_updates_totals_and_subscriptions_without_enumerating_the_view()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="Extra.Fee" Summary="Max" />
                <Column Bind="Quantity" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic replacements = CreateVm(asm);
            for (int i = 0; i < 160; i++)
                AddLoan(asm, vm.Loans, "A", 1, 2m, null, null, "Low", 1m);
            dynamic Make(int value) => AddLoan(asm, replacements.Loans, "B", value, 1m, null, null, "Low", (decimal)value);
            var observed = new CountingLoanView((System.Collections.IList)vm.Loans);
            grid.ItemsSource = observed;
            void Check(params string[] expected)
            {
                PumpDispatcher(20);
                Assert.Equal(expected, grid.Columns.Select(c => ReadSummary(summary, c)).ToArray());
            }
            Check("160", "1", "160");
            int scans = observed.Scans;
            int unrelated = vm.Loans[159].QuantityReads;
            dynamic retired = vm.Loans[63];
            dynamic interim = Make(10);
            dynamic current = Make(5);
            vm.Loans[63] = interim;
            vm.Loans[63] = current;
            vm.Loans[64] = Make(8);
            Check("171", "8", "160");
            Assert.Equal(scans, observed.Scans);
            Assert.Equal(unrelated, (int)vm.Loans[159].QuantityReads);
            Assert.Equal(0, (int)retired.ObserverCount);
            Assert.Equal(0, (int)retired.Extra.ObserverCount);
            Assert.Equal(0, (int)interim.ObserverCount);
            current.Extra.Fee = 12m;
            current.Quantity = 6;
            Check("172", "12", "160");

            // A pending replacement can disappear when the tail shrinks in the same batch.
            vm.Loans[159] = Make(99);
            vm.Loans.RemoveAt(159);
            vm.Loans[0] = Make(3);
            AddLoan(asm, vm.Loans, "C", 2, 1m, null, null, "Low", 2m);
            Check("175", "12", "160");
            Assert.Equal(scans, observed.Scans);

            // A row that leaves then returns must be read again, including nested receivers.
            vm.Loans[63] = Make(10);
            current.Extra.Fee = 7m;
            vm.Loans[63] = current;
            Check("175", "8", "160");
            Assert.True(observed.Scans > scans);
            vm.Loans[0] = current;
            Check("178", "8", "160");
            current.Quantity = 10;
            Check("186", "8", "160");
        });
    }

    private sealed class CountingLoanView(System.Collections.IList rows) : System.Windows.Data.ListCollectionView(rows)
    {
        internal int Scans { get; private set; }
        protected override System.Collections.IEnumerator GetEnumerator()
        {
            Scans++;
            return base.GetEnumerator();
        }
    }

    [Fact]
    public void Count_only_tail_batches_count_occurrences_without_rescanning_or_watching_rows()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Summary="Count" />
                <Column Bind="Extra.Fee" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic first = AddLoan(asm, vm.Loans, "A", 1, 2m, null, null, "Low", 3m);
            var rows = (System.Collections.IList)vm.Loans;
            for (int i = 1; i < 128; i++)
                AddLoan(asm, vm.Loans, "B", 1, 2m, null, null, "Low", null);
            var observed = new CountingLoanView(rows);
            grid.ItemsSource = observed;

            void Check(string expected)
            {
                PumpDispatcher(20);
                Assert.All(grid.Columns, column => Assert.Equal(expected, ReadSummary(summary, column)));
                Assert.Equal(0, (int)first.ObserverCount);
                Assert.Equal(0, (int)first.Extra.ObserverCount);
                Assert.Equal(0, (int)first.QuantityReads);
            }

            Check("128");
            int scans = observed.Scans;
            for (int i = 0; i < 65; i++) rows.Add((object)first);
            Check("193");
            Assert.Equal(scans, observed.Scans);
            for (int i = 0; i < 66; i++) rows.RemoveAt(rows.Count - 1);
            Check("127");
            Assert.Equal(scans, observed.Scans);
            rows.RemoveAt(rows.Count - 1);
            rows.Add((object)first);
            rows.Add((object)first);
            rows.Add((object)first);
            rows.RemoveAt(rows.Count - 1);
            Check("128");
            Assert.Equal(scans, observed.Scans);
        });
    }

    [Fact]
    public void Count_only_tracks_typed_rows_through_placeholder_filter_replacement_and_reset()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="True">
                <Column Bind="Equipment" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            object a = AddLoan(asm, vm.Loans, "A", 1, 2m, null, null, "Low", null);
            object b = AddLoan(asm, vm.Loans, "B", 2, 3m, null, null, "Low", null);
            var rows = new System.Collections.ObjectModel.ObservableCollection<object?> { a, null, b, new object() };
            var observed = new CountingLoanView(rows);
            grid.ItemsSource = observed;

            void Check(string expected)
            {
                PumpDispatcher(20);
                Assert.Same(System.Windows.Data.CollectionView.NewItemPlaceholder, grid.Items[grid.Items.Count - 1]);
                Assert.Equal(expected, ReadSummary(summary, grid.Columns[0]));
            }

            Check("2");
            rows[0] = null;
            Check("1");
            rows[3] = a;
            Check("2");
            observed.Filter = row => ReferenceEquals(row, b);
            Check("1");
            rows.Add(a);
            rows.Add(b);
            Check("2");
            observed.Filter = null;
            Check("4");
            rows.Clear();
            rows.Add(null);
            rows.Add(a);
            Check("1");
            rows.Clear();
            Check("0");
        });
    }

    [Fact]
    public void Count_only_summary_ignores_edits_until_view_membership_changes()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Quantity" Editable="True" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic first = AddLoan(asm, vm.Loans, "A", 1, 2m, null, null, "Low", null);
            AddLoan(asm, vm.Loans, "B", 2, 3m, null, null, "Low", null);
            var observed = new CountingLoanView((System.Collections.IList)vm.Loans);
            grid.ItemsSource = observed;
            using var host = new HwndSource(new HwndSourceParameters("CountOnly") { WindowStyle = 0, Width = 300, Height = 200 })
                { RootVisual = view };
            PumpDispatcher(30);
            var column = grid.Columns[0];
            Assert.Equal("2", ReadSummary(summary, column));
            grid.CurrentCell = new DataGridCellInfo((object)first, column);
            view.UpdateLayout();
            Assert.True(grid.BeginEdit());
            view.UpdateLayout();
            var editor = Assert.IsAssignableFrom<TextBox>(column.GetCellContent((object)first));
            editor.SetCurrentValue(TextBox.TextProperty, "9");
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            int scans = observed.Scans;
            PumpDispatcher(30);
            Assert.Equal(9, (int)first.Quantity);
            Assert.Equal(scans, observed.Scans);
            Assert.Equal("2", ReadSummary(summary, column));
            vm.Loans.RemoveAt(1);
            PumpDispatcher(30);
            Assert.Equal("1", ReadSummary(summary, column));
        });
    }

    [Fact]
    public void Editing_shared_non_notifying_receivers_and_replacing_the_same_row_refresh_all_occurrences()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Cost.Fee" Editable="True" Summary="Sum" />
                <Column Bind="Quantity" Summary="Sum" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            var column = grid.Columns[0];
            dynamic vm = CreateVm(asm);
            for (var i = 0; i < 130; i++)
                AddLoan(asm, vm.Loans, "Item", 1, 0m, null, null, "Low", null);
            var first = vm.Loans[0];
            first.Cost.Fee = 1;
            vm.Loans[129].Cost = first.Cost;
            view.DataContext = (object)vm;
            using var host = new HwndSource(new HwndSourceParameters("SharedCost") { WindowStyle = 0, Width = 400, Height = 220 })
                { RootVisual = view };
            view.Measure(new Size(400, 220));
            view.Arrange(new Rect(0, 0, 400, 220));
            view.UpdateLayout();
            PumpDispatcher(30);
            Assert.Equal("2", ReadSummary(summary, column));

            void Begin(string text)
            {
                grid.CurrentCell = new DataGridCellInfo((object)first, column);
                view.UpdateLayout();
                Assert.True(grid.BeginEdit());
                view.UpdateLayout();
                var editor = Assert.IsAssignableFrom<TextBox>(column.GetCellContent((object)first));
                editor.SetCurrentValue(TextBox.TextProperty, text);
            }
            Begin("5");
            first.Quantity = 3;
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            PumpDispatcher(30);
            Assert.Equal(5, (int)first.Cost.Fee);
            Assert.Equal("10", ReadSummary(summary, column));
            Assert.Equal("132", ReadSummary(summary, grid.Columns[1]));
            Begin("9");
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Cell));
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            PumpDispatcher(30);
            Assert.Equal("10", ReadSummary(summary, column));

            vm.Loans.Add(first);
            PumpDispatcher(30);
            Assert.Equal("15", ReadSummary(summary, column));
            first.Cost.Fee = 7;
            vm.Loans[0] = first;
            PumpDispatcher(30);
            Assert.Equal("21", ReadSummary(summary, column));
        });
    }

    [Fact]
    public void Decimal_averages_round_only_the_final_value_even_when_rows_move_between_blocks()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Extra.Fee" Summary="Avg" Format="N2" />
                <Column Bind="Extra.Fee" Summary="Average" Format="G29" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            foreach (var fee in new[] { 1m, 1m, 1.01m, 1.19m, 1m, 1m, 1m, 1m })
                AddLoan(asm, vm.Loans, "Item", 1, 0m, null, null, "Low", fee);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            // Eight prices total 8.20. Rounding each intermediate mean can lose a cent.
            Assert.Equal("1.03", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("1.025", ReadSummary(summary, grid.Columns[1]));

            var changed = vm.Loans[3].Extra;
            for (int i = 0; i < 70; i++)
                AddLoan(asm, vm.Loans, "No fee", 1, 0m, null, null, "Low", null);
            vm.Loans.Move(3, 77);
            PumpDispatcher(30);
            Assert.Equal("1.025", ReadSummary(summary, grid.Columns[1]));
            changed.Fee = 1.11m;
            PumpDispatcher(30);
            Assert.Equal("1.02", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("1.015", ReadSummary(summary, grid.Columns[1]));
            vm.Loans.Clear();
            PumpDispatcher(30);
            Assert.Equal("", ReadSummary(summary, grid.Columns[0]));
        });
    }

    [Fact]
    public void Integral_sums_preserve_integer_formats_without_narrowing_large_totals()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Language="en-US">
                <Column Bind="Balance" Summary="Sum" Format="D4" />
                <Column Bind="Units" Summary="Sum" Format="X4" />
                <Column Bind="Quantity" Summary="Sum" Format="X" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            var a = AddLoan(asm, vm.Loans, "A", -2, 0m, null, null, "Low", null);
            var b = AddLoan(asm, vm.Loans, "B", 1, 0m, null, null, "Low", null);
            a.Balance = 1L;
            b.Balance = 2L;
            a.Units = 15UL;
            b.Units = 1UL;
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("0003", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("0010", ReadSummary(summary, grid.Columns[1]));
            Assert.Equal("FFFFFFFF", ReadSummary(summary, grid.Columns[2]));
            var large = AddLoan(asm, vm.Loans, "Large", 1, 0m, null, null, "Low", null);
            large.Balance = long.MaxValue;
            PumpDispatcher(30);
            Assert.Equal("9223372036854775810", ReadSummary(summary, grid.Columns[0]));
            vm.Loans.Clear();
            PumpDispatcher(30);
            Assert.Equal("0000", ReadSummary(summary, grid.Columns[0]));
        });
    }

    [Fact]
    public void Averages_do_not_overflow_for_opposite_extremes_and_overflowing_sums_recover()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="UnitPrice" Summary="Avg" Format="F2" />
                <Column Bind="Rating" Summary="Avg" Format="F2" />
                <Column Bind="UnitPrice" Summary="Sum" Format="F2" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            AddLoan(asm, vm.Loans, "A", 1, decimal.MaxValue, double.MaxValue, null, "Low", null);
            var second = AddLoan(asm, vm.Loans, "B", 1, decimal.MinValue, double.MinValue, null, "Low", null);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            Assert.Equal("0.00", ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("0.00", ReadSummary(summary, grid.Columns[1]));
            second.UnitPrice = decimal.MaxValue;
            PumpDispatcher(30);
            Assert.Equal(decimal.MaxValue.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                ReadSummary(summary, grid.Columns[0]));
            Assert.Equal("", ReadSummary(summary, grid.Columns[2]));
            second.UnitPrice = decimal.MinValue;
            PumpDispatcher(30);
            Assert.Equal("0.00", ReadSummary(summary, grid.Columns[2]));

            // The last two prices overflow in isolation but the in-order sum is representable.
            vm.Loans.Clear();
            AddLoan(asm, vm.Loans, "Credit", 1, decimal.MinValue, null, null, "Low", null);
            for (int i = 1; i < 64; i++)
                AddLoan(asm, vm.Loans, "Free", 1, 0m, null, null, "Low", null);
            AddLoan(asm, vm.Loans, "A", 1, decimal.MaxValue, null, null, "Low", null);
            AddLoan(asm, vm.Loans, "B", 1, decimal.MaxValue, null, null, "Low", null);
            PumpDispatcher(30);
            Assert.Equal(decimal.MaxValue.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                ReadSummary(summary, grid.Columns[2]));
        });
    }

    [Fact]
    public void Header_template_renders_header_above_live_summary_and_updates_on_cell_edit_and_reload()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                <Column Bind="Equipment" Header="Item" Summary="count" />
                <Column Bind="Quantity" Editable="True" Summary="sum" />
                <Column Bind="Due" Format="yyyy-MM-dd" Summary="COUNT" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var summaryType = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            var first = AddLoan(asm, vm.Loans, "Camera", 4, 100m, null, new DateOnly(2026, 4, 10), "Normal", null);
            AddLoan(asm, vm.Loans, "Lens", 6, 200m, null, new DateOnly(2026, 4, 20), "High", null);
            view.DataContext = (object)vm;

            using var host = new HwndSource(new HwndSourceParameters("SummaryHeader") { WindowStyle = 0, Width = 500, Height = 220 })
                { RootVisual = view };
            view.Measure(new Size(500, 220));
            view.Arrange(new Rect(0, 0, 500, 220));
            view.UpdateLayout();
            PumpDispatcher(30);

            var headers = FindVisualDescendants<DataGridColumnHeader>(grid)
                .Where(h => h.Column is not null)
                .OrderBy(h => h.Column.DisplayIndex)
                .ToArray();
            Assert.Equal(3, headers.Length);

            var itemBlocks = FindVisualDescendants<TextBlock>(headers[0]).ToArray();
            Assert.Equal(2, itemBlocks.Length);
            Assert.Equal("Item", itemBlocks[0].Text);
            Assert.Equal("2", itemBlocks[1].Text);
            Assert.Equal(0.72, itemBlocks[1].Opacity, 2);
            Assert.Equal("2", AutomationProperties.GetName(itemBlocks[1]));

            var qtyBlocks = FindVisualDescendants<TextBlock>(headers[1]).ToArray();
            Assert.Equal("Quantity", qtyBlocks[0].Text);
            Assert.Equal("10", qtyBlocks[1].Text);

            // Count on a formatted date column must format as a plain integer, not yyyy-MM-dd
            var dueBlocks = FindVisualDescendants<TextBlock>(headers[2]).ToArray();
            Assert.Equal("2", dueBlocks[1].Text);

            // Commit a cell edit and verify summary updates live
            grid.CurrentCell = new DataGridCellInfo((object)first, grid.Columns[1]);
            view.UpdateLayout();
            Assert.True(grid.BeginEdit());
            view.UpdateLayout();
            var editor = Assert.IsAssignableFrom<TextBox>(grid.Columns[1].GetCellContent((object)first));
            editor.SetCurrentValue(TextBox.TextProperty, "14");
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Cell, true));
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(14, (int)first.Quantity);
            PumpDispatcher(30);
            Assert.Equal("20", ReadSummary(summaryType, grid.Columns[1]));
            Assert.Equal("20", qtyBlocks[1].Text);

            // Unload, mutate while detached, and reload to verify detach/re-attach lifecycle
            host.RootVisual = null;
            PumpDispatcher(20);
            first.Quantity = 15;
            AddLoan(asm, vm.Loans, "Mic", 5, 50m, null, new DateOnly(2026, 4, 30), "Low", null);
            PumpDispatcher(20);
            Assert.Equal("20", ReadSummary(summaryType, grid.Columns[1])); // detached while unloaded

            host.RootVisual = view;
            view.UpdateLayout();
            PumpDispatcher(30);
            Assert.Equal("26", ReadSummary(summaryType, grid.Columns[1])); // catches up on Loaded
            Assert.Equal("3", ReadSummary(summaryType, grid.Columns[0]));
            first.Quantity = 13;
            PumpDispatcher(30);
            Assert.Equal("24", ReadSummary(summaryType, grid.Columns[1]));
        });
    }

    [Fact]
    public void Multiple_grids_in_one_view_maintain_independent_column_summaries()
    {
        var fixture = Prepare("""
            <StackPanel>
                <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                    <Column Bind="Quantity" Summary="Sum" />
                </DataGrid>
                <DataGrid ItemsSource="{Bind Archive}" CanUserAddRows="False">
                    <Column Bind="Quantity" Summary="Sum" />
                </DataGrid>
            </StackPanel>
            """);
        fixture.AssertSuccess(4);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var panel = Assert.IsType<StackPanel>(view.Content);
            var grid1 = Assert.IsType<DataGrid>(panel.Children[0]);
            var grid2 = Assert.IsType<DataGrid>(panel.Children[1]);
            var summaryType = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            AddLoan(asm, vm.Loans, "A", 10, 1m, null, null, "Low", null);
            AddLoan(asm, vm.Archive, "B", 99, 1m, null, null, "Low", null);

            view.DataContext = (object)vm;
            PumpDispatcher(30);

            Assert.Equal("10", ReadSummary(summaryType, grid1.Columns[0]));
            Assert.Equal("99", ReadSummary(summaryType, grid2.Columns[0]));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Transferred_summary_follows_a_grid_without_declared_summaries_and_releases_its_rows(bool clear)
    {
        var fixture = Prepare("""
            <StackPanel>
                <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Height="120">
                    <Column Bind="Quantity" Summary="Sum" />
                </DataGrid>
                <DataGrid ItemsSource="{Bind Archive}" CanUserAddRows="False" Height="120">
                    <Column Bind="Equipment" />
                </DataGrid>
            </StackPanel>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var panel = Assert.IsType<StackPanel>(view.Content);
            var loans = Assert.IsType<DataGrid>(panel.Children[0]);
            var archive = Assert.IsType<DataGrid>(panel.Children[1]);
            var quantity = loans.Columns[0];
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "A", 42, 1m, null, null, "Low", null);
            // An offscreen row has no cell bindings to obscure the summary subscription.
            for (int i = 0; i < 80; i++)
                AddLoan(asm, vm.Archive, "B", 0, 1m, null, null, "Low", null);
            dynamic archived = AddLoan(asm, vm.Archive, "C", 9, 1m, null, null, "Low", null);
            view.DataContext = (object)vm;
            using var host = new HwndSource(new HwndSourceParameters("Transfer") { WindowStyle = 0, Width = 500, Height = 300 })
                { RootVisual = view };

            void Check(DataGrid owner, string expected)
            {
                view.UpdateLayout();
                PumpDispatcher(30);
                Assert.Equal(expected, ReadSummary(summary, quantity));
                var header = Assert.Single(FindVisualDescendants<DataGridColumnHeader>(owner), h => h.Column == quantity);
                var total = Assert.Single(FindVisualDescendants<TextBlock>(header), text => text.Text == expected);
                Assert.Equal(expected, AutomationProperties.GetName(total));
            }

            Check(loans, "42");
            Assert.Null(archive.ItemContainerGenerator.ContainerFromIndex(80));
            Assert.Equal(0, (int)archived.ObserverCount);
            loans.Columns.Remove(quantity);
            archive.Columns.Add(quantity);
            loan.Quantity = 80;
            Check(archive, "9");
            Assert.Equal(1, (int)archived.ObserverCount);
            archived.Quantity = 11;
            Check(archive, "11");

            host.RootVisual = null;
            PumpDispatcher(20);
            Assert.Equal(0, (int)archived.ObserverCount);
            archived.Quantity = 13;
            host.RootVisual = view;
            Check(archive, "13");

            if (clear) archive.Columns.Clear();
            else archive.Columns.Remove(quantity);
            loans.Columns.Add(quantity);
            archived.Quantity = 29;
            Check(loans, "80");
            Assert.Equal(0, (int)archived.ObserverCount);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removed_and_other_grids_calculations_do_not_refresh_unrelated_summaries(bool remove)
    {
        var fixture = Prepare("""
            <StackPanel>
                <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
                    <Column Bind="Quantity" Summary="Sum" />
                </DataGrid>
                <DataGrid ItemsSource="{Bind Archive}" CanUserAddRows="False">
                    <Column Bind="{= UnitPrice * 2m}" Summary="Sum" />
                </DataGrid>
            </StackPanel>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var panel = Assert.IsType<StackPanel>(view.Content);
            var loans = Assert.IsType<DataGrid>(panel.Children[0]);
            var archive = Assert.IsType<DataGrid>(panel.Children[1]);
            var summary = FindSummaryHelperType(asm);
            dynamic vm = CreateVm(asm);
            dynamic loan = AddLoan(asm, vm.Loans, "A", 10, 1m, null, null, "Low", null);
            AddLoan(asm, vm.Archive, "B", 20, 2m, null, null, "Low", null);
            view.DataContext = (object)vm;
            PumpDispatcher(30);
            var price = archive.Columns[0];
            Assert.Equal("4", ReadSummary(summary, price));
            if (remove)
            {
                archive.Columns.Remove(price);
                loans.Columns.Add(price);
                PumpDispatcher(30);
                Assert.Equal("2", ReadSummary(summary, price));
                loans.Columns.Remove(price);
                PumpDispatcher(30);
            }
            int reads = loan.QuantityReads;
            System.Threading.Tasks.Task.Run(() => { loan.UnitPrice = 3m; }).GetAwaiter().GetResult();
            PumpDispatcher(30);
            Assert.Equal(reads, (int)loan.QuantityReads);
            Assert.Equal("10", ReadSummary(summary, loans.Columns[0]));
            if (!remove) archive.Columns.Remove(price);
            loans.Columns.Add(price);
            PumpDispatcher(30);
            Assert.Equal("6", ReadSummary(summary, price));
            loan.UnitPrice = 4m;
            PumpDispatcher(30);
            Assert.Equal("8", ReadSummary(summary, price));
        });
    }

    [Theory]
    [InlineData("Bind='Equipment' Summary='Sum'", "numeric")]
    [InlineData("Bind='{= Quantity > 0}' Summary='Sum'", "numeric expression")]
    [InlineData("Bind='{= Equipment + Equipment}' Summary='Max'", "numeric expression")]
    [InlineData("Bind='{= Extra.Fee.Value * Quantity}' Summary='Avg'", "numeric expression")]
    [InlineData("Bind='{= (decimal)(Extra?.Fee) * Quantity}' Summary='Avg'", "numeric expression")]
    [InlineData("Bind='{= (int)Balance + Quantity}' Summary='Sum'", "numeric expression")]
    [InlineData("Bind='Due' Summary='Avg'", "numeric")]
    [InlineData("Bind='Due' Summary='Average'", "numeric")]
    [InlineData("Bind='Returned' Summary='Sum'", "numeric")]
    [InlineData("Bind='Priority' Summary='Sum'", "numeric")]
    [InlineData("Bind='Tag' Summary='Min'", "comparable")]
    [InlineData("Bind='Tag' Summary='Max'", "comparable")]
    [InlineData("Bind='Quantity' Summary='Median'", "Sum, Count, Avg, Average, Min, or Max")]
    [InlineData("Bind='Quantity' Summary=''", "Sum, Count, Avg, Average, Min, or Max")]
    [InlineData("Bind='Quantity' Summary='{Bind Search}'", "Sum, Count, Avg, Average, Min, or Max")]
    [InlineData("Bind='Quantity' Summary='Sum' HeaderTemplate='{StaticResource CustomHeader}'", "HeaderTemplate")]
    public void Invalid_column_summary_configurations_report_TX0218(string attributes, string expectedFragment)
    {
        var fixture = Prepare($"<DataGrid ItemsSource='{{Bind Loans}}'><Column {attributes}/></DataGrid>");
        fixture.AssertFailure("TX0218");
        var error = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.IsError);
        Assert.Contains(expectedFragment, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_combined_with_property_element_header_template_reports_TX0218()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}">
                <Column Bind="Quantity" Summary="Sum">
                    <Column.HeaderTemplate>
                        <DataTemplate>
                            <TextBlock Text="{Binding}" />
                        </DataTemplate>
                    </Column.HeaderTemplate>
                </Column>
            </DataGrid>
            """);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics,
            d => d.Id == "TX0218" && d.Message.Contains("HeaderTemplate", StringComparison.Ordinal));
    }

    [Fact]
    public void Summary_emits_csharp73_and_csharp9_compatible_code_without_control_instantiation()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}">
                <Column Bind="Equipment" Searchable="True" Summary="Count" />
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="UnitPrice" Format="N2" Summary="Avg" />
                <Column Bind="Rating" Format="F1" Summary="Min" />
                <Column Bind="Due" Format="yyyy-MM-dd" Summary="Max" />
                <Column Bind="{= Extra?.Fee * Quantity}" Format="F2" Summary="Avg" />
            </DataGrid>
            """);
        fixture.AssertSuccess(8);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Summary9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        // Verify the emitted __WXSG_Summary_ helper class itself compiles under C# 7.3 (net48 compatibility).
        var summaryDecl = tree9.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_Summary_", StringComparison.Ordinal));
        var summaryClass = "namespace NativePrepareFixture\n{\n" + summaryDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Summary73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(summaryClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    [Fact]
    public void Expression_summary_suggestions_follow_numeric_type_and_project_version()
    {
        string[] Suggestions(string expression, bool supportsGrid37)
        {
            var fixture = Prepare($$"""
                <DataGrid ItemsSource="{Bind Loans}"><Column Bind="{= {{expression}}}" Summary="" /></DataGrid>
                """);
            var caret = fixture.Input.Text.IndexOf("Summary=\"\"", StringComparison.Ordinal) + 9;
            var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
                caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false,
                implicitExtensions: true, supportsGrid35: true, supportsGrid37: supportsGrid37);
            return completion?.Members.OrderBy(value => value, StringComparer.Ordinal).ToArray() ?? [];
        }
        Assert.Equal(["Average", "Avg", "Count", "Max", "Min", "Sum"], Suggestions("Quantity * UnitPrice", true));
        Assert.Equal(["Average", "Avg", "Count", "Max", "Min", "Sum"], Suggestions("(decimal?)Balance * (decimal)Quantity", true));
        Assert.Equal(["Count"], Suggestions("(decimal)Balance * Quantity", true));
        Assert.Equal(["Count"], Suggestions("Equipment + Equipment", true));
        Assert.Empty(Suggestions("Quantity * UnitPrice", false));
    }

    [Fact]
    public void Designer_preview_strips_summary_attribute_without_emitting_helper_references()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}">
                <Column Bind="Quantity" Summary="Sum" />
                <Column Bind="{= UnitPrice * Quantity}" Summary="Avg" />
            </DataGrid>
            """);
        var gridLine = fixture.Input.Text.Split('\n')
            .Select((line, index) => (line, index))
            .First(item => item.line.Contains("<DataGrid", StringComparison.Ordinal)).index + 1;
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true)
        {
            CompactPreviewLine = gridLine
        };
        var preview = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(preview.Success, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.DoesNotContain("Summary=", preview.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_Summary_", preview.PreparedXaml, StringComparison.Ordinal);
        Assert.Empty(preview.GeneratedSource);
    }

    private static Type FindSummaryHelperType(Assembly asm) =>
        asm.GetTypes().Single(t => t.Name.StartsWith("__WXSG_Summary_", StringComparison.Ordinal));

    private static string ReadSummary(Type summaryType, DataGridColumn column) =>
        (string)summaryType.GetMethod("GetText", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [column])!;

    private static dynamic CreateVm(Assembly asm) =>
        Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoansVm", true)!)!;

    private static dynamic AddLoan(Assembly asm, dynamic list, string equipment, int quantity, decimal unitPrice,
        double? rating, DateOnly? due, string priorityName, decimal? fee)
    {
        dynamic row = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanRow", true)!)!;
        row.Equipment = equipment;
        row.Quantity = quantity;
        row.UnitPrice = unitPrice;
        row.Rating = rating;
        row.Due = due;
        var priorityType = asm.GetType("NativePrepareFixture.Priority", true)!;
        row.Priority = (dynamic)Enum.Parse(priorityType, priorityName);
        if (fee.HasValue)
        {
            dynamic extra = Activator.CreateInstance(asm.GetType("NativePrepareFixture.NestedCost", true)!)!;
            extra.Fee = fee;
            row.Extra = extra;
        }
        list.Add(row);
        return row;
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualDescendants<T>(child))
                yield return nested;
        }
    }

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(fixture.Result.PreparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader));
    }

    private static void PumpDispatcher(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
