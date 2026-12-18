using System;
using System.Linq;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeClasslessTemplateExpressionTests
{
    [Theory]
    [InlineData("IsEnabled", "{!Flag}")]
    [InlineData("IsEnabled", "{= !Flag}")]
    [InlineData("Tag", "{wx:Expression 'Count + 1'}")]
    [InlineData("Visibility", "{wx:Expression 'Flag ? Visibility.Visible : Visibility.Collapsed', FallbackValue=Collapsed}")]
    public void Typed_template_lowers_existing_expression_forms_to_one_compilable_factory(string property, string value)
    {
        var fixture = Prepare(Template("<Button " + property + "=\"" + value + "\" />"));
        fixture.AssertSuccess(1);
        Assert.Contains("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("InitializeComponent", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Class=", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Typed_path_and_expression_share_one_dictionary_owner()
    {
        var fixture = Prepare(Template("<TextBlock Text=\"{wx:Bind Name}\" Tag=\"{Count + 1}\" />"));
        fixture.AssertSuccess(2);
        Assert.Contains("__WXSG_ObservedProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Wrong_member_keeps_its_authored_location_and_has_no_generated_output()
    {
        var fixture = Prepare(Template("<Button IsEnabled=\"{wx:Expression '!Missing'}\" />"));
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(d => d.Id == "TX0201"));
        Assert.Contains("Missing", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        var lines = fixture.Input.Text.Split('\n');
        var row = Array.FindIndex(lines, line => line.Contains("IsEnabled=",StringComparison.Ordinal));
        Assert.Equal(row+1,diagnostic.Line);
        Assert.Equal(lines[row].IndexOf("IsEnabled=",StringComparison.Ordinal)+1,diagnostic.Column);
    }

    [Fact]
    public void Invalid_result_type_is_diagnosed_without_output()
    {
        var fixture = Prepare(Template("<Button IsEnabled=\"{Count + 1}\" />"));
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0201" && d.Message.Contains("cannot be assigned",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Border><Border.Tag><Setter Property=\"TextBlock.Text\" Value=\"{wx:Expression Name}\" /></Border.Tag></Border></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\"><Button IsEnabled=\"{!Flag}\" /></DataTemplate>")]
    [InlineData("<ControlTemplate x:Key=\"T\" TargetType=\"Button\"><Button IsEnabled=\"{!Flag}\" /></ControlTemplate>")]
    [InlineData("<Style x:Key=\"T\" TargetType=\"Button\"><Setter Property=\"IsEnabled\" Value=\"{!Flag}\" /></Style>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Button DataContext=\"{Binding Child}\" IsEnabled=\"{!Flag}\" /></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Border><Border.Resources><Button x:Key=\"R\" IsEnabled=\"{!Flag}\" /></Border.Resources></Border></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Button><Button.Style><Style TargetType=\"Button\"><Setter Property=\"IsEnabled\" Value=\"{!Flag}\" /></Style></Button.Style></Button></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><DataGrid><DataGrid.Columns><DataGridTextColumn Header=\"{Name + Name}\" /></DataGrid.Columns></DataGrid></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><ContentControl><ContentControl.ContentTemplate><DataTemplate><Button IsEnabled=\"{!Flag}\" /></DataTemplate></ContentControl.ContentTemplate></ContentControl></DataTemplate>")]
    public void Deferred_dynamic_and_untyped_scopes_remain_rejected(string body)
    {
        var fixture = Prepare(body);
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        Assert.Contains(fixture.Result.Diagnostics,d=>d.IsError);
    }

    private static string Template(string body)
        => "<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\">\n  "+body+"\n</DataTemplate>";

    private static NativeFixture Prepare(string body)
    {
        var schema=NativeTestSchema.Prepare("<TextBlock />");
        var text="<ResourceDictionary xmlns=\""+NativeTestSchema.Presentation+"\" xmlns:x=\""+NativeTestSchema.Xaml
            +"\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\">\n"+body+"\n</ResourceDictionary>";
        var input=new XamlFileInput("E:/TestSpace/wxsg/classless-expressions/Rows.xaml","Resources/Rows.xaml","Page",text);
        var result=new WpfNativeBindingCompiler().PrepareResourceDictionary(input,schema.Compilation,schema.Options,TestContext.Current.CancellationToken);
        return new(schema.Compilation,input,schema.Options,result);
    }
}
