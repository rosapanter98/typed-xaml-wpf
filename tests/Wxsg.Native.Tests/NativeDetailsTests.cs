using System;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDetailsTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private const string Model = """
        namespace NativePrepareFixture;
        public sealed class Ledger : Model { public Loan[] Loans => []; }
        public sealed class Loan : Model
        {
            public string Borrower => "";
            public bool IsOverdue => false;
        }
        """;
    private const string List = """<ListBox x:Name="Master" ItemsSource="{wx:Bind Loans}"/>""";
    private const string Detail = """
        <ContentControl DetailOf="Master" EmptyText="Pick a loan">
          <TextBlock x:Name="BorrowerLabel" Text="{wx:Bind Borrower}">
            <When Condition="IsOverdue" FontWeight="Bold"/>
          </TextBlock>
        </ContentControl>
        """;

    private static NativeFixture Prepare(string body, bool compact = true) =>
        NativeTestSchema.Prepare("<Grid>" + body + "</Grid>", "local:Ledger", extraSource: Model, implicitProperties: compact);

    [Theory]
    [InlineData("ListBox", false)]
    [InlineData("DataGrid", true)]
    [InlineData("ListView", true)]
    [InlineData("ComboBox", false)]
    public void Detail_binds_the_selected_row_in_either_order(string control, bool forward)
    {
        var list = List.Replace("ListBox", control);
        var fixture = Prepare(forward ? Detail + list : list + Detail);
        fixture.AssertSuccess(3);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(xml.Descendants(Wpf + "ContentControl"));
        Assert.Contains("SelectedItem, ElementName=Master", host.Attribute("Content")!.Value);
        var trigger = Assert.Single(host.Descendants(Wpf + "Trigger"));
        Assert.Equal("Content", trigger.Attribute("Property")!.Value);
        Assert.Equal("Pick a loan", Assert.Single(trigger.Descendants(Wpf + "TextBlock")).Attribute("Text")!.Value);
        var condition = Assert.Single(host.Descendants(Wpf + "DataTrigger"));
        Assert.Equal("FontWeight", Assert.Single(condition.Elements(Wpf + "Setter")).Attribute("Property")!.Value);
        Assert.DoesNotContain("DetailOf", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("IsOverdue", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Qualified_forms_work_without_shorthand_and_keep_names_inside_the_template()
    {
        var fixture = Prepare(List + Detail.Replace("DetailOf", "wx:ContentControl.DetailOf")
            .Replace("EmptyText", "wx:ContentControl.EmptyText").Replace("<When", "<wx:When"), false);
        fixture.AssertSuccess(3);
        var design = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(design.Success, string.Join(Environment.NewLine, design.Diagnostics));
        Assert.Contains("Master", design.GeneratedSource);
        Assert.DoesNotContain("BorrowerLabel", design.GeneratedSource);
    }

    [Fact]
    public void Detail_rejects_an_outer_member_at_the_authored_line()
    {
        var fixture = Prepare(List + Detail.Replace("Bind Borrower", "Bind Loans"));
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0215" && d.Line == 3);
    }

    [Fact]
    public void Ordinary_binding_validation_uses_the_same_row_type()
    {
        var fixture = Prepare(List + Detail.Replace("{wx:Bind Borrower}", "{Binding Borrower}"));
        fixture.AssertSuccess(2);
        var diagnostics = WpfBindingPathValidator.ValidateNativeDocument(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, false, TestContext.Current.CancellationToken, fixture.Result);
        Assert.DoesNotContain(diagnostics, entry => entry.Diagnostic.Id == "TX0210");
    }

    [Fact]
    public void Inline_conditions_keep_explicit_base_local_values_and_trigger_order()
    {
        var fixture = Prepare("""
            <TextBlock Style="{StaticResource Base}" Opacity="0.9">
              <When Condition="Flag" Opacity="0.4"/>
              <When Opacity="0.5" Condition="Flag"/>
            </TextBlock>
            """);
        fixture.AssertSuccess(2);
        var label = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "TextBlock"));
        Assert.Equal("0.9", label.Attribute("Opacity")!.Value);
        var style = Assert.Single(label.Descendants(Wpf + "Style"));
        Assert.Equal("{StaticResource Base}", style.Attribute("BasedOn")!.Value);
        Assert.Equal(new[] { "0.4", "0.5" }, style.Descendants(Wpf + "Setter").Select(s => s.Attribute("Value")!.Value));
    }

    [Theory]
    [InlineData("<ContentControl DetailOf='Missing'><TextBlock/></ContentControl>")]
    [InlineData("<ContentControl DetailOf='Master' Content='other'><TextBlock/></ContentControl>")]
    [InlineData("<ContentControl DetailOf='Master'><TextBlock/><Button/></ContentControl>")]
    [InlineData("<ContentControl EmptyText='other'><TextBlock/></ContentControl>")]
    [InlineData("<Button><When Condition='Count' Opacity='0.5'/></Button>")]
    [InlineData("<Button><When Condition='Flag' Opacit='0.5'/></Button>")]
    [InlineData("<Button><When Condition='Flag'/></Button>")]
    [InlineData("<Button Style='{DynamicResource B}'><When Condition='Flag' Opacity='0.5'/></Button>")]
    public void Invalid_details_and_conditions_fail_at_the_declaration(string body)
    {
        var fixture = Prepare(List + "\n" + body);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.Line == 3);
    }

    [Theory]
    [InlineData("Master", "Master", false)]
    [InlineData("Borrower}", "Borrower", false)]
    [InlineData("IsOverdue", "IsOverdue", false)]
    [InlineData("FontWeight", "FontWeight", true)]
    public void Completion_uses_the_correct_receiver(string token, string member, bool attribute)
    {
        var fixture = Prepare(Detail + List);
        var caret = fixture.Input.Text.IndexOf(token, StringComparison.Ordinal) + 2;
        var result = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: attribute);
        Assert.NotNull(result);
        Assert.Contains(member, result.Members);
    }
}
