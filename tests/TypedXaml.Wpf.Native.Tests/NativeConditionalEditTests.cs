using System;
using System.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeConditionalEditTests
{
    private static NativeFixture Prepare(string markup, string defaults = "", bool direct = false) =>
        NativeTestSchema.Prepare(markup, "local:EditModel", declarations: defaults, implicitExtensions: true,
            implicitProperties: true, directBindings: direct, extraSource: """
                namespace NativePrepareFixture;
                public sealed class EditModel : Model
                {
                    public string Draft { get; set; } = "";
                    public string Other { get; set; } = "";
                }
                public sealed class Editor : System.Windows.Controls.TextBox { }
                """);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Both_branches_warn_once_per_writable_binding_at_the_authored_span(bool direct)
    {
        var fixture = Prepare("""
            <wx:If When="{Bind Flag}">
              <Border>
                <TextBox Text="{wx:Bind Draft}" />
              </Border>
              <wx:Else>
                <TextBox Text="{Bind Other, Mode=TwoWay, UpdateSourceTrigger=Explicit}" />
              </wx:Else>
            </wx:If>
            """, direct: direct);
        fixture.AssertSuccess(3);
        var warnings = fixture.Result.Diagnostics.Where(d => d.Id == "TX0246").OrderBy(d => d.Line).ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, warning =>
        {
            Assert.False(warning.IsError);
            Assert.Contains("tx:If", warning.Message);
        });
        var first = fixture.Result.DiagnosticSpans[warnings[0]];
        var second = fixture.Result.DiagnosticSpans[warnings[1]];
        Assert.Equal("{wx:Bind Draft}", fixture.Input.Text.Substring(first.Start, first.Length));
        Assert.Equal("{Bind Other, Mode=TwoWay, UpdateSourceTrigger=Explicit}", fixture.Input.Text.Substring(second.Start, second.Length));
        Assert.Contains("PropertyChanged", warnings[0].Message);
        Assert.Contains("explicit", warnings[1].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Visibility", warnings[1].Message);
        Assert.DoesNotContain("PropertyChanged", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("Mode=Default, UpdateSourceTrigger=Default", "wx:Scope.DefaultBindMode='OneWay' wx:Scope.DefaultUpdateSourceTrigger='PropertyChanged'")]
    [InlineData("Mode=TwoWay, UpdateSourceTrigger=LostFocus", "wx:Scope.DefaultBindMode='OneTime'")]
    [InlineData("Mode=OneWayToSource", "")]
    public void Nested_load_uses_the_closest_branch_and_respects_local_overrides(string options, string defaults)
    {
        var fixture = Prepare($$"""
            <wx:If When="{Bind Flag}">
              <TextBox wx:Load="{Bind Flag}" Text="{Bind Draft, {{options}}}" />
            </wx:If>
            """, defaults);
        fixture.AssertSuccess(3);
        var warning = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0246");
        Assert.Contains("tx:Load", warning.Message);
    }

    [Theory]
    [InlineData("<TextBox Text='{Bind Draft, Mode=OneWay}'/>")]
    [InlineData("<TextBox Text='{Bind Draft, Mode=OneTime}'/>")]
    [InlineData("<TextBox Text='{Bind Draft, UpdateSourceTrigger=PropertyChanged}'/>")]
    [InlineData("<TextBox Text='{Bind Draft, Debounce=150}'/>")]
    [InlineData("<TextBox IsReadOnly='True' Text='{Bind Draft}'/>")]
    [InlineData("<TextBox Text='{Bind Draft}' IsReadOnly='{Bind Flag, Mode=OneWay}'/>")]
    [InlineData("<TextBox Text='{Bind Draft}'><TextBox.Style><Style TargetType='TextBox'><Setter Property='IsReadOnly' Value='True'/></Style></TextBox.Style></TextBox>")]
    [InlineData("<TextBox IsEnabled='False' Text='{Bind Draft}'/>")]
    [InlineData("<TextBox UIElement.IsEnabled='False' Text='{Bind Draft}'/>")]
    [InlineData("<TextBox Text='{Bind Draft}'><TextBox.IsEnabled>False</TextBox.IsEnabled></TextBox>")]
    [InlineData("<TextBox Visibility='Collapsed' Text='{Bind Draft}'/>")]
    [InlineData("<TextBox Focusable='False' Text='{Bind Draft}'/>")]
    [InlineData("<Grid UIElement.IsEnabled='False'><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<Grid Visibility='Hidden'><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<Grid wx:Form.IsTextReadOnly='True'><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<Grid><Grid.Resources><Style TargetType='TextBox'><Setter Property='IsReadOnly' Value='True'/></Style></Grid.Resources><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<Grid IsEnabled='False'><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<Grid LiveEditing='True'><TextBox Text='{Bind Draft}'/></Grid>")]
    [InlineData("<TextBox Text='{Binding Draft}'/>")]
    [InlineData("<TextBlock Text='{Bind Draft}'/>")]
    [InlineData("<local:Editor Text='{Bind Draft, Mode=TwoWay}'/>")]
    [InlineData("<Grid><Grid.Resources><DataTemplate x:Key='Item' x:DataType='local:EditModel'><TextBox Text='{Bind Draft}'/></DataTemplate></Grid.Resources></Grid>")]
    [InlineData("<ItemsControl><ItemsControl.ItemTemplate><DataTemplate x:DataType='local:EditModel'><TextBox Text='{Bind Draft}'/></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>")]
    public void Skips_display_or_immediate_bindings_and_separate_template_scopes(string child)
    {
        var fixture = Prepare($"<wx:If When='{{Bind Flag}}'>{child}</wx:If>");
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }

    [Theory]
    [InlineData("wx:Scope.DefaultBindMode='OneWay'")]
    [InlineData("wx:Scope.DefaultUpdateSourceTrigger='PropertyChanged'")]
    [InlineData("wx:Scope.LiveEditing='True'")]
    public void Respects_view_binding_defaults(string defaults)
    {
        var fixture = Prepare("""<TextBox wx:Load="{Bind Flag}" Text="{Bind Draft}" />""", defaults);
        fixture.AssertSuccess(2);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }

    [Fact]
    public void A_disabled_parent_blocks_input_even_outside_the_generated_template()
    {
        var fixture = Prepare("""
            <Grid IsEnabled="False">
              <TextBox wx:Load="{Bind Flag}" Text="{Bind Draft}" />
            </Grid>
            """);
        fixture.AssertSuccess(2);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }

    [Fact]
    public void A_boolean_expression_guard_reports_the_original_xml_text()
    {
        var fixture = Prepare("""
            <Border wx:Load="{= Flag &amp;&amp; Count > 0}">
              <TextBox Text="{Bind Dr&#97;ft, UpdateSourceTrigger='LostFocus'}"/>
            </Border>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var warning = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0246");
        var span = fixture.Result.DiagnosticSpans[warning];
        Assert.Equal("{Bind Dr&#97;ft, UpdateSourceTrigger='LostFocus'}", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Conditional_siblings_do_not_warn_on_a_persistent_editor()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBox Text="{Bind Draft}" />
              <wx:If When="{Bind Flag}"><TextBlock Text="{Bind Name}"/></wx:If>
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }

    [Fact]
    public void An_invalid_source_only_reports_the_binding_error()
    {
        var fixture = Prepare("""<TextBox wx:Load="{Bind Flag}" Text="{Bind Name}" />""");
        fixture.AssertFailure("TX0215");
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }

    [Fact]
    public void An_invalid_guard_does_not_produce_a_secondary_edit_warning()
    {
        var fixture = Prepare("""<TextBox wx:Load="{Bind MissingFlag}" Text="{Bind Draft}" />""");
        Assert.False(fixture.Result.Success);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0246");
    }
}
