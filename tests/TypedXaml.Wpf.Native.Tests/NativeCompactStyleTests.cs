using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCompactStyleTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Theory]
    [InlineData("Style", "When", "Template", "Set")]
    [InlineData("Style", "wx:When", "wx:Template", "Set")]
    [InlineData("wx:Style", "When", "Template", "wx:Set")]
    public void Implicit_and_mixed_elements_emit_the_same_native_styles(string style, string when, string template, string set)
    {
        static string Theme(string style, string when, string template, string set) => $$"""
            <UserControl.Resources>
              <{{template}} x:Key="Row" TargetType="ListBoxItem">
                <Border x:Name="Chrome"/>
                <{{when}} IsSelected="True"><{{set}} TargetName="Chrome" Background="Blue" BorderBrush="Red"/></{{when}}>
              </{{template}}>
              <{{style}} TargetType="ListBoxItem" Template="{wx:Resource Row}" Padding="6">
                <{{when}} Opacity="0.5" IsEnabled="False"/>
              </{{style}}>
              <{{style}} TargetType="Button"><{{when}} IsPressed="True" Opacity="0.8"/></{{style}}>
            </UserControl.Resources>
            """;

        var fixture = NativeTestSchema.Prepare(Theme(style, when, template, set), implicitProperties: true);
        var explicitForm = NativeTestSchema.Prepare(Theme("wx:Style", "wx:When", "wx:Template", "wx:Set"));
        fixture.AssertSuccess(0);
        explicitForm.AssertSuccess(0);
        Assert.Equal(explicitForm.Result.PreparedXaml, fixture.Result.PreparedXaml);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0228");
    }

    [Fact]
    public void Native_styles_and_foreign_elements_keep_their_original_meaning()
    {
        const string body = """
            <UserControl.Resources>
              <Style x:Key="Base" TargetType="Button">
                <Setter Property="Padding" Value="4" />
                <Style.Triggers>
                  <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
                </Style.Triggers>
              </Style>
              <Style TargetType="Button" BasedOn="{StaticResource Base}"/>
              <local:Style TargetType="Foreign" Padding="6"><local:When IsEnabled="False"/></local:Style>
              <local:Template TargetType="Foreign"><local:Set TargetName="XYZ"/></local:Template>
            </UserControl.Resources>
            """;
        var before = NativeTestSchema.Prepare(body);
        var after = NativeTestSchema.Prepare(body, implicitProperties: true);
        before.AssertSuccess(0);
        after.AssertSuccess(0);
        Assert.Equal(before.Result.PreparedXaml, after.Result.PreparedXaml);
    }

    [Fact]
    public void Bare_setter_alone_needs_opt_in_and_an_invalid_setter_reports_its_original_location()
    {
        const string body = "<UserControl.Resources>\n<Style TargetType='Button' Padding='4'/>\n</UserControl.Resources>";
        var off = NativeTestSchema.Prepare(body);
        off.AssertSuccess(0);
        Assert.Equal("4", (string?)XDocument.Parse(off.Result.PreparedXaml).Descendants(Wpf + "Style").Single().Attribute("Padding"));
        var on = NativeTestSchema.Prepare(body, implicitProperties: true);
        on.AssertSuccess(0);
        Assert.Equal("Padding", (string?)XDocument.Parse(on.Result.PreparedXaml).Descendants(Wpf + "Setter").Single().Attribute("Property"));
        var invalid = NativeTestSchema.Prepare(body.Replace("Padding", "Pading"), implicitProperties: true);
        invalid.AssertFailure("TX0218");
        Assert.Contains(invalid.Result.Diagnostics, d => d.Line == 3 && d.Column == 28);
    }

    [Theory]
    [InlineData("IsEnabled='False' Opacity='0.5'")]
    [InlineData("Opacity='0.5' IsEnabled='False'")]
    public void Reordering_attributes_preserves_the_trigger_and_resource_lookup(string state)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <UserControl.Resources>
              <s:Style xmlns:s="urn:typed-xaml" x:Key="Action" TargetType="{x:Type Button}"
                       BasedOn="{StaticResource Base}" Background="{DynamicResource Accent}" Padding="12,6">
                <Setter Property="Margin" Value="0,4"/>
                <s:When {{state}}/>
              </s:Style>
            </UserControl.Resources>
            """, dataType: null);
        fixture.AssertSuccess(0);
        var style = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Style").Single();
        Assert.Equal("{StaticResource Base}", (string?)style.Attribute("BasedOn"));
        Assert.Equal("Action", (string?)style.Attribute(XName.Get("Key", NativeTestSchema.Xaml)));
        var setters = style.Elements(Wpf + "Setter").ToArray();
        Assert.Equal(new[] { "Background", "Padding", "Margin" }, setters.Select(s => (string?)s.Attribute("Property")));
        Assert.Equal("{DynamicResource Accent}", (string?)setters[0].Attribute("Value"));
        var trigger = style.Element(Wpf + "Style.Triggers")!.Elements().Single();
        Assert.Equal(Wpf + "Trigger", trigger.Name);
        Assert.Equal("IsEnabled", (string?)trigger.Attribute("Property"));
        Assert.Equal("False", (string?)trigger.Attribute("Value"));
        var setter = trigger.Elements(Wpf + "Setter").Single();
        Assert.Equal("Opacity", (string?)setter.Attribute("Property"));
        Assert.Equal("0.5", (string?)setter.Attribute("Value"));
    }

    [Fact]
    public void Template_setters_are_scoped_to_each_visual_tree_and_keep_their_order()
    {
        const string template = """
            <wx:Template TargetType="ListBoxItem">
              <Grid><Border x:Name="Chrome" Padding="{TemplateBinding Padding}"/></Grid>
              <wx:When IsSelected="True">
                <wx:Set TargetName="Chrome" Background="SteelBlue" CornerRadius="4"/>
              </wx:When>
              <wx:When IsEnabled="False" Opacity="0.5"/>
            </wx:Template>
            """;
        var fixture = NativeTestSchema.Prepare("<StackPanel>" + string.Concat(Enumerable.Repeat(
            "<ListBoxItem><ListBoxItem.Template>" + template + "</ListBoxItem.Template></ListBoxItem>", 2)) + "</StackPanel>");
        fixture.AssertSuccess(0);
        var trees = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "ControlTemplate").ToArray();
        Assert.Equal(2, trees.Length);
        foreach (var tree in trees)
        {
            var triggers = tree.Element(Wpf + "ControlTemplate.Triggers")!.Elements(Wpf + "Trigger").ToArray();
            Assert.Equal(new[] { "IsSelected", "IsEnabled" }, triggers.Select(t => (string?)t.Attribute("Property")));
            var setters = triggers[0].Elements(Wpf + "Setter").ToArray();
            Assert.Equal(new[] { "Background", "CornerRadius" }, setters.Select(s => (string?)s.Attribute("Property")));
            Assert.All(setters, s => Assert.Equal("Chrome", (string?)s.Attribute("TargetName")));
            Assert.Null(triggers[1].Element(Wpf + "Setter")!.Attribute("TargetName"));
        }
    }

    [Fact]
    public void Typed_resources_check_the_actual_dependency_property_on_each_receiver()
    {
        const string body = """
            <UserControl.Resources>
              <SolidColorBrush x:Key="Accent" Color="SteelBlue"/>
              <wx:Template TargetType="Button" x:Key="Chrome">
                <Border x:Name="Frame"/>
                <wx:When IsMouseOver="True"><wx:Set TargetName="Frame" BorderBrush="{wx:Resource Accent}"/></wx:When>
              </wx:Template>
              <wx:Style TargetType="Button" Template="{wx:Resource Chrome}" Foreground="{wx:Resource Accent}">
                <wx:When IsEnabled="False" Background="{wx:Resource Accent}"/>
              </wx:Style>
            </UserControl.Resources>
            """;
        var fixture = NativeTestSchema.Prepare(body);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0228");
        foreach (var property in new[] { "Foreground", "Background", "BorderBrush" })
            NativeTestSchema.Prepare(body.Replace(property + "=", "Opacity=")).AssertFailure("TX0227");
        NativeTestSchema.Prepare(body.Replace("Style TargetType=\"Button\"", "Style TargetType=\"ListBoxItem\""))
            .AssertFailure("TX0227");
    }

    [Theory]
    [InlineData("<wx:Style TargetType='Unknown'/>")]
    [InlineData("<wx:Style TargetType='Button' Backgroun='Blue'/>")]
    [InlineData("<wx:Style TargetType='Button' IsMouseOver='True'/>")]
    [InlineData("<wx:Style TargetType='Button'><wx:When IsEnabled='False'/></wx:Style>")]
    [InlineData("<wx:Style TargetType='Button'><wx:When IsEnabled='False' IsPressed='True' Opacity='0.5'/></wx:Style>")]
    [InlineData("<wx:Style TargetType='Button'><wx:When IsEnabled='Maybe' Opacity='0.5'/></wx:Style>")]
    [InlineData("<wx:Style TargetType='Button'><wx:When IsEnabled='False' Opacity='0.5'>oops</wx:When></wx:Style>")]
    [InlineData("<wx:When IsEnabled='True' Background='Red'/>")]
    [InlineData("<wx:Set TargetName='Chrome' Background='Red'/>")]
    [InlineData("<wx:Template TargetType='Button'><Border/><Border/></wx:Template>")]
    public void Malformed_or_ambiguous_declarations_report_the_authored_line(string declaration)
    {
        var fixture = NativeTestSchema.Prepare("<UserControl.Resources>\n" + declaration + "\n</UserControl.Resources>");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.Line == 3 && d.Column > 0);
    }

    [Theory]
    [InlineData("<wx:Set TargetName='Missing' Opacity='0.5'/>")]
    [InlineData("<wx:Set TargetName='Inner' Opacity='0.5'/>")]
    [InlineData("<wx:Set TargetName='Chrome' IsPressed='True'/>")]
    [InlineData("<wx:Set TargetName='Chrome' x:Key='Ignored' Opacity='0.5'/>")]
    [InlineData("<wx:Set TargetName='Chrome' Opacity='0.5'>oops</wx:Set>")]
    public void Target_must_be_in_the_same_template_and_accept_the_property(string setter)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <wx:Template TargetType="Button">
              <Border x:Name="Chrome">
                <Border.Resources>
                  <DataTemplate x:Key="Nested"><TextBlock x:Name="Inner"/></DataTemplate>
                </Border.Resources>
              </Border>
              <wx:When IsEnabled="True">
                {{setter}}
              </wx:When>
            </wx:Template>
            """, dataType: null);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Line == 9);
    }
}
