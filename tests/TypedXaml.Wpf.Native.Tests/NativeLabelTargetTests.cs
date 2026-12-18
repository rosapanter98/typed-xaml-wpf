using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeLabelTargetTests
{
    private const string TypedNamespace = "xmlns:tx=\"urn:typed-xaml\"";
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Theory]
    [InlineData("Name")]
    [InlineData("x:Name")]
    public void A_forward_reference_lowers_to_stock_WPF_without_any_generated_code(string name)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <Label Content="_Equipment" tx:Label.For="EquipmentField" />
              <TextBox {{name}}="EquipmentField" />
              <Label Target="{Binding ElementName=EquipmentField}" />
            </StackPanel>
            """, dataType: null, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var labels = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Label").ToArray();
        Assert.Equal(2, labels.Length);
        Assert.All(labels, label => Assert.Equal("{Binding ElementName=EquipmentField}", (string?)label.Attribute("Target")));
        Assert.Equal("_Equipment", (string?)labels[0].Attribute("Content"));
        Assert.Null(labels[0].Attribute(XName.Get("Label.For", "urn:typed-xaml")));
    }

    [Fact]
    public void A_prefixed_label_uses_the_WPF_binding_when_the_default_namespace_is_different()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <TextBox x:Name="Field" />
              <p:Label xmlns="urn:other" tx:Label.For="Field" />
            </StackPanel>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var label = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Label").Single();
        var markup = (string)label.Attribute("Target")!;
        Assert.EndsWith(":Binding ElementName=Field}", markup, StringComparison.Ordinal);
        Assert.Equal(Wpf, label.GetNamespaceOfPrefix(markup.Substring(1, markup.IndexOf(':') - 1)));
    }

    [Theory]
    [InlineData("<Label tx:Label.For='Typo' />")]
    [InlineData("<Label tx:Label.For='{Binding Name}' />")]
    [InlineData("<Label tx:Label.For='Field' Target='{Binding ElementName=Field}' />")]
    [InlineData("<Label tx:Label.For='Field'><Label.Target><Button /></Label.Target></Label>")]
    [InlineData("<Label><tx:Label.For>Field</tx:Label.For></Label>")]
    [InlineData("<TextBlock tx:Label.For='Field' />")]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition x:Name='Row' /></Grid.RowDefinitions><Label tx:Label.For='Row' /></Grid>")]
    [InlineData("<Label tx:Label.For='Other' /><ContentControl><ContentControl.ContentTemplate><DataTemplate><TextBox x:Name='Other' /></DataTemplate></ContentControl.ContentTemplate></ContentControl>")]
    [InlineData("<ContentControl><ContentControl.ContentTemplate><DataTemplate><Label tx:Label.For='Field' /></DataTemplate></ContentControl.ContentTemplate></ContentControl>")]
    public void Invalid_targets_conflicts_and_unrelated_namescopes_report_the_authored_markup(string body)
    {
        var fixture = NativeTestSchema.Prepare("<StackPanel><TextBox x:Name='Field' />" + body + "</StackPanel>",
            declarations: TypedNamespace);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.Line == 2 &&
            d.FilePath == fixture.Input.FilePath && d.Message.Contains("Label.For", StringComparison.Ordinal));
    }
}
