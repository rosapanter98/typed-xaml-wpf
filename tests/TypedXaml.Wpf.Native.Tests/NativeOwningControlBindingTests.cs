using System;
using System.Linq;
using System.Xml.Linq;

using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeOwningControlBindingTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;

    private const string Source = """
        using System.Windows;

        namespace NativePrepareFixture;

        public partial class View
        {
            public static readonly DependencyProperty CaptionProperty =
                DependencyProperty.Register(nameof(Caption), typeof(string), typeof(View), new PropertyMetadata(""));

            public string Caption
            {
                get => (string)GetValue(CaptionProperty);
                set => SetValue(CaptionProperty, value);
            }

            private static readonly DependencyPropertyKey LockedCaptionKey =
                DependencyProperty.RegisterReadOnly(nameof(LockedCaption), typeof(string), typeof(View), new PropertyMetadata(""));

            public static readonly DependencyProperty LockedCaptionProperty = LockedCaptionKey.DependencyProperty;

            public string LockedCaption => (string)GetValue(LockedCaptionProperty);

            public string PlainCaption { get; set; } = "";
        }
        """;

    [Theory]
    [InlineData("Caption", "CaptionProperty", "Default", "")]
    [InlineData("Path=Caption, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged", "CaptionProperty", "TwoWay", "PropertyChanged")]
    [InlineData("LockedCaption, Mode=OneWay", "LockedCaptionProperty", "OneWay", "")]
    public void Compiles_an_owning_control_binding_without_naming_or_changing_the_root(
        string arguments, string sourceProperty, string mode, string updateTrigger)
    {
        var fixture = Prepare($$"""<TextBox Text="{wx:Control {{arguments}}}" />""");
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Null(root.Attribute(Xaml + "Name"));
        Assert.Null(root.Attribute("Name"));
        Assert.Null(root.Attribute("DataContext"));
        var editor = Assert.Single(root.Descendants(Wpf + "TextBox"));

        var loweredBinding = (string?)editor.Attribute("Text");
        Assert.False(string.IsNullOrWhiteSpace(loweredBinding));
        Assert.DoesNotContain("wx:Control", loweredBinding, StringComparison.Ordinal);
        var output = loweredBinding + "\n" + fixture.Result.GeneratedSource;
        Assert.Contains("Source={", loweredBinding, StringComparison.Ordinal);
        Assert.Contains("PropertyPath(\"(0)\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains(sourceProperty, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.True(output.Contains("Mode=" + mode, StringComparison.Ordinal) ||
                    output.Contains("BindingMode." + mode, StringComparison.Ordinal),
            "The prepared binding must use the expected WPF binding mode.");
        if (updateTrigger.Length != 0)
            Assert.Contains(updateTrigger, output, StringComparison.Ordinal);
        Assert.DoesNotContain("ElementName", output, StringComparison.Ordinal);
        Assert.Contains("IRootObjectProvider", fixture.Result.GeneratedSource, StringComparison.Ordinal);

    }

    [Theory]
    [InlineData("MissingCaption")]
    [InlineData("PlainCaption")]
    [InlineData("LockedCaption, Mode=TwoWay")]
    [InlineData("Caption, ElementName=Other")]
    [InlineData("Caption, RelativeSource={RelativeSource Self}")]
    [InlineData("Caption, Source={x:Null}")]
    public void Rejects_unproven_or_replaced_WPF_property_sources(string arguments)
    {
        var fixture = Prepare($$"""<TextBox Text="{wx:Control {{arguments}}}" />""");

        AssertOwningControlFailure(fixture);
    }

    [Theory]
    [InlineData("""
        <ContentControl>
          <ContentControl.ContentTemplate>
            <DataTemplate><TextBlock Text="{wx:Control Caption}" /></DataTemplate>
          </ContentControl.ContentTemplate>
        </ContentControl>
        """)]
    [InlineData("""
        <Border>
          <Border.Resources>
            <TextBlock x:Key="CaptionPreview" Text="{wx:Control Caption}" />
          </Border.Resources>
        </Border>
        """)]
    [InlineData("""
        <TextBlock>
          <TextBlock.Style>
            <Style TargetType="TextBlock">
              <Setter Property="Text" Value="{wx:Control Caption}" />
            </Style>
          </TextBlock.Style>
        </TextBlock>
        """)]
    public void Rejects_targets_outside_the_eager_view_scope(string body)
    {
        AssertOwningControlFailure(Prepare(body));
    }

    [Fact]
    public void Rejects_a_binding_on_the_root_itself()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />", dataType: null,
            declarations: """Tag="{wx:Control Caption}" """, extraSource: Source);

        AssertOwningControlFailure(fixture);
    }

    [Fact]
    public void Rejects_classless_markup_with_no_owning_control()
    {
        var fixture = Prepare("<TextBlock />");
        var input = fixture.Input with
        {
            Text = """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:wx="urn:typed-xaml">
                  <TextBlock x:Key="CaptionPreview" Text="{wx:Control Caption}" />
                </ResourceDictionary>
                """
        };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);

        AssertOwningControlFailure(fixture with { Result = result });
    }

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, dataType: null, extraSource: Source);

    private static void AssertOwningControlFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item =>
            item.Id == "TX0215" && item.IsError && item.FilePath == NativeTestSchema.FilePath && item.Line > 0);
    }
}
