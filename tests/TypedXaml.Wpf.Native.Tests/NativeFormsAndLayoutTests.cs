using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormsAndLayoutTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Theory]
    [InlineData("Columns", "Spacing", "AutoRows", "Label", "ShowValidation")]
    [InlineData("wx:Grid.Columns", "wx:Grid.Spacing", "wx:Grid.AutoRows", "wx:TextBox.Label", "wx:TextBox.ShowValidation")]
    public void Static_forms_need_no_generated_helpers(string columns, string gap, string auto, string label, string show)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid {{columns}}="*,*" {{auto}}="Auto" {{gap}}="8">
              <TextBox x:Name="__txField1" {{label}}="_Asset" />
              <TextBox {{label}}="Borrower" {{show}}="True" />
              <Button />
            </Grid>
            """, dataType: null, implicitProperties: true);
        fixture.AssertSuccess(0);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Grid").Single();
        Assert.Equal(3, grid.Descendants(Wpf + "ColumnDefinition").Count());
        Assert.Equal(3, grid.Descendants(Wpf + "RowDefinition").Count());
        Assert.Equal("2", (string?)grid.Element(Wpf + "Button")!.Attribute("Grid.Row"));
        var field = grid.Elements(Wpf + "StackPanel").Last();
        Assert.Equal("2", (string?)field.Attribute("Grid.Column"));
        Assert.Equal("__txField2", (string?)field.Element(Wpf + "TextBox")!.Attribute("Name"));
        Assert.Contains("__txField2", (string?)field.Element(Wpf + "Label")!.Attribute("Target"));
        Assert.Single(field.Descendants(Wpf + "DataTrigger"));
    }

    [Theory]
    [InlineData("<Grid Columns='*,*' StackBelow='400'><TextBox/><TextBox/></Grid>", "StackBelow", "Shortcut")]
    [InlineData("<Button wx:Button.Shortcut='Ctrl+S' Command='{Binding Save}'/>", "Shortcut", "StackBelow")]
    public void Only_requested_behaviors_are_emitted(string body, string included, string absent)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        Assert.Contains(included + "Property", fixture.Result.GeneratedSource);
        Assert.DoesNotContain(absent + "Property", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("", "1")]
    [InlineData("Spacing='8'", "2")]
    public void Wrapped_fields_keep_property_element_placement_and_resource_scope(string spacing, string position)
    {
        var fixture = NativeTestSchema.Prepare($$$"""
            <Grid Rows="Auto,Auto" Columns="*,*" {{{spacing}}}>
              <Button/>
              <TextBox Label="{StaticResource {x:Static k:Keys.Caption}}" xmlns:k="clr-namespace:Captions">
                <Grid.Row>1</Grid.Row>
                <Grid.Column>1</Grid.Column>
                <TextBox.Margin>4</TextBox.Margin>
              </TextBox>
            </Grid>
            """, dataType: null, implicitProperties: true, extraSource: """
                namespace NativePrepareFixture { public partial class View { public string __txField1 = ""; } }
                namespace Captions { public class Keys { public const string Caption = "Equipment"; } }
                """);
        fixture.AssertSuccess(0);
        var field = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "StackPanel").Single();
        Assert.Equal(position, field.Element(Wpf + "Grid.Row")!.Value);
        Assert.Equal(position, field.Element(Wpf + "Grid.Column")!.Value);
        Assert.Equal("4", field.Element(Wpf + "StackPanel.Margin")!.Value);
        Assert.Equal("__txField2", (string?)field.Element(Wpf + "TextBox")!.Attribute("Name"));
        Assert.Equal("clr-namespace:Captions", field.Element(Wpf + "Label")!.GetNamespaceOfPrefix("k")?.NamespaceName);
    }

    [Theory]
    [InlineData("<Grid AutoRows='True'/>")]
    [InlineData("<Grid AutoRows='Auto' Rows='*'/>")]
    [InlineData("<Grid AutoRows='Auto'><Border Grid.Row='1'/></Grid>")]
    [InlineData("<Grid Columns='*,*' StackBelow='0'/>")]
    [InlineData("<Grid StackBelow='500'/>")]
    [InlineData("<Grid Spacing='6' RowSpacing='5'/>")]
    [InlineData("<TextBox Label=' '/>")]
    [InlineData("<TextBox ShowValidation='Yes'/>")]
    [InlineData("<Button Shortcut='F5'/>")]
    [InlineData("<Button Shortcut='Alt+Banana' Command='{Binding Save}'/>")]
    [InlineData("<Button Shortcut='S' Command='{Binding Save}'/>")]
    [InlineData("<Button Shortcut='Ctrl+LeftCtrl' Command='{Binding Save}'/>")]
    [InlineData("<Button Shortcut='Alt+RightAlt' Command='{Binding Save}'/>")]
    [InlineData("<Button Shortcut='Ctrl+LWin' Command='{Binding Save}'/>")]
    public void Invalid_directives_fail_during_preparation(string body)
        => NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true).AssertFailure("TX0218");
}
