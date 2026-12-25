using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Build.Tasks;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeDataGridColumnsTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private const string Tx = "xmlns:tx=\"urn:typed-xaml\"";

    [Fact]
    public void Compact_columns_preserve_order_and_bind_nested_and_boolean_members()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid wx:DataGrid.RowType="local:Model">
                <Column Header="Customer" Width="2*" Bind="Child.Name" />
                <Column Bind="Flag" />
            </DataGrid>
            """, implicitProperties: true);
        fixture.AssertSuccess(2);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("False", (string?)grid.Attribute("AutoGenerateColumns"));
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        Assert.Equal(["DataGridTextColumn", "DataGridCheckBoxColumn"], columns.Select(c => c.Name.LocalName));
        Assert.Equal("Customer", (string?)columns[0].Attribute("Header"));
        Assert.Equal("Child.Name", (string?)columns[0].Attribute("SortMemberPath"));
        Assert.Equal("2*", (string?)columns[0].Attribute("Width"));
        Assert.Equal("Flag", (string?)columns[1].Attribute("Header"));
        Assert.All(columns, c => Assert.Contains("__WXSG_Binding_", (string?)c.Attribute("Binding")));
    }

    private const string LoanSource = """
        namespace NativePrepareFixture;
        public sealed class Loan
        {
            public string Equipment => "Camera";
            public string? Borrower { get; set; }
            public bool Returned { get; set; }
            public string Serial { get; init; } = "";
            public bool Locked { get; private set; }
            public int Quantity { get; set; }
            public bool? Inspected { get; set; }
            public System.DateTime DueDate { get; set; }
            public System.Guid TrackingId { get; set; }
            public Loan Child => this;
        }
        """;

    [Fact]
    public void Lookup_columns_use_native_item_or_key_bindings_and_custom_editors_receive_the_row()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <Column Bind="Borrower" Lookup="{StaticResource People}"/>
                <tx:Column Bind="Quantity" Lookup="{StaticResource Counts}" DisplayMemberPath="Caption" SelectedValuePath="Id"/>
                <Column Bind="Returned" Editor="{StaticResource FlagEditor}"/>
                <Column Bind="Equipment" IsReadOnly="True" Lookup="{StaticResource Equipment}"/>
            </DataGrid>
            """, declarations: Tx, implicitProperties: true, extraSource: LoanSource);
        fixture.AssertSuccess(4);
        var columns = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid.Columns").Single().Elements().ToArray();
        Assert.Equal(["DataGridComboBoxColumn", "DataGridComboBoxColumn", "DataGridTemplateColumn", "DataGridComboBoxColumn"],
            columns.Select(c => c.Name.LocalName));
        Assert.Equal(["False", "False", "False", "True"], columns.Select(c => (string?)c.Attribute("IsReadOnly")));
        Assert.Equal("{StaticResource People}", (string?)columns[0].Attribute("ItemsSource"));
        Assert.Contains("__WXSG_Binding_", (string?)columns[0].Attribute("SelectedItemBinding"));
        Assert.Equal("Id", (string?)columns[1].Attribute("SelectedValuePath"));
        Assert.Equal("Caption", (string?)columns[1].Attribute("DisplayMemberPath"));
        Assert.Contains("__WXSG_Binding_", (string?)columns[1].Attribute("SelectedValueBinding"));
        Assert.Contains("__source.@Quantity = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal("{StaticResource FlagEditor}", (string?)columns[2].Attribute("CellEditingTemplate"));
        Assert.Equal("Returned", (string?)columns[2].Attribute("SortMemberPath"));
        Assert.Contains("__WXSG_Binding_", (string?)columns[2].Descendants(Wpf + "TextBlock").Single().Attribute("Text"));
        Assert.DoesNotContain("__source.@Returned = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.All(columns, c => Assert.Null(c.Attribute("Binding")));
    }

    [Theory]
    [InlineData("Lookup='{Binding Choices}'")]
    [InlineData("Lookup='{StaticResource Items}' Editor='{StaticResource Template}'")]
    [InlineData("Lookup='{StaticResource Items}' SelectedValuePath='Broken..Id'")]
    [InlineData("IsReadOnly='True' Lookup='{StaticResource Items}' Format='D'")]
    [InlineData("Editor='Template'")]
    [InlineData("Editor='{StaticResource Template}' IsReadOnly='True'")]
    [InlineData("DisplayMemberPath='Name'")]
    [InlineData("SelectedValuePath='Id'")]
    public void Invalid_lookup_and_editor_combinations_are_diagnosed(string attributes) =>
        NativeTestSchema.Prepare($"<DataGrid wx:DataGrid.RowType='local:Loan'><Column Bind='Quantity' {attributes}/></DataGrid>",
            implicitProperties: true, extraSource: LoanSource).AssertFailure("TX0218");

    [Theory]
    [InlineData("Lookup")]
    [InlineData("Editor")]
    public void Special_editors_require_writable_members_but_allow_nontext_types(string option)
    {
        var body = $"<DataGrid tx:DataGrid.RowType='local:Loan'><tx:Column Bind='Quantity' {option}='{{StaticResource Value}}'/></DataGrid>";
        var fixture = NativeTestSchema.Prepare(body, declarations: Tx, extraSource: LoanSource);
        fixture.AssertSuccess(1);
        var caret = fixture.Input.Text.IndexOf("Quantity", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: false, attributeName: false);
        Assert.NotNull(completion);
        Assert.Contains("Quantity", completion.Members);
        Assert.DoesNotContain("Equipment", completion.Members);
        NativeTestSchema.Prepare(body.Replace("Quantity", "Equipment"), declarations: Tx, extraSource: LoanSource)
            .AssertFailure("TX0215");
    }

    [Fact]
    public void Formats_preserve_the_native_sort_path_and_are_local_to_their_column()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <Column Bind="Child.Quantity" Format="N2" AutoHeader="True"/>
                <tx:Column Bind="Quantity" Format="#,##0.00 'kg'"/>
                <Column Bind="Equipment"/>
            </DataGrid>
            """, declarations: Tx, implicitProperties: true, extraSource: LoanSource);
        fixture.AssertSuccess(3);
        var columns = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn").ToArray();
        Assert.Equal(["Child.Quantity", "Quantity", "Equipment"], columns.Select(c => (string?)c.Attribute("SortMemberPath")));
        Assert.All(columns, c => Assert.Null(c.Attribute("Format")));
        Assert.Contains("{0:N2}", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("{0:#,##0.00 'kg'}", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Bind='Quantity' Format=''")]
    [InlineData("Bind='Quantity' Format='{Binding Name}'")]
    [InlineData("Bind='Quantity' Format='{0:N2}'")]
    [InlineData("Bind='Inspected' Format='G'")]
    [InlineData("Bind='Returned' Format='G'")]
    [InlineData("Bind='Borrower' IsReadOnly='False' Format='G'")]
    public void Reject_invalid_compact_format_targets_or_values(string attributes) =>
        NativeTestSchema.Prepare($"<DataGrid wx:DataGrid.RowType='local:Loan'><Column {attributes}/></DataGrid>",
            implicitProperties: true, extraSource: LoanSource).AssertFailure("TX0218");

    [Fact]
    public void Compact_editing_is_per_column_and_preserves_grid_read_only_state()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Loan" IsReadOnly="True">
                <Column Bind="Equipment"/>
                <Column Bind="Borrower" IsReadOnly="False"/>
                <Column Bind="Returned" IsReadOnly="False"/>
                <Column Bind="Inspected" IsReadOnly="True"/>
            </DataGrid>
            """, declarations: Tx, implicitProperties: true, extraSource: LoanSource);
        fixture.AssertSuccess(4);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("True", (string?)grid.Attribute("IsReadOnly"));
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        Assert.Equal(["True", "False", "False", "True"], columns.Select(c => (string?)c.Attribute("IsReadOnly")));
        Assert.Equal(Wpf + "DataGridTextColumn", columns[1].Name);
        Assert.Equal(Wpf + "DataGridCheckBoxColumn", columns[2].Name);
        Assert.Equal("True", (string?)columns[3].Attribute("IsThreeState"));
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Borrower = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Returned = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__source.@Inspected = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("int")]
    [InlineData("decimal?")]
    [InlineData("double")]
    [InlineData("bool?")]
    public void Editable_value_columns_keep_native_conversion_and_validation(string type)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Row">
                <tx:Column Bind="Value" Editable="True" />
            </DataGrid>
            """, declarations: Tx, extraSource: $$"""
                namespace NativePrepareFixture;
                public sealed class Row { public {{type}} Value { get; set; } }
                """);
        fixture.AssertSuccess(1);
        var column = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid.Columns").Single().Elements().Single();
        Assert.Equal(Wpf + (type == "bool?" ? "DataGridCheckBoxColumn" : "DataGridTextColumn"), column.Name);
        if (type == "bool?") Assert.Equal("True", (string?)column.Attribute("IsThreeState"));
        Assert.Contains("ValidatesOnExceptions = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Value = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Equipment", "public, non-init setter")]
    [InlineData("Serial", "public, non-init setter")]
    [InlineData("Lo&#99;ked", "public, non-init setter")]
    [InlineData("TrackingId", "enum, date or time")]
    [InlineData("Child.Locked", "public, non-init setter")]
    [InlineData("Child.Serial", "public, non-init setter")]
    [InlineData("Child.TrackingId", "enum, date or time")]
    [InlineData("Borrower[0]", "simple or dotted property path")]
    public void Unsupported_edit_points_at_the_authored_binding(string path, string message)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <tx:Column IsReadOnly="False" Bind=" {path} "/>
            </DataGrid>
            """, declarations: Tx, extraSource: LoanSource);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0215");
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal(path, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Editability_must_be_known_when_generating_the_binding()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <tx:Column Bind="Borrower" IsReadOnly="{Binding Locked}"/>
            </DataGrid>
            """, declarations: Tx, extraSource: LoanSource);
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0218");
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal("{Binding Locked}", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("tx:Column", false)]
    [InlineData("Column", true)]
    public void Editable_columns_offer_only_supported_writable_members(string column, bool shorthand)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <DataGrid.Columns>
                    <{column} Bind="Borrower" IsReadOnly="false"/>
                </DataGrid.Columns>
            </DataGrid>
            """, declarations: Tx, implicitProperties: shorthand, extraSource: LoanSource);
        fixture.AssertSuccess(1);
        var caret = fixture.Input.Text.IndexOf("Borrower", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, shorthand, attributeName: false);
        Assert.NotNull(completion);
        Assert.Equal(["Borrower", "DueDate", "Inspected", "Quantity", "Returned"], completion.Members.ToArray());
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken, directOnly: false, implicitProperties: shorthand);
        Assert.Equal("Borrower", Assert.Single(references).Property.Name);
    }

    [Theory]
    [InlineData("tx:Column", false, "Bor&#111;wer", "Borrower", false)]
    [InlineData("tx:Column", false, "Chlid.Borrower", "Child.Borrower", true)]
    [InlineData("Column", true, "Returnd", "Returned", false)]
    [InlineData("Column", true, "Quantty", "Quantity", false)]
    [InlineData("Column", true, "Child.Borower", "Child.Borrower", true)]
    [InlineData("Column", true, "Child.Borower", "Child.Borrower", false)]
    [InlineData("tx:Column", false, "Chlid.Borrower", "Child.Borrower", false)]
    [InlineData("tx:Column", false, "DueDte", "DueDate", false)]
    public void Repair_targets_only_the_column_member(string column, bool shorthand, string path, string corrected, bool readOnly)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <{column} Header="{path}" Bind=" {path} " IsReadOnly="{readOnly}"/>
            </DataGrid>
            """, declarations: Tx, implicitProperties: shorthand, extraSource: LoanSource);
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215");
        var span = fixture.Result.DiagnosticSpans[error];
        var index = path.StartsWith("Child.", StringComparison.Ordinal) ? 1 : 0;
        Assert.Equal(path.Split('.')[index], fixture.Input.Text.Substring(span.Start, span.Length));
        var fix = WpfBindingMigrationService.FindTypoFix(fixture.Input, fixture.Compilation, span, fixture.Options,
            namespaceOnly: false, implicitExtensions: false, implicitProperties: shorthand, TestContext.Current.CancellationToken);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(fixture.Input.Text, out var updated));
        Assert.Equal(fixture.Input.Text.Replace($"Bind=\" {path} \"", $"Bind=\" {corrected} \""), updated);
    }

    [Theory]
    [InlineData("Equipmnt", false)]
    [InlineData("Trackingd", false)]
    [InlineData("Child.Lockd", false)]
    [InlineData("Lockd", false)]
    [InlineData("Chlid.Unknown", true)]
    public void No_column_repair_when_the_corrected_path_would_still_fail(string path, bool readOnly)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid tx:DataGrid.RowType="local:Loan">
                <tx:Column Bind="{path}" IsReadOnly="{readOnly}"/>
            </DataGrid>
            """, declarations: Tx, extraSource: LoanSource);
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215");
        Assert.Null(WpfBindingMigrationService.FindTypoFix(fixture.Input, fixture.Compilation,
            fixture.Result.DiagnosticSpans[error], fixture.Options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_real_presentation_column_wins_over_the_short_name()
    {
        const string source = """
            [assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Custom")]
            namespace Custom;
            public sealed class Column : System.Windows.Controls.DataGridTextColumn
            {
                public string Bind { get; set; } = "";
            }
            """;
        const string body = "<DataGrid><DataGrid.Columns><Column Bind='Custom'/></DataGrid.Columns></DataGrid>";
        var view = NativeTestSchema.Prepare(body, extraSource: source, implicitProperties: true);
        view.AssertSuccess(0);
        var stock = NativeTestSchema.Prepare(body, extraSource: source);
        stock.AssertSuccess(0);
        Assert.Equal(stock.Result.PreparedXaml, view.Result.PreparedXaml);
        var prepared = XDocument.Parse(view.Result.PreparedXaml);
        Assert.True(prepared.Descendants().Any(e => e.Name.LocalName == "Column" && (string?)e.Attribute("Bind") == "Custom"),
            view.Result.PreparedXaml);
    }

    [Fact]
    public void Explicit_column_can_share_a_native_collection()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" AutoGenerateColumns="False">
              <DataGrid.Columns>
                <tx:Column Bind="Name"/>
                <DataGridTextColumn Header="Notes" Binding="{Binding Notes}" />
              </DataGrid.Columns>
            </DataGrid>
            """, declarations: Tx);
        fixture.AssertSuccess(1);
        Assert.Equal(2, XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn").Count());
    }

    [Theory]
    [InlineData("<StackPanel><Column Bind='Name'/></StackPanel>")]
    [InlineData("<DataGrid><Column Bind='Name'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model'><Column Bind='Child.Typo'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' AutoGenerateColumns='True'><Column Bind='Name'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Flag'><Column Bind='Name'/></DataGrid>")]
    public void Invalid_compact_columns_fail_at_the_view(string body)
    {
        var result = NativeTestSchema.Prepare(body, declarations: Tx, implicitProperties: true).Result;
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError);
    }

    [Fact]
    public void Selected_columns_infer_the_row_and_compile_distinct_read_only_bindings_in_order()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.Columns="Name, Quantity, Returned, Inspected" ItemsSource="{tx:Bind Rows}" />
            """, dataType: "local:Editor", declarations: Tx, extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model
                {
                    public System.Collections.Generic.List<Checkout> Rows { get; } = new();
                }
                public sealed record Checkout(string Name, int Quantity, bool Returned, bool? Inspected);
                """);
        fixture.AssertSuccess(5);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("False", (string?)grid.Attribute("AutoGenerateColumns"));
        Assert.Null(grid.Attribute(XName.Get("DataGrid.Columns", "urn:typed-xaml")));
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        Assert.Equal(["Name", "Quantity", "Returned", "Inspected"], columns.Select(c => (string?)c.Attribute("Header")));
        Assert.Equal(["DataGridTextColumn", "DataGridTextColumn", "DataGridCheckBoxColumn", "DataGridCheckBoxColumn"],
            columns.Select(c => c.Name.LocalName));
        Assert.Null(columns[2].Attribute("IsThreeState"));
        Assert.Equal("True", (string?)columns[3].Attribute("IsThreeState"));
        Assert.Equal(4, columns.Select(c => (string?)c.Attribute("Binding")).Distinct().Count());
        foreach (var column in columns)
        {
            Assert.Equal("True", (string?)column.Attribute("IsReadOnly"));
            Assert.Equal((string?)column.Attribute("Header"), (string?)column.Attribute("SortMemberPath"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("Binding"), StringComparison.Ordinal);
        }
        Assert.Contains("BindingMode.OneTime", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_notifying_row_keeps_live_bindings_and_editor_references()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" AutoGenerateColumns="False" tx:DataGrid.Columns="Flag, Na&#109;e" />
            """, dataType: null, declarations: Tx);
        fixture.AssertSuccess(2);
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(["Flag", "Name"], references.Select(r => r.Property.Name));
        Assert.Equal(["Flag", "Na&#109;e"], references.Select(r => fixture.Input.Text.Substring(r.Span.Start, r.Span.Length)));
    }

    [Theory]
    [InlineData("<Grid tx:DataGrid.Columns='Name' />")]
    [InlineData("<DataGrid tx:DataGrid.Columns='Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name, Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name,' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Child.Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name' AutoGenerateColumns='True' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name' AutoGenerateColumns='{Binding Flag}' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name'><DataGrid.Columns><DataGridTextColumn /></DataGrid.Columns></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model'><tx:DataGrid.Columns>Name</tx:DataGrid.Columns></DataGrid>")]
    public void Invalid_or_conflicting_lists_fail_at_compile_time(string body)
        => NativeTestSchema.Prepare(body, declarations: Tx).AssertFailure("TX0218");

    [Fact]
    public void A_missing_row_member_points_at_its_token()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" tx:DataGrid.Columns="Name, Co&#117;tn, Flag" />
            """, declarations: Tx);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0215");
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal("Co&#117;tn", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void The_source_map_distinguishes_synthetic_columns_from_authored_grid_properties()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" tx:DataGrid.Columns="Name,Flag" Tag="authored-marker" />
            """, declarations: Tx);
        fixture.AssertSuccess(2);
        var original = fixture.Input.Text;
        var prepared = fixture.Result.PreparedXaml;
        Assert.True(NativeXamlSourceMap.TryParse(fixture.Result.SourceMap, out var map));
        var authored = Point(original, "authored-marker");
        var survived = Point(prepared, "authored-marker");
        Assert.True(map!.TryMap(original, prepared, survived.Line, survived.Column, out var line, out var column));
        Assert.Equal(authored, (line, column));
        var generated = Point(prepared, "DataGridTextColumn");
        Assert.False(map.TryMap(original, prepared, generated.Line, generated.Column, out _, out _));

        static (int Line, int Column) Point(string text, string token)
        {
            var point = SourceText.From(text).Lines.GetLinePosition(text.IndexOf(token, StringComparison.Ordinal));
            return (point.Line + 1, point.Character + 1);
        }
    }
}
