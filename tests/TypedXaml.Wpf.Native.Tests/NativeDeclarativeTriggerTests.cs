using System;
using System.Linq;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeDeclarativeTriggerTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";

    [Theory]
    [InlineData("Flag &amp;&amp; Count > 0")]
    [InlineData("{= Flag &amp;&amp; Count > 0}")]
    public void Lowers_the_condition_to_stock_WPF_with_setter_and_trigger_order_intact(string condition)
    {
        var fixture = Prepare(Style($$"""
            <DataTrigger Binding="{Binding Flag}" Value="False"><Setter Property="Tag" Value="first" /></DataTrigger>
            <wx:Trigger When="{{condition}}">
              <Setter Property="Background" Value="{StaticResource Accent}" />
              <Setter Property="Tag" Value="selected" />
            </wx:Trigger>
            <DataTrigger Binding="{Binding Count}" Value="0"><Setter Property="Tag" Value="last" /></DataTrigger>
            """));

        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Empty(root.Descendants(TypedXaml + "Trigger"));
        Assert.Contains(root.Descendants(Wpf + "SolidColorBrush"),
            brush => (string?)brush.Attribute(XName.Get("Key", NativeTestSchema.Xaml)) == "Accent");
        var triggers = Assert.Single(root.Descendants(Wpf + "Style.Triggers")).Elements().ToArray();
        Assert.Equal(3, triggers.Length);
        Assert.All(triggers, trigger => Assert.Equal(Wpf + "DataTrigger", trigger.Name));
        Assert.Equal("{Binding Flag}", (string?)triggers[0].Attribute("Binding"));
        Assert.Equal("{Binding Count}", (string?)triggers[2].Attribute("Binding"));
        var lowered = triggers[1];
        AssertPreparedTrigger(lowered);
        Assert.Collection(lowered.Descendants(Wpf + "Setter"), background =>
        {
            Assert.Equal("Background", (string?)background.Attribute("Property"));
            Assert.Equal("{StaticResource Accent}", (string?)background.Attribute("Value"));
        }, tag =>
        {
            Assert.Equal("Tag", (string?)tag.Attribute("Property"));
            Assert.Equal("selected", (string?)tag.Attribute("Value"));
        });
        Assert.Contains("__context.@Flag", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__context.@Count", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataTemplate", "")]
    [InlineData("ControlTemplate", " TargetType=\"ContentControl\"")]
    public void Lowers_owned_classless_template_triggers(string templateType, string templateOptions)
    {
        var fixture = PrepareDictionary($$"""
            <{{templateType}} x:Key="Body" wx:Scope.DataType="local:Model"{{templateOptions}}>
              <Border x:Name="Surface" />
              <{{templateType}}.Triggers>
                <wx:Trigger When="Flag">
                  <Setter TargetName="Surface" Property="Tag" Value="active" />
                </wx:Trigger>
              </{{templateType}}.Triggers>
            </{{templateType}}>
            """);

        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Empty(root.Descendants(TypedXaml + "Trigger"));
        var trigger = Assert.Single(Assert.Single(root.Descendants(Wpf + (templateType + ".Triggers"))).Elements());
        AssertPreparedTrigger(trigger);
        var setter = Assert.Single(trigger.Descendants(Wpf + "Setter"));
        Assert.Equal("Surface", (string?)setter.Attribute("TargetName"));
        Assert.Equal("active", (string?)setter.Attribute("Value"));
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("MissingFlag")]
    [InlineData("Flag &amp;&amp;")]
    public void Rejects_non_Boolean_or_invalid_conditions_at_the_authored_view(string condition)
    {
        var fixture = Prepare(Style($$"""
            <wx:Trigger When="{{condition}}"><Setter Property="Tag" Value="active" /></wx:Trigger>
            """));

        AssertFailure(fixture, "TX0201");
    }

    [Theory]
    [InlineData(" Binding=\"{Binding Flag}\"")]
    [InlineData(" Value=\"False\"")]
    public void Rejects_a_second_authored_condition(string extra)
    {
        var fixture = Prepare(Style($$"""
            <wx:Trigger When="Flag"{{extra}}><Setter Property="Tag" Value="active" /></wx:Trigger>
            """));

        AssertFailure(fixture, "TX0218");
    }

    [Fact]
    public void Rejects_a_trigger_outside_an_owned_triggers_collection()
    {
        var fixture = Prepare("""
            <Border>
              <Border.Resources>
                <wx:Trigger x:Key="DeferredTrigger" When="Flag"><Setter Property="Tag" Value="active" /></wx:Trigger>
              </Border.Resources>
            </Border>
            """);

        AssertFailure(fixture, "TX0218");
    }

    private static string Style(string content) => $$"""
        <Border>
          <Border.Style>
            <Style TargetType="Border" wx:Scope.DataType="local:Model">
              <Style.Resources>
                <SolidColorBrush x:Key="Accent" Color="SteelBlue" />
              </Style.Resources>
              <Style.Triggers>{{content}}</Style.Triggers>
            </Style>
          </Border.Style>
        </Border>
        """;

    private static NativeFixture Prepare(string body) => NativeTestSchema.Prepare(body, dataType: null);

    private static NativeFixture PrepareDictionary(string body)
    {
        var fixture = Prepare("<Border />");
        var input = fixture.Input with
        {
            Text = $$"""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:local="clr-namespace:NativePrepareFixture"
                                    xmlns:wx="urn:typed-xaml">
                  {{body}}
                </ResourceDictionary>
                """
        };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        return fixture with { Input = input, Result = result };
    }

    private static void AssertPreparedTrigger(XElement trigger)
    {
        Assert.Equal(Wpf + "DataTrigger", trigger.Name);
        Assert.Null(trigger.Attribute("When"));
        Assert.False(string.IsNullOrWhiteSpace((string?)trigger.Attribute("Binding")));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
    }

    private static void AssertFailure(NativeFixture fixture, string id)
    {
        fixture.AssertFailure(id);
        Assert.Contains(fixture.Result.Diagnostics, item =>
            item.Id == id && item.IsError && item.FilePath == fixture.Input.FilePath && item.Line > 0);
    }
}
