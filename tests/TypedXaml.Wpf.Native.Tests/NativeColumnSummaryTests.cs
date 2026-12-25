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

            public sealed class NestedCost : INotifyPropertyChanged
            {
                private decimal? fee;
                public event PropertyChangedEventHandler? PropertyChanged;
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
                public int Quantity { get => quantity; set { quantity = value; Raise(nameof(Quantity)); } }
                public decimal UnitPrice { get => unitPrice; set { unitPrice = value; Raise(nameof(UnitPrice)); } }
                public double? Rating { get => rating; set { rating = value; Raise(nameof(Rating)); } }
                public DateOnly? Due { get => due; set { due = value; Raise(nameof(Due)); } }
                public bool Returned { get => returned; set { returned = value; Raise(nameof(Returned)); } }
                public Priority Priority { get => priority; set { priority = value; Raise(nameof(Priority)); } }
                public NonComparableTag Tag { get; set; } = new NonComparableTag();
                public NestedCost? Extra { get => extra; set { extra = value; Raise(nameof(Extra)); } }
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

    private static NativeFixture Prepare(string body, bool compact = true) =>
        NativeTestSchema.Prepare(body, dataType: "local:LoansVm", extraSource: ModelSource,
            implicitProperties: compact, implicitExtensions: compact);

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
            AddLoan(asm, vm.Loans, "Mic", 5, 50m, null, new DateOnly(2026, 4, 30), "Low", null);
            PumpDispatcher(20);
            Assert.Equal("20", ReadSummary(summaryType, grid.Columns[1])); // detached while unloaded

            host.RootVisual = view;
            view.UpdateLayout();
            PumpDispatcher(30);
            Assert.Equal("25", ReadSummary(summaryType, grid.Columns[1])); // catches up on Loaded
            Assert.Equal("3", ReadSummary(summaryType, grid.Columns[0]));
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
    [InlineData("Bind='Equipment' Summary='Sum'", "numeric")]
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
            </DataGrid>
            """);
        fixture.AssertSuccess(7);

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
    public void Designer_preview_strips_summary_attribute_without_emitting_helper_references()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}">
                <Column Bind="Quantity" Summary="Sum" />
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
