using System;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTypedTemplateBindingTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    private const string Source = """
        using System;
        using System.Globalization;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Data;

        namespace NativePrepareFixture;

        public sealed class TemplateOwner : Control
        {
            public static readonly DependencyProperty ValueProperty =
                DependencyProperty.Register(nameof(Value), typeof(string), typeof(TemplateOwner), new PropertyMetadata(""));

            public string Value
            {
                get => (string)GetValue(ValueProperty);
                set => SetValue(ValueProperty, value);
            }

            public static readonly DependencyProperty DetailsProperty =
                DependencyProperty.Register(nameof(Details), typeof(TemplateDetails), typeof(TemplateOwner));

            public TemplateDetails? Details
            {
                get => (TemplateDetails?)GetValue(DetailsProperty);
                set => SetValue(DetailsProperty, value);
            }

            private static readonly DependencyPropertyKey ReadOnlyValueKey =
                DependencyProperty.RegisterReadOnly(nameof(ReadOnlyValue), typeof(string), typeof(TemplateOwner), new PropertyMetadata(""));

            public static readonly DependencyProperty ReadOnlyValueProperty = ReadOnlyValueKey.DependencyProperty;

            public string ReadOnlyValue => (string)GetValue(ReadOnlyValueProperty);
        }

        public sealed class TemplateDetails
        {
            public string Text { get; set; } = "";
        }

        public sealed class PresentConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value;
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }
        """;

    [Theory]
    [InlineData("Value")]
    [InlineData("Path=Value")]
    public void Creates_a_TwoWay_binding_to_the_declared_template_owner(string path)
    {
        var fixture = PrepareInTemplate($$"""
            <TextBox Text="{wx:TemplateBind {{path}}, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
            """);

        var prepared = AssertTemplatedParentBinding(fixture);
        Assert.Contains("Value", prepared, StringComparison.Ordinal);
        Assert.Contains("PropertyChanged", prepared, StringComparison.Ordinal);
        Assert.Contains("BindingMode.TwoWay", prepared, StringComparison.Ordinal);
    }

    [Fact]
    public void Supports_nested_template_owner_reads_and_authored_converters()
    {
        var fixture = PrepareInTemplate("""
            <ControlTemplate.Resources>
              <local:PresentConverter x:Key="Present" />
            </ControlTemplate.Resources>
            <TextBlock Text="{wx:TemplateBind Details.Text, Mode=OneWay, Converter={StaticResource Present}}" />
            """);
        var prepared = AssertTemplatedParentBinding(fixture);
        Assert.Contains("Details", prepared, StringComparison.Ordinal);
        Assert.Contains("Text", prepared, StringComparison.Ordinal);
        Assert.Contains("{StaticResource Present}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Allows_a_read_only_template_owner_property_in_OneWay_mode()
    {
        var fixture = PrepareInTemplate("""
            <TextBlock Text="{wx:TemplateBind ReadOnlyValue, Mode=OneWay}" />
            """);

        var prepared = AssertTemplatedParentBinding(fixture);
        Assert.Contains("ReadOnlyValue", prepared, StringComparison.Ordinal);
        Assert.Contains("BindingMode.OneWay", prepared, StringComparison.Ordinal);
    }

    [Fact]
    public void Supports_an_explicit_template_in_a_classless_style_setter()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />", dataType: null, extraSource: Source);
        var input = fixture.Input with
        {
            Text = """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:local="clr-namespace:NativePrepareFixture"
                                    xmlns:wx="urn:typed-xaml">
                  <Style x:Key="Editor" TargetType="{x:Type local:TemplateOwner}">
                    <Setter Property="Template">
                      <Setter.Value>
                        <ControlTemplate TargetType="{x:Type local:TemplateOwner}">
                          <TextBox Text="{wx:TemplateBind Value, Mode=TwoWay}" />
                        </ControlTemplate>
                      </Setter.Value>
                    </Setter>
                  </Style>
                </ResourceDictionary>
                """
        };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);

        AssertTemplatedParentBinding(fixture with { Result = result });
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("ReadOnlyValue, Mode=TwoWay")]
    [InlineData("Value, Source={x:Null}")]
    [InlineData("Value, ElementName=AnotherElement")]
    [InlineData("Value, RelativeSource={RelativeSource Self}")]
    public void Rejects_unproven_or_replaced_template_sources(string arguments)
    {
        AssertPathFailure(PrepareInTemplate($$"""<TextBox Text="{wx:TemplateBind {{arguments}}}" />"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" TargetType=\"{x:Type local:TemplateDetails}\"")]
    public void Requires_an_explicit_WPF_template_owner_type(string target)
    {
        AssertPathFailure(PrepareInTemplate("""<TextBox Text="{wx:TemplateBind Value}" />""", target));
    }

    [Fact]
    public void Rejects_an_eager_view_binding_outside_a_control_template()
    {
        AssertPathFailure(NativeTestSchema.Prepare("""<TextBox Text="{wx:TemplateBind Value}" />""",
            dataType: null, extraSource: Source));
    }

    [Theory]
    [InlineData("""
        <ContentControl>
          <ContentControl.ContentTemplate>
            <DataTemplate><TextBlock Text="{wx:TemplateBind Value}" /></DataTemplate>
          </ContentControl.ContentTemplate>
        </ContentControl>
        """)]
    [InlineData("""
        <ControlTemplate.Resources>
          <TextBlock x:Key="Preview" Text="{wx:TemplateBind Value}" />
        </ControlTemplate.Resources>
        <TextBlock />
        """)]
    public void A_deferred_scope_does_not_inherit_the_outer_template_contract(string body)
    {
        AssertPathFailure(PrepareInTemplate(body));
    }

    private static NativeFixture PrepareInTemplate(string body, string target = " TargetType=\"{x:Type local:TemplateOwner}\"") =>
        NativeTestSchema.Prepare($$"""
            <local:TemplateOwner>
              <local:TemplateOwner.Template>
                <ControlTemplate{{target}}>
                  {{body}}
                </ControlTemplate>
              </local:TemplateOwner.Template>
            </local:TemplateOwner>
            """, dataType: null, extraSource: Source);

    private static string AssertTemplatedParentBinding(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var editor = Assert.Single(root.Descendants(), item => item.Name == Wpf + "TextBox" || item.Name == Wpf + "TextBlock");
        var attribute = (string?)editor.Attribute("Text");
        Assert.False(string.IsNullOrWhiteSpace(attribute));
        Assert.DoesNotContain("wx:TemplateBind", attribute, StringComparison.Ordinal);
        var prepared = attribute + "\n" + fixture.Result.GeneratedSource;
        Assert.Contains("TemplatedParent", prepared, StringComparison.Ordinal);
        Assert.DoesNotContain("ElementName =", prepared, StringComparison.Ordinal);
        return prepared;
    }

    private static void AssertPathFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item =>
            item.Id == "TX0215" && item.IsError && item.FilePath == NativeTestSchema.FilePath && item.Line > 0);
    }
}
