using System;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativePagingTests
{
    private const string ControlsName = "TypedXaml.Wpf.Controls";
    private const string ControlsSource = """
        #nullable enable
        using System;
        using System.ComponentModel;
        using System.Collections.Generic;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Data;
        namespace TypedXaml.Wpf.Controls;
        public sealed class PagedRow<T> : INotifyPropertyChanged where T : class
        {
            public int Index => 0;
            public T? Value => null;
            public bool IsLoading => false;
            public Exception? Error => null;
            public event PropertyChangedEventHandler? PropertyChanged;
        }
        public sealed class PagedRows<T,TKey> : CollectionView, IReadOnlyList<PagedRow<T>> where T : class where TKey : notnull
        {
            public PagedRows() : base(Array.Empty<object>()) { }
            public PagedRow<T> this[int index] => throw new NotImplementedException();
            IEnumerator<PagedRow<T>> IEnumerable<PagedRow<T>>.GetEnumerator() => throw new NotImplementedException();
        }
        public static class Paging
        {
            public static readonly DependencyProperty EnabledProperty =
                DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(Paging));
            public static readonly DependencyProperty SearchProperty =
                DependencyProperty.RegisterAttached("Search", typeof(string), typeof(Paging));
            public static readonly DependencyProperty FindProperty =
                DependencyProperty.RegisterAttached("Find", typeof(string), typeof(Paging));
            public static bool GetEnabled(DataGrid grid) => (bool)grid.GetValue(EnabledProperty);
            public static void SetEnabled(DataGrid grid, bool value) => grid.SetValue(EnabledProperty, value);
            public static string GetSearch(DataGrid grid) => (string)grid.GetValue(SearchProperty);
            public static void SetSearch(DataGrid grid, string value) => grid.SetValue(SearchProperty, value);
            public static string GetFind(DataGrid grid) => (string)grid.GetValue(FindProperty);
            public static void SetFind(DataGrid grid, string value) => grid.SetValue(FindProperty, value);
        }
        """;

    private const string Models = """
        using TypedXaml.Wpf.Controls;
        using System.Collections.Generic;
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class Loan : INotifyPropertyChanged
        {
            public string Name { get; set; } = "";
            public event PropertyChangedEventHandler? PropertyChanged;
        }
        public sealed class Catalog : INotifyPropertyChanged
        {
            public PagedRows<Loan,int> Loans { get; } = null!;
            public List<PagedRow<Loan>> Snapshot { get; } = new();
            public Loan[] Local { get; } = [];
            public IReadOnlyList<PagedRow<Loan>> Interface => Loans;
            public string Filter => "";
            public string FindText => "";
            public event PropertyChangedEventHandler? PropertyChanged;
        }
        """;
    private static readonly Lazy<MetadataReference> Controls = new(() => NativeTestSchema.ControlReference(ControlsName, ControlsSource));

    private static NativeFixture Prepare(string body, bool direct = false, MetadataReference? reference = null,
        string models = Models) =>
        NativeTestSchema.Prepare(body, "local:Catalog",
            declarations: "xmlns:ui='clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls'",
            extraSource: models, implicitProperties: true, implicitExtensions: true, directBindings: direct,
            reference: reference ?? Controls.Value);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_grid_binds_the_slot_and_observes_the_nullable_row(bool direct)
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" IsReadOnly="True" Virtualize="True"
                      ui:Paging.Enabled="True" ui:Paging.Search="{Bind Filter}" ui:Paging.Find="{Bind FindText}">
              <Column Bind="Value.Name" />
              <Column Bind="IsLoading" />
            </DataGrid>
            """, direct);
        fixture.AssertSuccess(5);
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__WXSG_DirectColumn_", StringComparison.Ordinal));
        Assert.Contains("Value.Name", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("QuerySource", fixture.Result.PreparedXaml);
    }

    private const string Snapshots = """
        using TypedXaml.Wpf.Controls;
        namespace NativePrepareFixture;
        public sealed record Loan(int Id, string Equipment)
        {
            public string Index => "";
            public string IsLoading => "";
            public string Error => "";
            public int Value => 1;
            public Loan? Child => null;
            public string Mutable { get; set; } = "";
        }
        public sealed class Catalog { public PagedRows<Loan,int> Loans { get; } = null!; }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_slot_binding_stays_live_for_immutable_record_members(bool direct)
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans, Mode=OneTime}" IsReadOnly="True" Virtualize="True" ui:Paging.Enabled="True">
              <Column Bind="Value.Id" />
              <Column Bind="Value.Equipment" />
            </DataGrid>
            """, direct, models: Snapshots);
        fixture.AssertSuccess(3);
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__WXSG_DirectColumn_", StringComparison.Ordinal));
        Assert.Contains("Value.Equipment", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void A_mutable_leaf_still_requires_notifications_and_typos_still_get_suggestions()
    {
        var mutable = Prepare("""<DataGrid ItemsSource="{Bind Loans, Mode=OneTime}"><Column Bind="Value.Mutable"/></DataGrid>""",
            models: Snapshots);
        mutable.AssertFailure("TX0215");
        var typo = Prepare("""<DataGrid ItemsSource="{Bind Loans, Mode=OneTime}"><Column Bind="Value.Equipmnt"/></DataGrid>""",
            models: Snapshots);
        typo.AssertFailure("TX0215");
        Assert.Contains(typo.Result.Diagnostics, d => d.Message.Contains("Did you mean 'Equipment'"));
    }

    [Fact]
    public void A_stock_column_and_a_template_receive_the_same_paged_row()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans}" IsReadOnly="True" AutoGenerateColumns="False">
              <DataGrid.Columns>
                <DataGridTextColumn Binding="{Bind Value.Name}" />
                <DataGridTemplateColumn>
                  <DataGridTemplateColumn.CellTemplate>
                    <DataTemplate><TextBlock Text="{Bind Index}" /></DataTemplate>
                  </DataGridTemplateColumn.CellTemplate>
                </DataGridTemplateColumn>
              </DataGrid.Columns>
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compact_paths_use_the_snapshot_except_for_reserved_slot_members(bool direct)
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Loans, Mode=OneTime}">
              <Column Bind="Equipment"/>
              <Column Bind="Child.Equipment"/>
              <Column Bind="Index"/>
              <Column Bind="Value.Index"/>
              <Column Bind="Value.Value"/>
              <Column Bind="IsLoading"/>
              <Column Bind="Value.IsLoading"/>
            </DataGrid>
            """, direct, models: Snapshots);
        fixture.AssertSuccess(8);
        var xaml = fixture.Result.PreparedXaml;
        Assert.Equal(direct, xaml.Contains("__WXSG_DirectColumn_", StringComparison.Ordinal));
        foreach (var path in new[] { "Value.Equipment", "Value.Child.Equipment", "Index", "Value.Index",
            "Value.Value", "IsLoading", "Value.IsLoading" })
            Assert.Contains($"SortMemberPath=\"{path}\"", xaml);
        Assert.Contains("Header=\"Equipment\"", xaml);
        Assert.Contains("DataGridCheckBoxColumn", xaml);
    }

    [Fact]
    public void The_short_column_list_shares_the_same_slot_mapping()
    {
        var fixture = Prepare("""<DataGrid ItemsSource="{Bind Loans}" wx:DataGrid.Columns="Name, Index"/>""");
        fixture.AssertSuccess(3);
        Assert.Contains("SortMemberPath=\"Value.Name\"", fixture.Result.PreparedXaml);
        Assert.Contains("SortMemberPath=\"Index\"", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("Equipmnt", "Equipmnt", "Equipment")]
    [InlineData("Child.Equipmnt", "Equipmnt", "Child.Equipment")]
    [InlineData("Chlid.Equipment", "Chlid", "Child.Equipment")]
    [InlineData("Value.Equipmnt", "Equipmnt", "Value.Equipment")]
    [InlineData("Value.Indxe", "Indxe", "Value.Index")]
    [InlineData("Child.Indxe", "Indxe", "Child.Index")]
    public void The_implicit_slot_never_shifts_typo_spans_or_repairs(string path, string error, string repaired)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans, Mode=OneTime}">
              <Column Bind=" {{path}} " Header="{{path}}"/>
            </DataGrid>
            """, models: Snapshots);
        var issue = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0215");
        var span = fixture.Result.DiagnosticSpans[issue];
        Assert.Equal(error, fixture.Input.Text.Substring(span.Start, span.Length));
        var fix = WpfBindingMigrationService.FindTypoFix(fixture.Input, fixture.Compilation, span, fixture.Options,
            namespaceOnly: false, implicitExtensions: true, implicitProperties: true, TestContext.Current.CancellationToken);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(fixture.Input.Text, out var text));
        Assert.Equal(fixture.Input.Text.Replace($"Bind=\" {path} \"", $"Bind=\" {repaired} \""), text);
    }

    [Theory]
    [InlineData("Indxe", "Index")]
    [InlineData("IsLoadng", "IsLoading")]
    [InlineData("Eror", "Error")]
    [InlineData("Valu", "Value")]
    public void A_typo_cannot_silently_switch_from_a_model_member_to_slot_state(string typo, string name)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans, Mode=OneTime}"><Column Bind="{{typo}}"/></DataGrid>
            """, models: Snapshots);
        var issue = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0215");
        Assert.Contains($"'{name}' for the slot", issue.Message);
        Assert.Contains($"'Value.{name}'", issue.Message);
        Assert.Null(WpfBindingMigrationService.FindTypoFix(fixture.Input, fixture.Compilation, fixture.Result.DiagnosticSpans[issue],
            fixture.Options, namespaceOnly: false, implicitExtensions: true, implicitProperties: true, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""<DataGrid ItemsSource="{Bind Snapshot}"><Column Bind="Name"/></DataGrid>""")]
    [InlineData("""<DataGrid ItemsSource="{Bind Loans}"><DataGrid.Columns><DataGridTextColumn Binding="{Bind Name}"/></DataGrid.Columns></DataGrid>""")]
    [InlineData("""<DataGrid ItemsSource="{Bind Loans}"><Column Bind="Name" ClipboardContentBinding="{Bind Name}"/></DataGrid>""")]
    public void The_implicit_slot_is_limited_to_compact_paths_on_proven_views(string body)
    {
        Prepare(body).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("Search='{Bind Filter}'")]
    [InlineData("SearchMode='Find'")]
    [InlineData("FilterHeaders='True'")]
    [InlineData("LiveFiltering='True'")]
    [InlineData("wx:Items.LiveSorting='True'")]
    [InlineData("wx:Items.LiveGrouping='True'")]
    [InlineData("wx:Items.Filter='IsLoading'")]
    [InlineData("wx:Items.GroupBy='Index'")]
    [InlineData("wx:Items.SortBy='Index'")]
    [InlineData("ui:GridPaste.Handler='{StaticResource Paste}'")]
    [InlineData("ui:GridPaste.FillDown='True'")]
    [InlineData("IsReadOnly='False'")]
    [InlineData("DataGrid.IsReadOnly='False'")]
    [InlineData("DataGrid.CanUserAddRows='True'")]
    [InlineData("CanUserDeleteRows='True'")]
    [InlineData("SelectedValuePath='Value.Name' SelectedValue='{Binding Filter}'")]
    [InlineData("SelectedValuePath='Index' SelectedValue='{Binding Filter, Mode=OneWayToSource}'")]
    [InlineData("SelectedValuePath=' ' SelectedValue='{Binding Filter}'")]
    [InlineData("SelectedValuePath='IsLoading' SelectedValue='{x:Null}'")]
    [InlineData("SelectedValuePath='{}{x:Null}' SelectedValue='{Binding Filter}'")]
    [InlineData("SelectedValue='{Bind Filter}' SelectedValuePath='Index'")]
    [InlineData("DataGrid.SelectedValuePath='Value.Name' DataGrid.SelectedValue='Camera'")]
    [InlineData("ui:Paging.Enabled='False' ui:Paging.Search='{Bind Filter}'")]
    [InlineData("ui:Paging.Enabled='False' ui:Paging.Find='active'")]
    [InlineData("EnableRowVirtualization='False'")]
    [InlineData("DataGrid.EnableRowVirtualization='False'")]
    [InlineData("ScrollViewer.CanContentScroll='False'")]
    [InlineData("VirtualizingPanel.IsVirtualizing='False'")]
    [InlineData("wx:DataGrid.RowType='local:Loan'")]
    public void Local_grid_operations_cannot_materialize_or_write_the_provider(string option)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}" {{option}}>
              <Column Bind="Value.Name" />
            </DataGrid>
            """);
        fixture.AssertFailure("TX0250");
    }

    [Theory]
    [InlineData("<ui:GridPaste.Handler><Binding Path='Handler'/></ui:GridPaste.Handler>")]
    [InlineData("<ui:GridPaste.FillDown>True</ui:GridPaste.FillDown>")]
    [InlineData("<DataGrid.IsReadOnly>False</DataGrid.IsReadOnly>")]
    [InlineData("<DataGrid.CanUserDeleteRows>True</DataGrid.CanUserDeleteRows>")]
    [InlineData("<DataGrid.SelectedValuePath>Value.Name</DataGrid.SelectedValuePath><DataGrid.SelectedValue><Binding Path='Filter'/></DataGrid.SelectedValue>")]
    [InlineData("<DataGrid.SelectedValuePath>Index</DataGrid.SelectedValuePath><DataGrid.SelectedValue><Binding Path='Filter' Mode='OneWayToSource'/></DataGrid.SelectedValue>")]
    [InlineData("<DataGrid.SelectedValuePath>Index</DataGrid.SelectedValuePath><DataGrid.SelectedValue><x:Null/></DataGrid.SelectedValue>")]
    [InlineData("<ui:Paging.Enabled>False</ui:Paging.Enabled><ui:Paging.Search>item</ui:Paging.Search>")]
    [InlineData("<DataGrid.EnableRowVirtualization>False</DataGrid.EnableRowVirtualization>")]
    [InlineData("<VirtualizingPanel.IsVirtualizing>False</VirtualizingPanel.IsVirtualizing>")]
    [InlineData("<ScrollViewer.CanContentScroll>False</ScrollViewer.CanContentScroll>")]
    [InlineData("<DataGrid.Columns><DataGridTextColumn><DataGridColumn.IsReadOnly>False</DataGridColumn.IsReadOnly></DataGridTextColumn></DataGrid.Columns>")]
    public void Property_elements_cannot_bypass_provider_constraints(string element)
    {
        Prepare($$"""<DataGrid ItemsSource="{Bind Loans}">{{element}}</DataGrid>""").AssertFailure("TX0250");
    }

    [Theory]
    [InlineData("DataGrid.IsReadOnly='true' DataGrid.CanUserAddRows='False' ui:GridPaste.Handler='{x:Null}' ui:GridPaste.FillDown='False'", "")]
    [InlineData("LiveFiltering='False' FilterHeaders='False'", "")]
    [InlineData("ui:Paging.Enabled='False' CanUserDeleteRows='False'", "")]
    [InlineData("ui:Paging.Search='{Binding Filter}'", "")]
    [InlineData("SelectedValuePath='Value.Name'", "")]
    [InlineData("SelectedValue='{Binding Filter}'", "")]
    [InlineData("SelectedValuePath='' SelectedValue='{Binding Filter}'", "")]
    [InlineData("SelectedValuePath='{x:Null}' SelectedValue='{Binding Filter, Mode=OneWayToSource}'", "")]
    [InlineData("xmlns:language='http://schemas.microsoft.com/winfx/2006/xaml' SelectedValuePath='{language:Null}' SelectedValue='{Binding Filter}'", "")]
    [InlineData("SelectedValue='{Binding Filter}'", "<DataGrid.SelectedValuePath><x:Null/></DataGrid.SelectedValuePath>")]
    [InlineData("EnableRowVirtualization='True' ScrollViewer.CanContentScroll='True'", "")]
    [InlineData("", "<ui:GridPaste.FillDown>False</ui:GridPaste.FillDown><ui:GridPaste.Handler><x:Null/></ui:GridPaste.Handler>")]
    [InlineData("", "<DataGrid.Columns><DataGridTextColumn DataGridColumn.IsReadOnly='True' Binding='{Binding Value.Name}'/></DataGrid.Columns>")]
    public void Disabled_grid_options_do_not_enable_writes_or_local_queries(string options, string content)
    {
        Prepare($$"""<DataGrid ItemsSource="{Bind Loans}" {{options}}>{{content}}</DataGrid>""").AssertSuccess(1);
    }

    [Fact]
    public void A_stock_grid_over_local_rows_can_still_publish_its_selected_value()
    {
        Prepare("""
            <DataGrid ItemsSource="{Bind Local}" SelectedValuePath="Name"
                      SelectedValue="{Binding Filter, Mode=OneWayToSource}"/>
            """).AssertSuccess(1);
    }

    [Theory]
    [InlineData("Editable='True'")]
    [InlineData("IsReadOnly='False'")]
    [InlineData("Summary='Count'")]
    [InlineData("Filter='{Bind Filter}'")]
    [InlineData("FilterMin='{Bind Filter}'")]
    [InlineData("FilterHeader='True'")]
    [InlineData("Sort='Ascending'")]
    [InlineData("Searchable='True'")]
    [InlineData("SortMemberPath='Index'")]
    [InlineData("SortMemberPath='Error.Message'")]
    [InlineData("SortMemberPath='Value.'")]
    [InlineData("SortMemberPath='Value.Nmae'")]
    public void Local_column_operations_are_rejected_before_lowering(string option)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}">
              <DataGrid.Columns>
                <Column Bind="Value.Name" {{option}} />
              </DataGrid.Columns>
            </DataGrid>
            """);
        fixture.AssertFailure("TX0250");
        var issue = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0250");
        Assert.Equal(4, issue.Line);
        Assert.Contains("PagedRows", issue.Message);
    }

    [Fact]
    public void A_materialized_snapshot_of_slots_is_still_a_local_collection()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Snapshot}" SortBy="Index">
              <Column Bind="Index" Summary="Count" />
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
    }

    [Theory]
    [InlineData("Snapshot", "ui:Paging.Enabled='True'")]
    [InlineData("Local", "ui:Paging.Search='{Bind Filter}'")]
    [InlineData("Local", "ui:Paging.Find='Loan'")]
    public void Provider_options_require_a_compatible_source(string source, string option)
    {
        var fixture = Prepare($$"""<DataGrid ItemsSource="{Bind {{source}}}" {{option}}/>""");
        var issue = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0250");
        Assert.Contains("requires PagedRows", issue.Message);
    }

    [Theory]
    [InlineData("{Bind Snapshot}", "False", 1)]
    [InlineData("{Bind Interface}", "True", 1)]
    [InlineData("{Binding Local}", "True", 0)]
    public void Disabled_or_unproven_provider_contracts_leave_runtime_bindings_alone(string source, string enabled, int bindings)
    {
        Prepare($$"""<DataGrid ItemsSource="{{source}}" ui:Paging.Enabled="{{enabled}}"/>""").AssertSuccess(bindings);
    }

    [Theory]
    [InlineData("Value.Child.Index")]
    [InlineData("Value.Value")]
    [InlineData("Value.IsLoading")]
    [InlineData("Value.Mutable")]
    [InlineData("WarehouseOrder")]
    [InlineData("Remote.Rank")]
    public void Explicit_sort_paths_can_target_model_members_or_custom_provider_keys(string sort)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans, Mode=OneTime}" ui:Paging.Enabled="True">
              <Column Bind="Equipment" SortMemberPath="{{sort}}"/>
            </DataGrid>
            """, models: Snapshots);
        fixture.AssertSuccess(2);
        Assert.Contains($"SortMemberPath=\"{sort}\"", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("<DataGridTextColumn SortMemberPath='Value.Missing'/>")]
    [InlineData("<DataGridTextColumn DataGridColumn.SortMemberPath='Value.Missing'/>")]
    [InlineData("<DataGridTextColumn><DataGridColumn.SortMemberPath>Value.Missing</DataGridColumn.SortMemberPath></DataGridTextColumn>")]
    public void Stock_columns_reject_explicit_invalid_provider_paths(string column)
    {
        Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}" ui:Paging.Enabled="True">
              <DataGrid.Columns>{{column}}</DataGrid.Columns>
            </DataGrid>
            """).AssertFailure("TX0250");
    }

    [Theory]
    [InlineData("IsReadOnly='False' Binding='{Bind Value.Name}'")]
    [InlineData("DataGridColumn.IsReadOnly='False' Binding='{Bind Value.Name}'")]
    [InlineData("Binding='{Bind Value.Name, Mode=TwoWay}'")]
    [InlineData("Binding='{Binding Value.Name, Mode=TwoWay}'")]
    [InlineData("Binding='{Binding Value.Name, Mode=OneWayToSource}'")]
    [InlineData("ClipboardContentBinding='{Binding Value.Name, Mode=TwoWay}'")]
    public void Explicit_writes_from_stock_columns_are_rejected_on_paged_rows(string options)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}">
              <DataGrid.Columns>
                <DataGridTextColumn {{options}} />
              </DataGrid.Columns>
            </DataGrid>
            """);
        fixture.AssertFailure("TX0250");
    }

    [Theory]
    [InlineData("TwoWay", true)]
    [InlineData("OneWayToSource", true)]
    [InlineData("OneWay", false)]
    public void A_stock_column_binding_property_has_the_same_read_only_rules(string mode, bool writes)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{Bind Loans}">
              <DataGrid.Columns>
                <DataGridTextColumn>
                  <DataGridTextColumn.Binding><Binding Path="Value.Name" Mode="{{mode}}" /></DataGridTextColumn.Binding>
                </DataGridTextColumn>
              </DataGrid.Columns>
            </DataGrid>
            """);
        if (writes) fixture.AssertFailure("TX0250");
        else fixture.AssertSuccess(1);
    }

    [Fact]
    public void A_local_grid_cannot_enumerate_paged_rows_for_lookup_choices()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Snapshot}">
              <Column Bind="Index" Lookup="{Bind Loans}" SelectedValuePath="Index" DisplayMemberPath="Value.Name" IsReadOnly="True"/>
            </DataGrid>
            """);
        fixture.AssertFailure("TX0250");
    }

    [Theory]
    [InlineData("Other.Controls", true)]
    [InlineData(ControlsName, false)]
    public void Lookalike_and_open_collection_views_are_never_given_the_controls_contract(string assembly, bool sealedView)
    {
        var source = sealedView ? ControlsSource : ControlsSource.Replace("sealed class PagedRows", "class PagedRows");
        var fixture = Prepare("""<DataGrid ItemsSource="{Bind Loans}"><Column Bind="Value.Name" /></DataGrid>""",
            reference: NativeTestSchema.ControlReference(assembly, source));
        fixture.AssertFailure("TX0218");
        Assert.DoesNotContain(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0250");
    }
}
