using System;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeBindingLiteralTests
{
    [Theory]
    [InlineData("<Border Grid.Row='{wx:Bind Count, FallbackValue=missing}' />", "TX0215", "FallbackValue", "int")]
    [InlineData("<Border Grid.Row='{wx:Bind Count, TargetNullValue={x:Null}}' />", "TX0215", "TargetNullValue", "int")]
    [InlineData("<Border Grid.Row='{wx:Expression Count, TargetNullValue=missing}' />", "TX0201", "TargetNullValue", "int")]
    [InlineData("<Slider Value='{wx:Bind Count, FallbackValue=missing}' />", "TX0215", "FallbackValue", "double")]
    [InlineData("<CheckBox IsChecked='{wx:Bind Flag, FallbackValue=missing}' />", "TX0215", "FallbackValue", "bool")]
    [InlineData("<Border Visibility='{wx:Visible Flag, FallbackValue=missing}' />", "TX0201", "FallbackValue", "System.Windows.Visibility")]
    public void Invalid_replacement_reports_the_authored_option_and_target(string markup, string id, string option, string type)
    {
        var fixture = NativeTestSchema.Prepare(markup);
        fixture.AssertFailure(id);
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == id && diagnostic.IsError);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Contains(option, error.Message, StringComparison.Ordinal);
        Assert.Contains(type, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Border Grid.Row='{wx:Bind Count, FallbackValue=0xA}' />", "FallbackValue = \"0xA\"")]
    [InlineData("<Border Grid.Row='{wx:Expression Count, TargetNullValue=0xA}' />", "TargetNullValue = \"0xA\"")]
    [InlineData("<CheckBox IsChecked='{wx:Bind Flag, Mode=OneWay, TargetNullValue={x:Null}}' />", "TargetNullValue = null")]
    [InlineData("<CheckBox IsChecked='{wx:Expression Flag, TargetNullValue=&quot;{x:Null}&quot;}' />", "TargetNullValue = null")]
    [InlineData("<Border Visibility='{wx:Visible Flag, FallbackValue=collapsed}' />", "FallbackValue = \"collapsed\"")]
    [InlineData("<Border Background='{wx:Bind Name, FallbackValue=LightBlue}' />", "FallbackValue = \"LightBlue\"")]
    public void Supported_literals_remain_WPF_values(string markup, string assignment)
    {
        var fixture = NativeTestSchema.Prepare(markup);
        fixture.AssertSuccess(1);
        Assert.Contains(assignment, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Style_expression_replacements_use_the_registered_type_even_when_the_CLR_wrapper_differs()
    {
        const string control = """
            namespace NativePrepareFixture
            {
                public sealed class MixedBorder : System.Windows.Controls.Border
                {
                    public static readonly System.Windows.DependencyProperty ValueProperty =
                        System.Windows.DependencyProperty.Register(nameof(Value), typeof(object), typeof(MixedBorder));
                    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <local:MixedBorder>
              <local:MixedBorder.Style>
                <Style TargetType="local:MixedBorder" x:DataType="local:Model">
                  <Setter Property="Value" Value="{wx:Expression Count, FallbackValue=missing}" />
                </Style>
              </local:MixedBorder.Style>
            </local:MixedBorder>
            """, extraSource: control);
        fixture.AssertSuccess(1);
    }

    [Fact]
    public void The_registered_DP_type_takes_precedence_over_its_CLR_wrapper()
    {
        const string control = """
            namespace NativePrepareFixture
            {
                public sealed class NumberBorder : System.Windows.Controls.Border
                {
                    public static readonly System.Windows.DependencyProperty ValueProperty =
                        System.Windows.DependencyProperty.Register(nameof(Value), typeof(int), typeof(NumberBorder));
                    public object Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("<local:NumberBorder Value='{wx:Bind Count, FallbackValue=missing}' />",
            extraSource: control);
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215" && diagnostic.IsError);
        Assert.Contains("FallbackValue", error.Message, StringComparison.Ordinal);
        Assert.Contains("'int'", error.Message, StringComparison.Ordinal);
    }
}
