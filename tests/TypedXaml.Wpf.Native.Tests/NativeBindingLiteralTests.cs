using System;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeBindingLiteralTests
{
    [Theory]
    [InlineData("<Border Grid.Row='{wx:Bind Count, FallbackValue=missing}' />", "TX0215", "FallbackValue", "int")]
    [InlineData("<Border Grid.Row='{wx:Bind Count, TargetNullValue={x:Null}}' />", "TX0215", "TargetNullValue", "int")]
    [InlineData("<Border Grid.Row='{wx:Expression Count, TargetNullValue=missing}' />", "TX0201", "TargetNullValue", "int")]
    [InlineData("""<CheckBox IsChecked="{wx:Bind Flag, Mode=OneWay, FallbackValue=\'True\'}" />""", "TX0215", "FallbackValue", "bool")]
    [InlineData("""<Border Visibility="{wx:Visible Flag, FallbackValue=\'Visible\'}" />""", "TX0201", "FallbackValue", "Visibility")]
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
    [InlineData("""<TextBlock Text="{wx:Bind Name, TargetNullValue=\'pending\'}" />""", "TargetNullValue = \"'pending'\"")]
    [InlineData("""<TextBlock Text="{wx:Expression Name, FallbackValue=\&quot;pending\&quot;}" />""", "FallbackValue = \"\\\"pending\\\"\"")]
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
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "2**", "TX0215", "GridLength")]
    [InlineData("RowDefinition", "Height", "wx:Expression Size", "TargetNullValue", "2em", "TX0201", "GridLength")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "TargetNullValue", "cm", "TX0215", "GridLength")]
    [InlineData("RowDefinition", "Height", "wx:Bind Size", "FallbackValue", "AutoPX", "TX0215", "GridLength")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "NaN", "TX0215", "GridLength")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "Infinity*", "TX0215", "GridLength")]
    [InlineData("RowDefinition", "Height", "wx:Expression Size", "TargetNullValue", "1e308in", "TX0201", "GridLength")]
    [InlineData("local:IdentifierBox", "Identifier", "wx:Bind Id, Mode=OneWay", "FallbackValue", "not-a-guid", "TX0215", "Guid")]
    [InlineData("local:IdentifierBox", "OptionalIdentifier", "wx:Expression Id", "TargetNullValue", "broken", "TX0201", "Guid")]
    [InlineData("Border", "CornerRadius", "wx:Bind Radii", "FallbackValue", "\"3 4\"", "TX0215", "CornerRadius")]
    [InlineData("Border", "Margin", "wx:Expression Edges", "TargetNullValue", "\"1, 2 3\"", "TX0201", "Thickness")]
    [InlineData("Border", "CornerRadius", "wx:Expression Radii", "TargetNullValue", "\"1,,2,3,4\"", "TX0201", "CornerRadius")]
    [InlineData("Border", "Background", "wx:Bind Paint", "FallbackValue", "CornflowerBlu", "TX0215", "Brush")]
    [InlineData("SolidColorBrush", "Color", "wx:Expression Tint", "TargetNullValue", "#ff0xz0", "TX0201", "Color")]
    [InlineData("Border", "Background", "wx:Bind Paint", "TargetNullValue", "\"sc#0,,0,0\"", "TX0215", "Brush")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "thin", "TX0215", "Thickness")]
    [InlineData("Border", "Margin", "wx:Expression Edges", "TargetNullValue", "\"1PX 2mm\"", "TX0201", "Thickness")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "AutoPX", "TX0215", "Thickness")]
    [InlineData("Border", "Padding", "wx:Bind Edges", "FallbackValue", "\"\"", "TX0215", "Thickness")]
    [InlineData("Border", "CornerRadius", "wx:Bind Radii", "FallbackValue", "AuTo", "TX0215", "CornerRadius")]
    [InlineData("Border", "CornerRadius", "wx:Expression Radii", "TargetNullValue", "\"1,2,3,4px\"", "TX0201", "CornerRadius")]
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
    [InlineData("Border", "Background", "wx:Bind Paint", "FallbackValue", "cOrNfLoWeRbLuE")]
    [InlineData("Border", "Background", "wx:Bind Paint", "FallbackValue", "\u017Filver")]
    [InlineData("SolidColorBrush", "Color", "wx:Expression Tint", "TargetNullValue", "#8f03")]
    [InlineData("Border", "Background", "wx:Bind Paint", "TargetNullValue", "sc#0.2, 0.3, 0.4")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "aUtO")]
    [InlineData("RowDefinition", "Height", "wx:Expression Size", "TargetNullValue", "*")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "2,5*")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "TargetNullValue", "-2 *")]
    [InlineData("RowDefinition", "Height", "wx:Expression Size", "FallbackValue", "1.5e1 IN")]
    [InlineData("ColumnDefinition", "Width", "wx:Bind Size", "FallbackValue", "0PX")]
    [InlineData("local:IdentifierBox", "Identifier", "wx:Bind Id, Mode=OneWay", "FallbackValue", "F73CFCDE13DC450EB49982BE2B1114C9")]
    [InlineData("local:IdentifierBox", "OptionalIdentifier", "wx:Expression Id", "TargetNullValue", "f73cfcde-13dc-450e-b499-82be2b1114c9")]
    [InlineData("Border", "CornerRadius", "wx:Bind Radii", "FallbackValue", "1.5e1")]
    [InlineData("Border", "CornerRadius", "wx:Expression Radii", "TargetNullValue", "1, 2 3,4")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "-2")]
    [InlineData("Border", "Padding", "wx:Bind Edges", "FallbackValue", "-2")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "1in,2px")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "1IN 2cM +.5e1PX 3.pt")]
    [InlineData("Border", "Padding", "wx:Bind Edges", "FallbackValue", "aUtO")]
    [InlineData("Border", "Margin", "wx:Bind Edges", "FallbackValue", "cm")]
    [InlineData("Border", "CornerRadius", "wx:Expression Radii", "TargetNullValue", "-nAn +iNFinity -Infinity 1e9999")]
    [InlineData("DatePicker", "SelectedDate", "wx:Bind Day, Mode=OneWay", "FallbackValue", "2028-02-29")]
    [InlineData("Calendar", "DisplayDate", "wx:Expression Day", "TargetNullValue", "February 29")]
    [InlineData("DatePicker", "SelectedDate", "wx:Bind Day, Mode=OneWay", "FallbackValue", "not-a-date")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Bind Delay, Mode=OneWay", "FallbackValue", "1.02:03:04.005")]
    [InlineData("DoubleAnimation", "BeginTime", "wx:Expression Delay", "TargetNullValue", "-00:01:05")]
    public void Accepted_and_deferred_replacements_preserve_the_authored_text(string control, string property,
        string binding, string option, string literal)
    {
        var fixture = PrepareLiteral(control, property, binding, option, "\"" + literal + "\"");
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
    [InlineData("System", "Guid", "application-format")]
    [InlineData("System", "TimeSpan", "application-format")]
    [InlineData("System.Windows.Media", "Color", "application-color")]
    [InlineData("System.Windows.Media", "Brush", "application-brush")]
    [InlineData("System.Windows", "GridLength", "2**")]
    [InlineData("System.Windows", "CornerRadius", "1 2 3")]
    [InlineData("System.Windows", "Thickness", "1 2 3")]
    public void An_application_type_with_a_framework_type_name_keeps_its_own_conversion(
        string typeNamespace, string name, string literal)
    {
        var fixture = NativeTestSchema.Prepare(
            $"<local:IdentifierBox Identifier='{{wx:Bind Id, Mode=OneWay, FallbackValue=\"{literal}\"}}' />",
            dataType: "local:LiteralModel", extraSource: LiteralTypes.Replace("System.Guid", typeNamespace + "." + name) +
                "\nnamespace " + typeNamespace + " { public struct " + name + " { } }");
        fixture.AssertSuccess(1);
        Assert.Contains("FallbackValue = \"" + literal + "\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("CheckBox", "CheckBox.IsChecked", "FallbackValue", "Maybe", "bool")]
    [InlineData("CheckBox", "CheckBox.IsChecked", "TargetNullValue", "Maybe", "bool")]
    [InlineData("Border", "Grid.Row", "FallbackValue", "missing", "int")]
    [InlineData("Border", "Grid.Row", "TargetNullValue", "{x:Null}", "int")]
    [InlineData("CheckBox", "CheckBox.IsChecked", "FallbackValue", "True", null)]
    [InlineData("CheckBox", "CheckBox.IsChecked", "TargetNullValue", "{x:Null}", null)]
    [InlineData("Border", "Grid.Row", "FallbackValue", "5", null)]
    public void A_direct_priority_child_replacement_uses_the_registered_target_type(
        string control, string property, string option, string value, string? invalidType)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <{{control}}>
              <{{property}}>
                <PriorityBinding>
                  <PriorityBinding.Bindings>
                    <wx:Bind Path="Count" Mode="OneWay"
                             {{option}}="{{value}}"
                             Converter="{StaticResource ConvertValue}" StringFormat="{}{0}" />
                  </PriorityBinding.Bindings>
                </PriorityBinding>
              </{{property}}>
            </{{control}}>
            """);
        if (invalidType is not null)
        {
            fixture.AssertFailure("TX0215");
            var error = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains(option + " cannot be converted to target property type '" + invalidType + "'",
                error.Message, StringComparison.Ordinal);
            var location = ChildAttributeLocation(fixture, option);
            Assert.Equal(fixture.Input.FilePath, error.FilePath);
            Assert.Equal(location.LineNumber, error.Line);
            Assert.Equal(location.LinePosition, error.Column);
            var span = fixture.Result.DiagnosticSpans[error];
            Assert.Equal(value, fixture.Input.Text.Substring(span.Start, span.Length));
        }
        else
        {
            fixture.AssertSuccess(1);
            Assert.Contains(option + " = " + (value == "{x:Null}" ? "null" : "\"" + value + "\""),
                fixture.Result.GeneratedSource, StringComparison.Ordinal);
            var path = ChildAttributeLocation(fixture, "Path");
            Assert.Contains($"{fixture.Input.FilePath}({path.LineNumber},{path.LinePosition})",
                fixture.Result.GeneratedSource, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Countt", "OneWay", "5", "10", "Path", "Path 'Countt'")]
    [InlineData("Count", "Unsupported", "bad", "bad", "Path", "Use Mode=Default")]
    [InlineData("Countt", "OneWay", "Bad &amp; value", "bad", "FallbackValue", "FallbackValue cannot be converted")]
    [InlineData("Count", "OneWay", "{StaticResource Missing}", "10", "FallbackValue", "accepts a literal or x:Null")]
    [InlineData("Count", "OneWay", "", "10", "FallbackValue", "FallbackValue cannot be converted")]
    public void Object_form_replacement_locations_keep_first_error_order(
        string path, string mode, string fallback, string targetNull, string reportedAttribute, string expectedMessage)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Border>
              <Grid.Row>
                <PriorityBinding>
                  <wx:Bind Path="{{path}}" Mode="{{mode}}"
                           TargetNullValue="{{targetNull}}"
                           FallbackValue="{{fallback}}" />
                </PriorityBinding>
              </Grid.Row>
            </Border>
            """);
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics);
        var location = ChildAttributeLocation(fixture, reportedAttribute);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(location.LineNumber, error.Line);
        Assert.Equal(location.LinePosition, error.Column);
        Assert.Contains(expectedMessage, error.Message, StringComparison.Ordinal);
        if (reportedAttribute == "FallbackValue" && fallback.Length > 0)
        {
            var span = fixture.Result.DiagnosticSpans[error];
            Assert.Equal(fallback, fixture.Input.Text.Substring(span.Start, span.Length));
        }
        else
            Assert.Empty(fixture.Result.DiagnosticSpans);
    }

    private static IXmlLineInfo ChildAttributeLocation(NativeFixture fixture, string name) =>
        (IXmlLineInfo)Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(XName.Get("Bind", "urn:typed-xaml")).Attributes(name));

    [Theory]
    [InlineData("CheckBox", "CheckBox.IsChecked", "FallbackValue", "Maybe", "bool")]
    [InlineData("CheckBox", "CheckBox.IsChecked", "TargetNullValue", "Maybe", "bool")]
    [InlineData("Border", "Grid.Row", "FallbackValue", "missing", "int")]
    [InlineData("CheckBox", "CheckBox.IsChecked", "FallbackValue", "True", null)]
    [InlineData("CheckBox", "CheckBox.IsChecked", "TargetNullValue", "{x:Null}", null)]
    [InlineData("Border", "Grid.Row", "FallbackValue", "5", null)]
    public void A_direct_multi_binding_child_replacement_uses_the_registered_target_type(
        string control, string property, string option, string value, string? invalidType)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <{{control}}>
              <{{property}}>
                <MultiBinding Converter="{StaticResource CombineValues}">
                  <wx:Bind Path="Count" Mode="OneWay" {{option}}="{{value}}" />
                </MultiBinding>
              </{{property}}>
            </{{control}}>
            """);
        if (invalidType is not null)
        {
            fixture.AssertFailure("TX0215");
            Assert.Contains(option + " cannot be converted to target property type '" + invalidType + "'",
                Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertSuccess(1);
            Assert.Contains(option + " = " + (value == "{x:Null}" ? "null" : "\"" + value + "\""),
                fixture.Result.GeneratedSource, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_priority_parent_replacement_stays_in_the_stock_markup()
    {
        var fixture = NativeTestSchema.Prepare("""
            <CheckBox>
              <CheckBox.IsChecked>
                <PriorityBinding FallbackValue="Maybe">
                  <wx:Bind Path="Count" Mode="OneWay" />
                </PriorityBinding>
              </CheckBox.IsChecked>
            </CheckBox>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("FallbackValue=\"Maybe\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    private static NativeFixture PrepareLiteral(string control, string property, string binding, string option, string literal) =>
        NativeTestSchema.Prepare($"<{control} {property}='{{{binding}, {option}={literal}}}' />",
            dataType: "local:LiteralModel", extraSource: LiteralTypes);

    private const string LiteralTypes = """
        namespace NativePrepareFixture
        {
            public sealed class LiteralModel : Model
            {
                public System.Windows.Media.Brush? Paint => null;
                public System.Windows.Media.Color Tint => default;
                public System.Windows.GridLength Size => default;
                public System.Windows.CornerRadius Radii => default;
                public System.Windows.Thickness Edges => default;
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
