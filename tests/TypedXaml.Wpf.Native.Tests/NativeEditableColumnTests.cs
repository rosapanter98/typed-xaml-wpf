using System;
using System.Linq;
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
    [InlineData("Editable='True'", "Format")]
    [InlineData("Format='yyyy-MM-dd'", "Editable")]
    public void Date_display_format_and_editability_are_available_together(string flag, string option)
    {
        var fixture = Prepare($"<Column Bind='Date' {flag} />");
        var caret = fixture.Input.Text.IndexOf("/>", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: true);
        Assert.NotNull(completion);
        Assert.Contains(option, completion.Members);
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
            <Column Bind="Timestamp" Editable="True" Format="yyyy-MM-dd"/>
            <Column Bind="Received" Editable="True"/>
            <Column Bind="Duration" Editable="True"/>
            """);
        fixture.AssertSuccess(6);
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
