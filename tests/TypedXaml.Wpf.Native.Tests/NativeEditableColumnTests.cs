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
        public sealed class Row
        {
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
}
