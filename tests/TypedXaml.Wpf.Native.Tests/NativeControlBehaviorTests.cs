using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeControlBehaviorTests
{
    private const string TypedNamespace = "xmlns:tx=\"urn:typed-xaml\"";

    [Theory]
    [InlineData("TextBox", "Placeholder", "Search...", "TextBox")]
    [InlineData("TextBox", "SelectAllOnFocus", "True", "TextBox")]
    [InlineData("Items", "EmptyText", "No loans", "ListBox")]
    [InlineData("Items", "EmptyText", "{DynamicResource Message}", "ItemsControl")]
    [InlineData("Button", "ShowBusy", "True", "Button")]
    [InlineData("Items", "EmptyTemplate", "{StaticResource Empty}", "ListBox")]
    [InlineData("Items", "EmptyTemplate", "{DynamicResource Empty}", "ItemsControl")]
    public void Single_option_compiles_without_a_binding_or_runtime_assembly(string owner, string name, string value, string control)
    {
        var fixture = NativeTestSchema.Prepare($"<{control} tx:{owner}.{name}='{value}' />", declarations: TypedNamespace);
        Assert.True(fixture.Result.Success, string.Join(System.Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Equal(0, fixture.Result.BindingCount);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        var element = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get(control, NativeTestSchema.Presentation)).Single();
        var option = Assert.Single(element.Attributes(), a => a.Name.LocalName.EndsWith("." + name, System.StringComparison.Ordinal));
        Assert.Equal(value, option.Value);
        Assert.Equal("clr-namespace:NativePrepareFixture", option.Name.NamespaceName);
        Assert.Contains(name + "Property", fixture.Result.GeneratedSource, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tx:ContextMenu.InheritDataContext", "True")]
    [InlineData("InheritDataContext", "True")]
    [InlineData("InheritDataContext", "False")]
    public void Context_menu_follows_the_target_with_a_native_binding_only_when_enabled(string property, string value)
    {
        var fixture = NativeTestSchema.Prepare($"<ContextMenu {property}='{value}' />", declarations: TypedNamespace, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join(System.Environment.NewLine, fixture.Result.Diagnostics));
        var menu = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("ContextMenu", NativeTestSchema.Presentation)).Single();
        Assert.DoesNotContain(menu.Attributes(), a => a.Name.LocalName.Contains("InheritDataContext"));
        Assert.Equal(value == "True" ? "{Binding PlacementTarget.DataContext, RelativeSource={RelativeSource Self}, Mode=OneWay}" : null,
            (string?)menu.Attribute("DataContext"));
        Assert.Equal(0, fixture.Result.BindingCount);
    }

    [Theory]
    [InlineData("<Button tx:Button.ShowBusy='Always' />")]
    [InlineData("<TextBlock tx:Button.ShowBusy='True' />")]
    [InlineData("<ListBox tx:Items.EmptyText='No loans' tx:Items.EmptyTemplate='{StaticResource Empty}' />")]
    [InlineData("<ListBox tx:Items.EmptyTemplate='{StaticResource Empty}' tx:Items.EmptyText='No loans' />")]
    [InlineData("<ListBox tx:Items.EmptyText='{Binding Text}' />")]
    [InlineData("<ContextMenu tx:ContextMenu.InheritDataContext='True' DataContext='{Binding Model}' />")]
    [InlineData("<ContextMenu tx:ContextMenu.InheritDataContext='Always' />")]
    [InlineData("<Border tx:ContextMenu.InheritDataContext='True' />")]
    [InlineData("<Grid tx:TextBox.Placeholder='Search' />")]
    [InlineData("<TextBlock tx:TextBox.SelectAllOnFocus='True' />")]
    [InlineData("<TextBox tx:TextBox.SelectAllOnFocus='Yes' />")]
    [InlineData("<TextBox tx:TextBox.Placeholder='{tx:Bind Missing}' />")]
    [InlineData("<Border tx:Items.EmptyTemplate='{StaticResource Empty}' />")]
    [InlineData("<ListBox tx:Items.EmptyTemplate='Empty' />")]
    [InlineData("<ItemsControl tx:Items.EmptyTemplate='{Binding Template}' />")]
    [InlineData("<TextBox><tx:TextBox.Placeholder>Search</tx:TextBox.Placeholder></TextBox>")]
    public void Invalid_control_options_report_the_authored_markup(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, declarations: TypedNamespace);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.FilePath == fixture.Input.FilePath && d.Line == 2);
    }
}
