using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeEditableColumnTests
{
    [Theory]
    [InlineData("Editable='True'")]
    [InlineData("IsReadOnly='False'")]
    public void Only_native_editable_text_columns_get_the_single_line_editor(string flag)
    {
        var fixture = Prepare($$"""
            <Column Bind="Name" {{flag}}/>
            <Column Bind="Name"/>
            <Column Bind="Active" {{flag}}/>
            <Column Bind="Name" Editor="{StaticResource CustomEditor}"/>
            """);
        fixture.AssertSuccess(4);
        var columns = Columns(fixture);
        XNamespace wpf = NativeTestSchema.Presentation;
        var style = Assert.Single(columns.SelectMany(column => column.Elements(wpf + "DataGridTextColumn.EditingElementStyle")));
        Assert.Same(columns[0], style.Parent);
        Assert.Equal("{StaticResource CustomEditor}", (string?)columns[3].Attribute("CellEditingTemplate"));
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Name = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    private const string Row = """
        namespace NativePrepareFixture;
        public enum Status : ushort { Reserved, Issued, Returned }
        public sealed class Address
        {
            public string City { get; set; } = "";
            public Status? State { get; set; }
            public int Number { get; init; }
        }
        public struct Coordinates
        {
            public int X { get; set; }
        }
        public sealed class Row
        {
            public Address Address { get; } = new();
            public Coordinates Point { get; set; }
            public Status Phase { get; set; }
            public System.DateOnly? Date { get; set; }
            public System.DateTime Timestamp { get; set; }
            public System.DateTimeOffset? Received { get; set; }
            public System.TimeOnly Alarm { get; set; }
            public System.TimeSpan? Duration { get; set; }
            public string Name { get; set; } = "";
            public bool Active { get; set; }
            public bool? Verified { get; set; }
            public int? Quantity { get; set; }
            public int Code => 42;
        }
        """;

    private static NativeFixture Prepare(string columns, bool shorthand = true) =>
        NativeTestSchema.Prepare($"<DataGrid tx:DataGrid.RowType='local:Row'>{columns}</DataGrid>",
            declarations: "xmlns:tx='urn:typed-xaml'", implicitProperties: shorthand, extraSource: Row);

    private static XElement[] Columns(NativeFixture fixture) =>
        XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("DataGrid.Columns", NativeTestSchema.Presentation))
            .Single().Elements().ToArray();

    [Theory]
    [InlineData("Column", true)]
    [InlineData("tx:Column", false)]
    public void Editable_uses_native_text_and_checkbox_columns_with_writable_bindings(string tag, bool shorthand)
    {
        var fixture = Prepare($"""
            <{tag} Bind="Name" Editable="True"/>
            <{tag} Bind="Active" Editable="true"/>
            <{tag} Bind="Verified" Editable="True"/>
            """, shorthand);
        fixture.AssertSuccess(3);
        var columns = Columns(fixture);
        Assert.Equal(["DataGridTextColumn", "DataGridCheckBoxColumn", "DataGridCheckBoxColumn"],
            columns.Select(c => c.Name.LocalName));
        Assert.All(columns, column =>
        {
            Assert.Null(column.Attribute("Editable"));
            Assert.Equal("False", (string?)column.Attribute("IsReadOnly"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("Binding"));
        });
        Assert.Null(columns[1].Attribute("IsThreeState"));
        Assert.Equal("True", (string?)columns[2].Attribute("IsThreeState"));
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        foreach (var name in new[] { "Name", "Active", "Verified" })
            Assert.Contains($"__source.@{name} = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Nested_edits_observe_the_receiver_and_write_only_the_leaf()
    {
        var fixture = Prepare("""
            <Column Bind="Address.City" Editable="True"/>
            <tx:Column Bind="Address.State" IsReadOnly="False"/>
            """);
        fixture.AssertSuccess(2);
        var columns = Columns(fixture);
        Assert.Equal(["Address.City", "Address.State"], columns.Select(c => (string?)c.Attribute("SortMemberPath")));
        Assert.Equal(["City", "State"], columns.Select(c => (string?)c.Attribute("Header")));
        Assert.Equal("DataGridTextColumn", columns[0].Name.LocalName);
        Assert.EndsWith("_Enum", columns[1].Name.LocalName, StringComparison.Ordinal);
        Assert.DoesNotContain("__source.@Address = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@City = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@State = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken, directOnly: false, implicitProperties: true);
        Assert.Equal(["Address", "City", "Address", "State"], references.OrderBy(r => r.Span.Start).Select(r => r.Property.Name));
        var caret = fixture.Input.Text.IndexOf("City", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false);
        Assert.NotNull(completion);
        Assert.Equal(["City", "State"], completion.Members.ToArray());
    }

    [Theory]
    [InlineData("Point.X")]
    [InlineData("Address.Number")]
    [InlineData("Address..City")]
    public void Nested_edit_requires_reference_receivers_and_a_writable_leaf(string path) =>
        Prepare($"<Column Bind='{path}' Editable='True'/>").AssertFailure("TX0215");

    [Fact]
    public void Enum_choices_are_shared_by_type_and_nullability_and_explicit_editors_win()
    {
        var fixture = Prepare("""
            <Column Bind="Phase" Editable="True"/>
            <Column Bind="Phase" IsReadOnly="False"/>
            <Column Bind="Address.State" Editable="True"/>
            <Column Bind="Phase"/>
            <Column Bind="Phase" Lookup="{StaticResource Statuses}"/>
            <Column Bind="Timestamp" Editor="{StaticResource StampEditor}"/>
            """);
        fixture.AssertSuccess(6);
        var columns = Columns(fixture);
        Assert.All(columns.Take(3), column =>
        {
            Assert.EndsWith("_Enum", column.Name.LocalName, StringComparison.Ordinal);
            Assert.Contains(":Static ", (string?)column.Attribute("ItemsSource"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("SelectedItemBinding"));
        });
        Assert.Equal((string?)columns[0].Attribute("ItemsSource"), (string?)columns[1].Attribute("ItemsSource"));
        Assert.NotEqual((string?)columns[0].Attribute("ItemsSource"), (string?)columns[2].Attribute("ItemsSource"));
        Assert.Equal("DataGridTextColumn", columns[3].Name.LocalName);
        Assert.Equal("{StaticResource Statuses}", (string?)columns[4].Attribute("ItemsSource"));
        Assert.Equal("{StaticResource StampEditor}", (string?)columns[5].Attribute("CellEditingTemplate"));
        Assert.DoesNotContain("DatePicker", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Date_and_time_editors_only_add_a_calendar_for_date_bearing_types()
    {
        var fixture = Prepare("""
            <Column Bind="Date" Editable="True"/>
            <Column Bind="Timestamp" IsReadOnly="False" Format="yyyy-MM-dd"/>
            <tx:Column Bind="Received" Editable="True"/>
            <Column Bind="Alarm" Editable="True"/>
            <Column Bind="Duration" Editable="True"/>
            <Column Bind="Date" Format="d"/>
            """);
        fixture.AssertSuccess(6);
        var columns = Columns(fixture);
        XNamespace wpf = NativeTestSchema.Presentation;
        Assert.All(columns.Take(3), column => Assert.Single(column.Descendants(wpf + "DatePicker")));
        Assert.All(columns.Skip(3), column => Assert.Empty(column.Descendants(wpf + "DatePicker")));
        Assert.All(columns.Take(5), column =>
        {
            Assert.Equal("False", (string?)column.Attribute("IsReadOnly"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("Binding"));
            Assert.Null(column.Attribute("Format"));
        });
        Assert.Equal(wpf + "DataGridTextColumn", columns[5].Name);
        Assert.Contains("{0:yyyy-MM-dd}", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ShowValidation")]
    [InlineData("tx:DataGrid.ShowValidation")]
    public void Validation_adds_error_messages_only_to_native_editors_and_rows(string attribute)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid tx:DataGrid.RowType="local:Row" {{attribute}}="True">
                <Column Bind="Name" Editable="True"/>
                <Column Bind="Verified" Editable="True"/>
                <Column Bind="Phase" Editable="True"/>
                <Column Bind="Date" Editable="True"/>
                <Column Bind="Name" Editor="{StaticResource Custom}"/>
                <Column Bind="Code"/>
            </DataGrid>
            """, declarations: "xmlns:tx='urn:typed-xaml'", implicitProperties: true, extraSource: Row);
        fixture.AssertSuccess(6);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        XNamespace wpf = NativeTestSchema.Presentation;
        var feedback = prepared.Descendants(wpf + "Trigger")
            .Where(t => (string?)t.Attribute("Property") == "Validation.HasError").ToArray();
        Assert.Equal(5, feedback.Length);
        Assert.All(feedback, trigger =>
            Assert.Equal(["ToolTip", "AutomationProperties.HelpText"], trigger.Elements(wpf + "Setter").Select(s => (string?)s.Attribute("Property"))));
        Assert.Empty(Columns(fixture).Skip(4).SelectMany(c => c.Descendants(wpf + "Trigger")));
    }

    [Theory]
    [InlineData("False", "")]
    [InlineData("True", "<DataGrid.Resources><Style TargetType='DataGridRow'/></DataGrid.Resources>")]
    public void Validation_preserves_existing_row_styles_and_can_be_disabled(string enabled, string resources)
    {
        var fixture = NativeTestSchema.Prepare($"<DataGrid ShowValidation='{enabled}'>{resources}</DataGrid>", implicitProperties: true);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain("Validation.HasError", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowValidation", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ShowValidation='Always'")]
    [InlineData("ShowValidation='True' wx:DataGrid.ShowValidation='True'")]
    public void Validation_rejects_conflicts_and_malformed_flags(string option) =>
        NativeTestSchema.Prepare($"<DataGrid {option}/>", implicitProperties: true).AssertFailure("TX0218");

    [Fact]
    public void Classic_date_columns_do_not_require_new_framework_types()
    {
        var fixture = Prepare("""<tx:Column Bind="Timestamp" Editable="True"/>""", shorthand: false);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("System.DateOnly", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("System.TimeOnly", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void False_and_omitted_flags_preserve_read_only_text_and_editor_defaults()
    {
        var fixture = Prepare("""
            <DataGrid.Columns>
                <Column Bind="Name"/>
                <tx:Column Bind="Code" Editable="False" Format="D4"/>
                <Column Bind="Code" Editable="False" Lookup="{StaticResource Codes}"/>
                <Column Bind="Active" Lookup="{StaticResource Choices}"/>
                <Column Bind="Verified" Editable="True" Editor="{StaticResource Template}"/>
            </DataGrid.Columns>
            """);
        fixture.AssertSuccess(5);
        var columns = Columns(fixture);
        Assert.Equal(["True", "True", "True", "False", "False"], columns.Select(c => (string?)c.Attribute("IsReadOnly")));
        Assert.All(columns, c => Assert.Null(c.Attribute("Editable")));
        Assert.Equal("DataGridComboBoxColumn", columns[2].Name.LocalName);
        Assert.Equal("DataGridTemplateColumn", columns[4].Name.LocalName);
        Assert.Null(columns[4].Attribute("IsThreeState"));
        Assert.Contains("{0:D4}", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Active = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__source.@Name = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__source.@Verified = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Editable='True' IsReadOnly='False'", "IsReadOnly")]
    [InlineData("IsReadOnly='True' Editable='True'", "IsReadOnly")]
    [InlineData("Editable='False' Editor='{StaticResource Template}'", "Editor")]
    [InlineData("Editable='True' Format='N2'", "Format")]
    public void Invalid_combinations_fail_at_compile_time(string attributes, string option)
    {
        var fixture = Prepare($"<Column Bind='Name' {attributes}/>");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.Message.Contains(option, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Phase", "Editable='True' Format='N2'", "N2", "Remove Format to edit 'Phase'")]
    [InlineData("Date", "Editable='True' Format='{0:d}'", "{0:d}", "without braces")]
    [InlineData("Verified", "Format='Yes'", "Yes", "Boolean checkbox")]
    [InlineData("Name", "ClipboardContentBinding='Code'", "Code", "{Binding Name}")]
    public void Invalid_column_format_and_clipboard_options_highlight_the_offending_value(
        string path, string options, string value, string message)
    {
        var fixture = Prepare($"<Column Bind='{path}' {options}/>");
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0218");
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal(value, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("{Binding Active}")]
    [InlineData("yes")]
    public void Editable_requires_a_literal_boolean_and_highlights_the_value(string value)
    {
        var fixture = Prepare($"<tx:Column Bind='Name' Editable='{value}'/>", shorthand: false);
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0218");
        Assert.Contains("Editable requires a literal True or False", diagnostic.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal(value, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("Date", "Editable='True'", "Format")]
    [InlineData("Date", "Format='yyyy-MM-dd'", "Editable")]
    [InlineData("Quantity", "Editable='True'", "Format")]
    [InlineData("Quantity", "IsReadOnly='False'", "Format")]
    [InlineData("Quantity", "Format='N2'", "Editable")]
    public void Date_and_numeric_display_formats_and_editability_are_available_together(string member, string flag, string option)
    {
        var fixture = Prepare($"<Column Bind='{member}' {flag} />");
        var caret = fixture.Input.Text.IndexOf("/>", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: true);
        Assert.NotNull(completion);
        Assert.Contains(option, completion.Members);
    }

    [Fact]
    public void Formatted_editable_column_suggestions_include_only_writable_numbers_dates_and_times()
    {
        var fixture = Prepare("""<Column Format="N2" Bind="Quantity" Editable="True"/>""");
        fixture.AssertSuccess(1);
        var caret = fixture.Input.Text.IndexOf("Quantity", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false);
        Assert.NotNull(completion);
        Assert.Equal(["Alarm", "Date", "Duration", "Quantity", "Received", "Timestamp"], completion.Members.ToArray());
    }

    [Theory]
    [InlineData("Quantiy", "Quantity")]
    [InlineData("Naem", null)]
    [InlineData("Actve", null)]
    [InlineData("Phse", null)]
    public void Formatted_editable_column_typo_hints_respect_the_format(string member, string? expected)
    {
        var fixture = Prepare($"<tx:Column IsReadOnly='False' Format='N2' Bind='{member}'/>", shorthand: false);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0215");
        if (expected is null) Assert.DoesNotContain("Did you mean", diagnostic.Message, StringComparison.Ordinal);
        else Assert.Contains($"Did you mean '{expected}'?", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", true, true, true)]
    [InlineData("Editable='True'", false, true, false)]
    [InlineData("Editable='False'", false, false, true)]
    [InlineData("IsReadOnly='True'", false, false, true)]
    [InlineData("Format='N2'", false, false, false)]
    [InlineData("Editor='{StaticResource Template}'", false, false, false)]
    public void Completion_respects_explicit_editability(string flag, bool editable, bool editor, bool format)
    {
        var fixture = Prepare($"<Column Bind='Name' {flag} />");
        var caret = fixture.Input.Text.IndexOf("/>", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: true);
        Assert.NotNull(completion);
        Assert.Equal(editable, completion.Members.Contains("Editable"));
        Assert.Equal(editor, completion.Members.Contains("Editor"));
        Assert.Equal(format, completion.Members.Contains("Format"));
    }

    [Fact]
    public void Editable_columns_support_csharp9_single_digit_offset_fractions_and_unmodified_f4()
    {
        var fixture = Prepare("""
            <Column Bind="Address.City" Editable="True"/>
            <Column Bind="Phase" Editable="True"/>
            <Column Bind="Address.State" Editable="True"/>
            <tx:Column Bind="Quantity" Editable="True" Format="N2"/>
            <Column Bind="Timestamp" Editable="True" Format="yyyy-MM-dd"/>
            <Column Bind="Received" Editable="True"/>
            <Column Bind="Duration" Editable="True"/>
            """);
        fixture.AssertSuccess(7);
        Assert.Contains("yyyy-MM-dd H:mm:ss.FFFFFFF zzz", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("ModifierKeys.None", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var parse9 = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "Editable9_" + Guid.NewGuid().ToString("N"),
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)));
    }

    [Fact]
    public void Formatted_columns_wire_clipboard_formatting_and_respect_explicit_clipboard_binding()
    {
        var fixture = Prepare("""
            <Column Bind="Date" Format="yyyy-MM-dd"/>
            <Column Bind="Timestamp" Editable="True" Format="yyyy-MM-dd"/>
            <Column Bind="Code" Format="D4" ClipboardContentBinding="{Binding Code}"/>
            <Column Bind="Code" Format="D4" ClipboardContentBinding="{tx:Bind Name, Mode=OneTime}"/>
            """);
        fixture.AssertSuccess(5);
        var columns = Columns(fixture);
        XNamespace wpf = NativeTestSchema.Presentation;
        Assert.Equal(wpf + "DataGridTextColumn", columns[0].Name);
        Assert.Equal("{Binding Code}", (string?)columns[2].Attribute("ClipboardContentBinding"));
        Assert.Contains("__WXSG_Binding_", (string?)columns[3].Attribute("ClipboardContentBinding"));
        Assert.Contains("__WXSG_Format_", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Prepare("""<Column Bind="Code" Format="D4" ClipboardContentBinding="{tx:Bind Missing, Mode=OneTime}"/>""").AssertFailure("TX0215");
    }
}

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Tall_rows_center_generated_checkboxes_and_keep_the_stock_checkbox_interaction()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <DataGrid ItemsSource="{Bind Rows}" RowHeight="52" CanUserAddRows="False" ShowValidation="True">
                <DataGrid.Columns>
                  <Column Bind="Approved"/>
                  <Column Bind="Approved" Editable="True"/>
                  <Column Bind="Verified" Editable="True"/>
                  <DataGridCheckBoxColumn Binding="{Binding Approved}">
                    <DataGridCheckBoxColumn.ElementStyle>
                      <Style TargetType="CheckBox"><Setter Property="VerticalAlignment" Value="Top"/></Style>
                    </DataGridCheckBoxColumn.ElementStyle>
                    <DataGridCheckBoxColumn.EditingElementStyle>
                      <Style TargetType="CheckBox"><Setter Property="VerticalAlignment" Value="Bottom"/></Style>
                    </DataGridCheckBoxColumn.EditingElementStyle>
                  </DataGridCheckBoxColumn>
                </DataGrid.Columns>
              </DataGrid>
              <DataGrid ItemsSource="{Bind Rows}" RowHeight="52" CanUserAddRows="False"
                        wx:DataGrid.Columns="Approved,Verified"/>
            </StackPanel>
            """, dataType: "local:FlagsModel", implicitProperties: true, implicitExtensions: true, extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class FlagsModel : Model { public FlagsRow[] Rows { get; } = [new()]; }
            public sealed class FlagsRow : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                public bool Approved { get; set; } = true;
                public bool? Verified { get; set; }
            }
            """);
        fixture.AssertSuccess(7);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FlagsModel", true)!);
            using var host = new HwndSource(new HwndSourceParameters("TallCheckboxes") { WindowStyle = 0, Width = 640, Height = 260 })
                { RootVisual = view };
            var panel = (StackPanel)view.Content;
            var grid = (DataGrid)panel.Children[0];
            var list = (DataGrid)panel.Children[1];
            view.Measure(new Size(640, 260));
            view.Arrange(new Rect(0, 0, 640, 260));
            Pump();
            Assert.Equal(4, grid.Columns.Count);
            Assert.Equal(2, list.Columns.Count);
            foreach (var column in list.Columns)
                Centered(Assert.IsType<CheckBox>(column.GetCellContent(list.Items[0])));
            var row = grid.Items[0];
            for (int i = 0; i < grid.Columns.Count; i++)
            {
                var column = grid.Columns[i];
                var display = Assert.IsType<CheckBox>(column.GetCellContent(row));
                if (i == 3) Assert.Equal(VerticalAlignment.Top, display.VerticalAlignment);
                else
                {
                    Centered(display);
                    Assert.False(display.IsHitTestVisible);
                    Assert.False(display.Focusable);
                    Assert.Equal(i == 2, display.IsThreeState);
                    Assert.Equal(i == 2 ? null : (bool?)true, display.IsChecked);
                }
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Pump();
                if (i == 0) { Assert.False(grid.BeginEdit()); continue; }
                Assert.True(grid.BeginEdit());
                Pump();
                var editor = Assert.IsType<CheckBox>(column.GetCellContent(row));
                if (i == 3) Assert.Equal(VerticalAlignment.Bottom, editor.VerticalAlignment);
                else
                {
                    Centered(editor);
                    Assert.True(editor.IsHitTestVisible);
                    Assert.True(editor.Focusable);
                    Assert.Equal(i == 2, editor.IsThreeState);
                    Assert.Contains(editor.Style.Triggers.OfType<Trigger>(), trigger => trigger.Property == Validation.HasErrorProperty);
                }
                Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
                Pump();
            }

            void Pump()
            {
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                view.UpdateLayout();
            }
            static void Centered(CheckBox box)
            {
                DependencyObject ancestor = box;
                while (ancestor is not DataGridCell) ancestor = VisualTreeHelper.GetParent(ancestor);
                var cell = (DataGridCell)ancestor;
                Assert.InRange(cell.ActualHeight, 49, 55);
                Assert.InRange(box.ActualHeight, 1, cell.ActualHeight - 8);
                var center = box.TranslatePoint(new Point(0, box.ActualHeight / 2), cell);
                Assert.InRange(center.Y - cell.ActualHeight / 2, -2, 2);
            }
        });
    }

    [Fact]
    public void Tall_rows_center_generated_column_labels_and_editor_text_without_restyling_custom_content()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <DataGrid ItemsSource="{Bind Rows}" RowHeight="52" FontSize="13" Language="en-US"
                          CanUserAddRows="False" ShowValidation="True">
                    <DataGrid.Resources>
                        <local:DepartmentList x:Key="Choices"/>
                        <DataTemplate x:Key="BottomEditor">
                            <TextBox Text="{Binding Label}" VerticalAlignment="Bottom"/>
                        </DataTemplate>
                    </DataGrid.Resources>
                    <DataGrid.Columns>
                        <Column Bind="Label" Editable="True"/>
                        <Column Bind="Level" Editable="True"/>
                        <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
                        <Column Bind="DepartmentId" Editable="True" Format="N2"/>
                        <Column Bind="Due" Editable="True" Format="yyyy-MM-dd"/>
                        <Column Bind="Label" Editor="{StaticResource BottomEditor}"/>
                        <Column Bind="DepartmentId" Lookup="{StaticResource Choices}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
                        <Column Bind="DepartmentId" Lookup="{StaticResource Choices}" SelectedValuePath="Id" DisplayMemberPath="Name"
                                IsReadOnly="True"/>
                        <DataGridTextColumn Binding="{Binding Label}">
                            <DataGridTextColumn.ElementStyle>
                                <Style TargetType="TextBlock"><Setter Property="VerticalAlignment" Value="Top"/></Style>
                            </DataGridTextColumn.ElementStyle>
                            <DataGridTextColumn.EditingElementStyle>
                                <Style TargetType="TextBox"><Setter Property="VerticalContentAlignment" Value="Bottom"/></Style>
                            </DataGridTextColumn.EditingElementStyle>
                        </DataGridTextColumn>
                    </DataGrid.Columns>
                </DataGrid>
                <DataGrid ItemsSource="{Bind Rows}" RowHeight="52" CanUserAddRows="False"
                          wx:DataGrid.Columns="Label,DepartmentId" />
            </StackPanel>
            """, dataType: "local:DirectoryModel", implicitProperties: true, implicitExtensions: true, extraSource: LookupSource);
        fixture.AssertSuccess(13);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var panel = Assert.IsType<StackPanel>(view.Content);
            var grid = Assert.IsType<DataGrid>(panel.Children[0]);
            var list = Assert.IsType<DataGrid>(panel.Children[1]);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            ((System.Collections.IList)grid.Resources["Choices"]).Add((object)model.Departments[0]);
            model.Rows[0].Label = "Camera";
            model.Rows[0].Due = new DateOnly(2027, 5, 13);
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("TallRows") { WindowStyle = 0, Width = 920, Height = 320 })
                { RootVisual = view };
            view.Measure(new Size(920, 320));
            view.Arrange(new Rect(0, 0, 920, 320));
            Pump();
            var row = grid.Items[0];
            string[] labels = ["Camera", "Standard", "Finance", "1.00", "2027-05-13", "Camera", "Finance", "Finance"];
            for (int i = 0; i < labels.Length; i++)
            {
                var label = Content<TextBlock>(i);
                Assert.Equal(labels[i], label.Text);
                Assert.True(label.ActualWidth > 0);
                // A stretched TextBlock can be centered while its text is still at the top.
                Assert.InRange(label.ActualHeight, 1, grid.RowHeight - 8);
                Assert.InRange(Offset(label, label.ActualHeight / 2), -3, 3);
            }
            var stock = Content<TextBlock>(labels.Length);
            Assert.True(Offset(stock, stock.ActualHeight / 2) < -8);
            Assert.Equal(2, list.Columns.Count);
            foreach (var column in list.Columns)
            {
                var label = Assert.IsType<TextBlock>(column.GetCellContent(row));
                Assert.InRange(label.ActualHeight, 1, list.RowHeight - 8);
                Assert.InRange(Offset(label, label.ActualHeight / 2), -3, 3);
            }

            for (int i = 0; i < grid.Columns.Count; i++)
            {
                grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[i]);
                Pump();
                if (i == 7)
                {
                    Assert.False(grid.BeginEdit());
                    continue;
                }
                Assert.True(grid.BeginEdit());
                Pump();
                if (i is 1 or 2 or 6)
                {
                    var choice = Content<ComboBox>(i);
                    var selected = Assert.Single(VisualsOfType<TextBlock>(choice), text => text.Text == labels[i]);
                    Assert.InRange(selected.ActualHeight, 1, grid.RowHeight - 8);
                    Assert.InRange(Offset(selected, selected.ActualHeight / 2), -3, 3);
                }
                else if (i == 5)
                {
                    var custom = Content<TextBox>(i);
                    Assert.True(Offset(custom, custom.ActualHeight / 2) > 8);
                }
                else if (i == labels.Length)
                {
                    var original = Content<TextBox>(i);
                    var caret = original.GetRectFromCharacterIndex(0);
                    Assert.True(caret.Height > 0);
                    Assert.True(Offset(original, caret.Top + caret.Height / 2) > 8);
                }
                else
                {
                    var editor = Content<TextBox>(i);
                    Assert.True(editor.Focusable && !editor.AcceptsTab && !editor.AcceptsReturn);
                    Assert.InRange(editor.ActualHeight, grid.RowHeight - 6, grid.RowHeight + 2);
                    var caret = editor.GetRectFromCharacterIndex(0);
                    Assert.True(caret.Height > 0);
                    Assert.InRange(Offset(editor, caret.Top + caret.Height / 2), -3, 3);
                    if (i == 3)
                    {
                        editor.SetCurrentValue(TextBox.TextProperty, "invalid");
                        Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
                        Pump();
                        Assert.True(Validation.GetHasError(editor));
                        Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetHelpText(editor)));
                    }
                }
                Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
                Pump();
            }

            T Content<T>(int index) where T : FrameworkElement =>
                Assert.Single(VisualsOfType<T>(grid.Columns[index].GetCellContent(row)));

            double Offset(FrameworkElement element, double y)
            {
                DependencyObject cell = element;
                while (cell is not DataGridCell) cell = VisualTreeHelper.GetParent(cell);
                var height = ((DataGridCell)cell).ActualHeight;
                Assert.InRange(height, grid.RowHeight - 3, grid.RowHeight + 3);
                return element.TranslatePoint(new Point(0, y), (DataGridCell)cell).Y - height / 2;
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    private static IEnumerable<T> VisualsOfType<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T item) yield return item;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in VisualsOfType<T>(VisualTreeHelper.GetChild(parent, i)))
                yield return child;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Editable_numeric_formats_preserve_precision_in_the_editor_and_respect_clipboard_overrides(bool direct)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False" Language="de-DE">
                <Column Bind="Amount" Editable="True" Format="N2" Summary="Sum"/>
                <Column Bind="Units" IsReadOnly="False" Format="#,##0 'kg'" ClipboardContentBinding="{Binding Units}"/>
                <Column Bind="Rate" Editable="True" Format="F2" ClipboardContentBinding="{Bind Note, Mode=OneTime}"/>
                <Column Bind="Weight" Editable="True" Format="N2"/>
            </DataGrid>
            """, dataType: "local:Ledger", implicitProperties: true, implicitExtensions: true, directBindings: direct,
            extraSource: """
            namespace NativePrepareFixture;
            public sealed class Ledger : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
                public Invoice[] Rows { get; } = [new(), new() { Amount = 5.006m }];
            }
            public sealed class Invoice
            {
                public decimal Amount { get; set; } = 1234.56789m;
                public int Units { get; set; } = 12000;
                public double Rate { get; set; } = 1.2345678901234567;
                public float? Weight { get; set; } = 0.1f;
                public string Note { get; set; } = "Ledger note";
            }
            """);
        fixture.AssertSuccess(6);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Ledger", true)!);
            var grid = Assert.IsType<DataGrid>(view.Content);
            using var host = new HwndSource(new HwndSourceParameters("FormattedNumbers") { WindowStyle = 0, Width = 620, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(620, 180));
            view.Arrange(new Rect(0, 0, 620, 180));
            Pump();
            var row = grid.Items[0];
            dynamic invoice = row;

            // Sum the underlying values. Adding the rounded displays would give 1.239,58.
            CheckAmount("1.234,57", "1.239,57");
            Begin(0, "1234,56789");
            Commit();
            Assert.Equal(1234.56789m, (decimal)invoice.Amount);
            Begin(0, "1234,56789").SetCurrentValue(TextBox.TextProperty, "999,99");
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            Pump();
            Assert.Equal(1234.56789m, (decimal)invoice.Amount);
            CheckAmount("1.234,57", "1.239,57");
            Begin(0, "1234,56789").SetCurrentValue(TextBox.TextProperty, "2356,78543");
            Commit();
            Assert.Equal(2356.78543m, (decimal)invoice.Amount);
            CheckAmount("2.356,79", "2.361,79");

            Assert.Equal("12.000 kg", Display(1));
            Begin(1, "12000").SetCurrentValue(TextBox.TextProperty, "42");
            Commit();
            Assert.Equal(42, (int)invoice.Units);
            Assert.Equal("42 kg", Display(1));
            Assert.Equal(42, grid.Columns[1].OnCopyingCellClipboardContent(row));

            Assert.Equal("1,23", Display(2));
            Begin(2, "1,2345678901234567");
            Commit();
            Assert.Equal(1.2345678901234567, (double)invoice.Rate);
            Assert.Equal("Ledger note", grid.Columns[2].OnCopyingCellClipboardContent(row));

            invoice.Rate = 0.1d;
            Begin(2, "0,1").SetCurrentValue(TextBox.TextProperty, "0,2");
            Commit();
            Assert.Equal(0.2d, (double)invoice.Rate);
            var invalid = Begin(2, "0,2");
            invalid.SetCurrentValue(TextBox.TextProperty, "bad");
            Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.True(Validation.GetHasError(invalid));
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            Pump();
            Assert.Equal(0.2d, (double)invoice.Rate);
            Begin(3, "0,1").SetCurrentValue(TextBox.TextProperty, "");
            Commit();
            Assert.Null((float?)invoice.Weight);
            Begin(3, "").SetCurrentValue(TextBox.TextProperty, "1,2345678");
            Commit();
            Assert.Equal(1.2345678f, (float)invoice.Weight);

            string Display(int index) => Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent(row)).Text;

            void CheckAmount(string display, string total)
            {
                Assert.Equal(display, Display(0));
                Assert.Equal(display, grid.Columns[0].OnCopyingCellClipboardContent(row));
                Assert.Contains(total, VisualsOfType<TextBlock>(grid).Select(text => text.Text));
            }

            TextBox Begin(int index, string expected)
            {
                grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[index]);
                Pump();
                Assert.True(grid.BeginEdit());
                Pump();
                var editor = Assert.IsAssignableFrom<TextBox>(grid.Columns[index].GetCellContent(row));
                Assert.Equal(expected, editor.Text);
                return editor;
            }

            void Commit()
            {
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
                Pump();
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("Format='N2'")]
    public void Editable_nullable_numeric_column_uses_grid_language_validates_range_and_clears_without_leaking_edits(string format)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <DataGrid wx:DataGrid.RowType="local:Invoice" CanUserAddRows="False" Language="de-DE" ShowValidation="True">
                <Column Bind="Details.Amount" Editable="True" {format} />
            </DataGrid>
            """, implicitProperties: true, extraSource: """
            namespace NativePrepareFixture;
            public sealed class Cost { public decimal? Amount { get; set; } = 12.5m; }
            public sealed class Invoice { public Cost Details { get; } = new Cost(); }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var rowType = assembly.GetType("NativePrepareFixture.Invoice", true)!;
            dynamic first = Activator.CreateInstance(rowType)!;
            dynamic second = Activator.CreateInstance(rowType)!;
            grid.ItemsSource = new[] { (object)first, (object)second };
            using var host = new HwndSource(new HwndSourceParameters("Numeric") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));
            Pump();

            Edit((object)first, "245,75");
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Pump();
            Assert.Equal(245.75m, (decimal)first.Details.Amount);
            var invalid = Edit((object)first, "79228162514264337593543950336");
            Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Pump();
            Assert.True(Validation.GetHasError(invalid));
            Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetHelpText(invalid)));
            Assert.Equal(245.75m, (decimal)first.Details.Amount);
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            Pump();
            var next = Edit((object)second, "");
            Assert.False(Validation.GetHasError(next));
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true),
                string.Join(" | ", Validation.GetErrors(next).Select(e => e.ErrorContent)));
            Pump();
            Assert.Null((object?)second.Details.Amount);
            Assert.Empty(Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent((object)second)).Text);
            Assert.Equal(245.75m, (decimal)first.Details.Amount);

            TextBox Edit(object row, string text)
            {
                grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]);
                Pump();
                Assert.True(grid.BeginEdit());
                Pump();
                var box = Assert.IsAssignableFrom<TextBox>(grid.Columns[0].GetCellContent(row));
                box.SetCurrentValue(TextBox.TextProperty, text);
                return box;
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Fact]
    public void Editable_timestamp_preserves_the_offset_until_an_explicit_zone_is_entered()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid wx:DataGrid.RowType="local:Shipment" CanUserAddRows="False">
                <Column Bind="Received" Editable="True"/>
            </DataGrid>
            """, implicitProperties: true, extraSource: """
            namespace NativePrepareFixture;
            public sealed class Shipment { public System.DateTimeOffset? Received { get; set; } }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic row = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Shipment", true)!)!;
            var east = TimeSpan.FromMinutes(345);
            var west = TimeSpan.FromMinutes(-210);
            var original = new DateTimeOffset(2028, 2, 28, 9, 32, 17, east).AddTicks(5);
            row.Received = original;
            grid.ItemsSource = new[] { (object)row };
            using var host = new HwndSource(new HwndSourceParameters("Timestamp") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));
            grid.CurrentCell = new DataGridCellInfo((object)row, grid.Columns[0]);
            Pump();

            Commit("2028-02-29", original.AddDays(1));
            Commit("2028-02-29 10:42", new DateTimeOffset(2028, 2, 29, 10, 42, 0, east));
            Reject("0001-01-01 00:00");
            Commit("2028-03-01 07:45 -03:30", new DateTimeOffset(2028, 3, 1, 7, 45, 0, west));
            Commit("2028-03-01T15:47:45.0000009", new DateTimeOffset(2028, 3, 1, 15, 47, 45, west).AddTicks(9));
            Reject("9999-12-31T23:59");
            Commit("2028-03-01T18:30Z", new DateTimeOffset(2028, 3, 1, 18, 30, 0, TimeSpan.Zero));
            Commit("", null);
            Commit("2028-03-02", new DateTimeOffset(new DateTime(2028, 3, 2)));

            TextBox Edit(string text)
            {
                Assert.True(grid.BeginEdit());
                Pump();
                var box = Assert.IsType<TextBox>(grid.Columns[0].GetCellContent((object)row));
                box.SetCurrentValue(TextBox.TextProperty, text);
                return box;
            }

            void Commit(string text, DateTimeOffset? expected)
            {
                Edit(text);
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true), text);
                Pump();
                if (expected.HasValue) Assert.True(((DateTimeOffset)row.Received).EqualsExact(expected.Value), text);
                else Assert.Null((object?)row.Received);
            }

            void Reject(string text)
            {
                var before = (DateTimeOffset)row.Received;
                var box = Edit(text);
                Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
                Assert.True(Validation.GetHasError(box));
                Assert.True(((DateTimeOffset)row.Received).EqualsExact(before));
                Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
                Pump();
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }
}
