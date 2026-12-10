using System;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeGridViewBindingTests
{
    private const string Source = """
        namespace NativePrepareFixture
        {
            public sealed class GridGroups : Model
            {
                public System.Collections.ObjectModel.ObservableCollection<GridModel> Groups { get; } = new();
            }

            public sealed class GridModel : Model
            {
                public System.Collections.ObjectModel.ObservableCollection<CheckoutRow> Rows { get; } = new();
            }

            public sealed class AlternateRow : Model
            {
                public string Alternate => "alternate";
            }

            public sealed class CheckoutRow : Model
            {
                public string Equipment { get; set; } = "";
            }

            public sealed class InheritedColumn : System.Windows.Controls.GridViewColumn { }

            public sealed class HiddenColumn : System.Windows.Controls.GridViewColumn
            {
                public new System.Windows.Data.BindingBase? DisplayMemberBinding { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("GridViewColumn", "DisplayMemberBinding", "Equipment")]
    [InlineData("local:InheritedColumn", "DisplayMemberBinding", "Equipment")]
    [InlineData("GridViewColumn", "p:GridViewColumn.DisplayMemberBinding", "Path=Equipment, Mode=OneTime")]
    public void ColumnEmitsNativeBindingFromItsDeclaredRow(string columnType, string property, string binding)
    {
        var fixture = Prepare($"<{columnType} x:DataType=\"local:CheckoutRow\" {property}=\"{{wx:Bind {binding}}}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains("NativePrepareFixture.CheckoutRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Equipment", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<GridViewColumn DisplayMemberBinding=\"{wx:Bind Name}\" />", "explicit, resolvable x:DataType")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Missing}\" />", "Missing")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Equipment, Mode=TwoWay}\" />", "Mode=TwoWay")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" other:GridViewColumn.DisplayMemberBinding=\"{wx:Bind Equipment}\" />", "dependency property")]
    [InlineData("<local:HiddenColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Equipment}\" />", "dependency property")]
    public void InvalidColumnBindingsFailAtPreparation(string column, string reason)
    {
        var fixture = Prepare(column);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false, "{Binding Rows}", 2)]
    [InlineData(false, true, "{wx:Bind Rows}", 3)]
    [InlineData(true, false, "{wx:Bind Rows}", 3)]
    [InlineData(true, true, "{Binding Rows}", 2)]
    public void Inline_grid_view_infers_display_binding_and_cell_template_rows(
        bool classless, bool explicitColumns, string items, int bindings)
    {
        var fixture = PrepareInline(items, """
            <GridViewColumn DisplayMemberBinding="{wx:Bind Equipment}" />
            <GridViewColumn>
              <GridViewColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind Equipment}" /></DataTemplate>
              </GridViewColumn.CellTemplate>
            </GridViewColumn>
            """, classless, explicitColumns);

        fixture.AssertSuccess(bindings);
        Assert.Contains("global::NativePrepareFixture.CheckoutRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_column_or_cell_template_type_wins_over_items_source_inference()
    {
        var fixture = PrepareInline("{Binding Rows}", """
            <GridViewColumn x:DataType="local:AlternateRow" DisplayMemberBinding="{wx:Bind Alternate}" />
            <GridViewColumn>
              <GridViewColumn.CellTemplate>
                <DataTemplate DataType="{x:Type local:AlternateRow}">
                  <TextBlock Text="{wx:Bind Alternate}" />
                </DataTemplate>
              </GridViewColumn.CellTemplate>
            </GridViewColumn>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.AlternateRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_path_validation_checks_inferred_grid_view_columns(bool classless)
    {
        var fixture = PrepareInline("{Binding Rows}", """
            <GridViewColumn DisplayMemberBinding="{Binding MissingDisplay}" />
            <GridViewColumn>
              <GridViewColumn.DisplayMemberBinding><Binding Path="MissingObjectDisplay" /></GridViewColumn.DisplayMemberBinding>
            </GridViewColumn>
            <GridViewColumn>
              <GridViewColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{Binding MissingCell}" /></DataTemplate>
              </GridViewColumn.CellTemplate>
            </GridViewColumn>
            """, classless, explicitColumns: true);
        fixture.AssertSuccess(0);

        var document = fixture.ParseOriginal();
        var token = TestContext.Current.CancellationToken;
        var issues = classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(document, fixture.Compilation, token)
            : WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, token);
        Assert.Equal(3, issues.Length);
        Assert.All(issues, issue => Assert.Contains("CheckoutRow", issue.Message, StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Id == "TX0210" && issue.Message.Contains("MissingDisplay", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Id == "TX0210" && issue.Message.Contains("MissingObjectDisplay", StringComparison.Ordinal));
        Assert.Contains(issues, issue => issue.Id == "TX0210" && issue.Message.Contains("MissingCell", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unproven_stock_display_bindings_do_not_use_the_list_view_model(bool classless)
    {
        var fixture = PrepareInline("{Binding Source={x:Null}, Path=Rows}", """
            <GridViewColumn DisplayMemberBinding="{Binding UnknownToHost}" />
            <GridViewColumn>
              <GridViewColumn.DisplayMemberBinding><Binding Path="UnknownToHost" /></GridViewColumn.DisplayMemberBinding>
            </GridViewColumn>
            """, classless);
        fixture.AssertSuccess(0);

        var document = fixture.ParseOriginal();
        var token = TestContext.Current.CancellationToken;
        var issues = classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(document, fixture.Compilation, token)
            : WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, token);
        Assert.DoesNotContain(issues, issue => issue.Message.Contains("UnknownToHost", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Migration_needs_a_real_typed_owner_to_convert_an_inferred_grid_view_cell(bool hasAuthoredType, bool nested)
    {
        var listView = """
            <ListView ItemsSource="{Binding Rows}">
              <ListView.View>
                <GridView>
                  <GridViewColumn>
                    <GridViewColumn.CellTemplate>
                      <DataTemplate><TextBlock Text="{Binding Equipment}" /></DataTemplate>
                    </GridViewColumn.CellTemplate>
                  </GridViewColumn>
                </GridView>
              </ListView.View>
            </ListView>
            """;
        var body = nested ? $$"""
            <ItemsControl ItemsSource="{Binding Groups}">
              <ItemsControl.ItemTemplate><DataTemplate>{{listView}}</DataTemplate></ItemsControl.ItemTemplate>
            </ItemsControl>
            """ : listView;
        var model = nested ? "local:GridGroups" : "local:GridModel";
        var fixture = NativeTestSchema.Prepare(body, dataType: hasAuthoredType ? model : null, extraSource: Source, declarations: $$"""
                xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                mc:Ignorable="d"
                d:DataContext="{d:DesignInstance Type={{model}}}"
                """);
        var token = TestContext.Current.CancellationToken;
        var issues = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, token);
        var cell = Assert.Single(issues, issue => issue.Path == "Equipment");
        Assert.Equal(hasAuthoredType ? WpfBindingMigrationKind.Convertible : WpfBindingMigrationKind.Unverified, cell.Kind);
        if (!hasAuthoredType) Assert.Empty(cell.Edits);
    }

    [Theory]
    [InlineData("local:InheritedColumn", "{Binding Rows}")]
    [InlineData("GridViewColumn", "{Binding Source={x:Null}, Path=Rows}")]
    public void An_unproven_display_binding_does_not_use_the_list_view_model(string column, string items)
    {
        var fixture = PrepareInline(items, $$"""<{{column}} DisplayMemberBinding="{wx:Bind Name}" />""");
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains("explicit, resolvable x:DataType",
            StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_column_type_does_not_pass_the_list_view_model_to_the_cell()
    {
        PrepareInline("{Binding Rows}", """
            <GridViewColumn x:DataType="">
              <GridViewColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind Rows}" /></DataTemplate>
              </GridViewColumn.CellTemplate>
            </GridViewColumn>
            """).AssertFailure("TX0215");
    }

    [Fact]
    public void A_shared_grid_view_does_not_inherit_a_consuming_list_view_row()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ListView ItemsSource="{Binding Rows}" View="{StaticResource Shared}">
              <ListView.Resources>
                <GridView x:Key="Shared">
                  <GridViewColumn DisplayMemberBinding="{wx:Bind Equipment}" />
                </GridView>
              </ListView.Resources>
            </ListView>
            """, dataType: "local:GridModel", extraSource: Source);
        fixture.AssertFailure("TX0215");
    }

    private static NativeFixture PrepareInline(string items, string columns, bool classless = false, bool explicitColumns = false)
    {
        if (explicitColumns) columns = "<GridView.Columns>" + columns + "</GridView.Columns>";
        var body = $$"""
            <ListView ItemsSource="{{items}}">
              <ListView.View><GridView>{{columns}}</GridView></ListView.View>
            </ListView>
            """;
        if (!classless)
            return NativeTestSchema.Prepare(body, dataType: "local:GridModel", extraSource: Source);

        var fixture = NativeTestSchema.Prepare("<TextBlock />", extraSource: Source);
        const string target = "Resources/GridView.xaml";
        var input = new XamlFileInput("E:/TestSpace/typed-xaml-wpf/gridview-inference-unit/" + target, target, "Page", $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml">
                <DataTemplate x:Key="T" x:DataType="local:GridModel">{{body}}</DataTemplate>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        return new NativeFixture(fixture.Compilation, input, fixture.Options, result);
    }

    private static NativeFixture Prepare(string column) => NativeTestSchema.Prepare($"""
        <ListView>
          <ListView.View>
            <GridView>{column}</GridView>
          </ListView.View>
        </ListView>
        """, dataType: "local:Model", extraSource: Source,
        declarations: $"xmlns:p=\"{NativeTestSchema.Presentation}\" xmlns:other=\"urn:other\"");
}