using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfValidationBindingTests
{
    private const string Model = """
        namespace NativePrepareFixture;
        public interface IForm : System.ComponentModel.INotifyDataErrorInfo
        {
            string Email { get; }
        }

        public sealed class Form : IForm
        {
            public string Email { get; set; } = "";
            public string Password { private get; set; } = "";
            public static string StaticValue => "";
            bool System.ComponentModel.INotifyDataErrorInfo.HasErrors => false;
            System.Collections.IEnumerable System.ComponentModel.INotifyDataErrorInfo.GetErrors(string? propertyName)
                => System.Array.Empty<object>();
            event System.EventHandler<System.ComponentModel.DataErrorsChangedEventArgs>?
                System.ComponentModel.INotifyDataErrorInfo.ErrorsChanged
            { add { } remove { } }
        }
        """;

    [Fact]
    public void A_field_can_drive_error_visibility_and_save_state_without_model_validation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox x:Name="QuantityField" />
              <TextBlock Visibility="{wx:Visible HasError(QuantityField)}" />
              <TextBlock Visibility="{wx:Visible HasError(QuantityField), Hidden=True}" />
              <Button IsEnabled="{wx:Not HasError(QuantityField)}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_FormValidation", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Grid")]
    [InlineData("StackPanel")]
    [InlineData("Border")]
    [InlineData("GroupBox")]
    public void A_named_container_can_guard_a_form_with_anonymous_fields(string container)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <{{container}} x:Name="EditorForm"><TextBox Text="{Binding Quantity}" /></{{container}}>
              <TextBlock Visibility="{wx:Visible HasError(EditorForm), Hidden=True}" />
              <Button IsEnabled="{wx:Not HasError(Element), ElementName=EditorForm, FallbackValue=False}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("__WXSG_FormValidation", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("NotifyOnValidationError", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Model_validation_wins_a_name_collision_unless_the_field_is_explicit()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox x:Name="Email" />
              <TextBlock Visibility="{wx:Visible HasError(Email)}" />
              <TextBlock Visibility="{wx:Visible HasError(Element), ElementName=Email}" />
              <Button IsEnabled="{wx:Not HasError(Element), ElementName=Email}" />
            </StackPanel>
            """, dataType: "local:Form", extraSource: Model);
        fixture.AssertSuccess(3);
    }

    [Fact]
    public void Model_rename_leaves_the_same_named_field_alone()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox x:Name="Email" />
              <TextBlock Text="{wx:Error Email}" Visibility="{wx:Visible HasError(Email)}" />
              <Button IsEnabled="{wx:Not HasError(Email)}" />
              <Button IsEnabled="{wx:Not HasError(Element), ElementName=Email}" />
            </StackPanel>
            """, dataType: "local:Form", extraSource: Model);
        fixture.AssertSuccess(4);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(3, references.Length);
        var text = fixture.Input.Text;
        foreach (var reference in references.Reverse())
        {
            Assert.Equal("Email", reference.Property.Name);
            text = text.Remove(reference.Span.Start, reference.Span.Length).Insert(reference.Span.Start, "Address");
        }
        Assert.Equal(fixture.Input.Text.Replace("Error Email", "Error Address", StringComparison.Ordinal)
            .Replace("HasError(Email)", "HasError(Address)", StringComparison.Ordinal), text);
    }

    [Theory]
    [InlineData("Text", "{wx:Not HasError(Field)}")]
    [InlineData("Visibility", "{wx:Visible HasError(Missing)}")]
    [InlineData("Visibility", "{wx:Visible HasError(Field), ElementName=Field}")]
    [InlineData("Visibility", "{wx:Visible HasError(Element), ElementName=Missing}")]
    [InlineData("Visibility", "{wx:Visible HasError(Field.Text)}")]
    [InlineData("IsEnabled", "{wx:Not HasError(Field, Field)}")]
    public void Invalid_control_validation_is_a_compile_error(string target, string value)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <StackPanel>
              <TextBox x:Name="Field" />
              <TextBlock {target}="{value}" />
            </StackPanel>
            """);
        fixture.AssertFailure("TX0201");
    }

    [Theory]
    [InlineData("local:Form")]
    [InlineData("local:IForm")]
    public void Native_wires_error_text_and_visibility_to_the_typed_source(string dataType)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Error Email}" Visibility="{wx:Visible HasError(Email)}" />
              <TextBlock Text="{wx:Error Path=Email, FallbackValue=Unavailable}"
                         Visibility="{wx:Visible HasError(Email), Hidden=True}" />
            </StackPanel>
            """, dataType: dataType, extraSource: Model);
        fixture.AssertSuccess(4);
        Assert.DoesNotContain("{wx:Error", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("HasError(", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Unavailable", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Text", "{wx:Error Emali}", "local:Form")]
    [InlineData("Visibility", "{wx:Visible HasError(Emali)}", "local:Form")]
    [InlineData("Text", "{wx:Error Password}", "local:Form")]
    [InlineData("Text", "{wx:Error StaticValue}", "local:Form")]
    [InlineData("Text", "{wx:Error Email.Length}", "local:Form")]
    [InlineData("Text", "{wx:Error Email}", "local:Model")]
    [InlineData("Text", "{wx:Error Email, ElementName=Another}", "local:Form")]
    [InlineData("Text", "{wx:Visible HasError(Email)}", "local:Form")]
    [InlineData("Visibility", "{wx:Error Email}", "local:Form")]
    public void Invalid_validation_checks_point_to_the_authored_attribute(string property, string markup, string dataType)
    {
        var fixture = NativeTestSchema.Prepare($"""<TextBlock {property}="{markup}" />""",
            dataType: dataType, extraSource: Model);
        fixture.AssertFailure("TX0201");
        XNamespace wpf = NativeTestSchema.Presentation;
        var attribute = (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(wpf + "TextBlock").Single().Attribute(property)!;
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, finding => finding.Id == "TX0201");
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal(attribute.LineNumber, diagnostic.Line);
        Assert.Equal(attribute.LinePosition, diagnostic.Column);
    }
}
