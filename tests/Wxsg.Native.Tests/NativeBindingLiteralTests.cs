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

    [Theory]
    [InlineData("local:IdentifierBox", "Identifier", "wx:Bind Id, Mode=OneWay", "FallbackValue", "not-a-guid", "TX0215", "Guid")]
    [InlineData("local:IdentifierBox", "OptionalIdentifier", "wx:Expression Id", "TargetNullValue", "broken", "TX0201", "Guid")]
    [InlineData("DatePicker", "SelectedDate", "wx:Bind Day, Mode=OneWay", "FallbackValue", "2026-02-29", "TX0215", "DateTime")]
    [InlineData("Calendar", "DisplayDate", "wx:Expression Day", "TargetNullValue", "2028-02-30", "TX0201", "DateTime")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Bind Delay, Mode=OneWay", "FallbackValue", "not-an-interval", "TX0215", "TimeSpan")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Expression Delay", "TargetNullValue", "10675200.00:00:00", "TX0201", "TimeSpan")]
    public void Invalid_replacement_literals_report_the_target_type(string control, string property,
        string binding, string option, string literal, string id, string targetType)
    {
        var fixture = PrepareLiteral(control, property, binding, option, literal);
        fixture.AssertFailure(id);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(2, diagnostic.Line);
        Assert.Contains(option, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(targetType, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local:IdentifierBox", "Identifier", "wx:Bind Id, Mode=OneWay", "FallbackValue", "F73CFCDE13DC450EB49982BE2B1114C9")]
    [InlineData("local:IdentifierBox", "OptionalIdentifier", "wx:Expression Id", "TargetNullValue", "f73cfcde-13dc-450e-b499-82be2b1114c9")]
    [InlineData("DatePicker", "SelectedDate", "wx:Bind Day, Mode=OneWay", "FallbackValue", "2028-02-29")]
    [InlineData("Calendar", "DisplayDate", "wx:Expression Day", "TargetNullValue", "February 29")]
    [InlineData("DatePicker", "SelectedDate", "wx:Bind Day, Mode=OneWay", "FallbackValue", "not-a-date")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Bind Delay, Mode=OneWay", "FallbackValue", "1.02:03:04.005")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Expression Delay", "TargetNullValue", "-00:01:05")]
    public void Accepted_and_deferred_replacements_preserve_the_authored_text(string control, string property,
        string binding, string option, string literal)
    {
        var fixture = PrepareLiteral(control, property, binding, option, literal);
        fixture.AssertSuccess(1);
        Assert.Contains(option + " = \"" + literal + "\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{x:Null}", "null")]
    [InlineData("\"\"", "\"\"")]
    public void Nullable_identifier_preserves_null_and_empty_replacements(string literal, string emitted)
    {
        var fixture = PrepareLiteral("local:IdentifierBox", "OptionalIdentifier", "wx:Bind Id, Mode=OneWay",
            "TargetNullValue", literal);
        fixture.AssertSuccess(1);
        Assert.Contains("TargetNullValue = " + emitted, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{x:Null}", "null")]
    [InlineData("\"\"", "\"\"")]
    public void Nullable_animation_start_preserves_null_and_empty_replacements(string literal, string emitted)
    {
        var fixture = PrepareLiteral("DoubleAnimation", "BeginTime", "wx:Bind Delay, Mode=OneWay", "TargetNullValue", literal);
        fixture.AssertSuccess(1);
        Assert.Contains("TargetNullValue = " + emitted, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Guid")]
    [InlineData("TimeSpan")]
    public void An_application_type_with_a_core_type_name_keeps_its_own_conversion(string name)
    {
        var fixture = NativeTestSchema.Prepare(
            """<local:IdentifierBox Identifier="{wx:Bind Id, Mode=OneWay, FallbackValue=application-format}" />""",
            dataType: "local:LiteralModel", extraSource: LiteralTypes.Replace("System.Guid", "System." + name) +
                "\nnamespace System { public struct " + name + " { } }");
        fixture.AssertSuccess(1);
        Assert.Contains("FallbackValue = \"application-format\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Referenced_control_named_DatePicker_does_not_borrow_WPF_registration_metadata()
    {
        var reference = NativeTestSchema.ControlReference("ExternalDateControls", """
            namespace System.Windows.Controls
            {
                public sealed class DatePicker : FrameworkElement
                {
                    public static readonly DependencyProperty SelectedDateProperty =
                        DependencyProperty.Register(nameof(SelectedDate), typeof(object), typeof(DatePicker));

                    public System.DateTime SelectedDate
                    {
                        get => (System.DateTime)GetValue(SelectedDateProperty);
                        set => SetValue(SelectedDateProperty, value);
                    }
                }
            }
            """);
        var fixture = NativeTestSchema.Prepare(
            """<ext:DatePicker SelectedDate="{wx:Bind Day, Mode=OneWay, FallbackValue=2026-02-29}" />""",
            dataType: "local:LiteralModel", declarations: """xmlns:ext="clr-namespace:System.Windows.Controls;assembly=ExternalDateControls" """,
            extraSource: LiteralTypes, reference: reference);
        fixture.AssertSuccess(1);
    }

    private static NativeFixture PrepareLiteral(string control, string property, string binding, string option, string literal) =>
        NativeTestSchema.Prepare($"<{control} {property}='{{{binding}, {option}={literal}}}' />",
            dataType: "local:LiteralModel", extraSource: LiteralTypes);

    private const string LiteralTypes = """
        namespace NativePrepareFixture
        {
            public sealed class LiteralModel : Model
            {
                public System.Guid Id => default;
                public System.DateTime Day => default;
                public System.TimeSpan Delay => default;
            }

            public sealed class IdentifierBox : System.Windows.FrameworkElement
            {
                public static readonly System.Windows.DependencyProperty IdentifierProperty =
                    System.Windows.DependencyProperty.Register(nameof(Identifier), typeof(System.Guid), typeof(IdentifierBox));
                public System.Guid Identifier { get => (System.Guid)GetValue(IdentifierProperty); set => SetValue(IdentifierProperty, value); }

                public static readonly System.Windows.DependencyProperty OptionalIdentifierProperty =
                    System.Windows.DependencyProperty.Register(nameof(OptionalIdentifier), typeof(System.Guid?), typeof(IdentifierBox));
                public System.Guid? OptionalIdentifier { get => (System.Guid?)GetValue(OptionalIdentifierProperty); set => SetValue(OptionalIdentifierProperty, value); }
            }
        }
        """;
}
