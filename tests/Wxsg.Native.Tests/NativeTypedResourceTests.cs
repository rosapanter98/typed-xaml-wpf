using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTypedResourceTests
{
    [Theory]
    [InlineData("<Border x:Key='Preview' Background='{StaticResource Accent}' />")]
    [InlineData("<Style TargetType='Button' x:Key='Preview'><Setter Property='Background' Value='{StaticResource ResourceKey=Accent}'/></Style>")]
    public void Static_resource_checks_direct_and_style_setter_types(string consumer)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <Color x:Key="Accent">Red</Color>
              {{consumer}}
            </UserControl.Resources>
            """);
        fixture.AssertFailure("TX0239");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains("Accent", error.Message, StringComparison.Ordinal);
        Assert.Contains("Brush", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Static_resource_checks_template_target_type()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
              <ControlTemplate x:Key="Editor" TargetType="TextBox"><Border/></ControlTemplate>
            </UserControl.Resources>
            <Button Template="{StaticResource Editor}"/>
            """);
        fixture.AssertFailure("TX0239");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains("TextBox", error.Message, StringComparison.Ordinal);
        Assert.Contains("Button", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Static_resource_honors_nearer_values_and_leaves_runtime_lookups_unchanged()
    {
        var fixture = Prepare("""
            <UserControl.Resources><Color x:Key="Accent">Red</Color></UserControl.Resources>
            <StackPanel>
              <Border Background="{DynamicResource Accent}"/>
              <Border Background="{StaticResource HostKey}"/>
              <Border Background="{StaticResource {x:Static SystemColors.ControlBrushKey}}"/>
              <StackPanel>
                <StackPanel.Resources><SolidColorBrush x:Key="Accent"/></StackPanel.Resources>
                <Border Background="{StaticResource Accent}"/>
              </StackPanel>
              <StackPanel>
                <StackPanel.Resources><ResourceDictionary Source="External.xaml"/></StackPanel.Resources>
                <Border Background="{StaticResource Accent}"/>
              </StackPanel>
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
        Assert.Contains("{DynamicResource Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("{StaticResource Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Marks_up_only_resource_keys_starting_with_an_unescaped_opening_brace()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <SolidColorBrush x:Key=" {Binding Source={x:Type ui:SourceLabel}}" />
              <SolidColorBrush x:Key="&#32;{x:Type ui:SourceLabel}" />
              <SolidColorBrush x:Key="{}{x:Type ui:SourceLabel}" />
              <SolidColorBrush x:Key="&#123;x:Type ui:SourceLabel}" />
            </UserControl.Resources>
            """, declarations: """xmlns:ui="urn:native-tests:controls" """);
        fixture.AssertSuccess(0);

        var entries = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("SolidColorBrush", NativeTestSchema.Presentation)).ToArray();
        var key = XName.Get("Key", NativeTestSchema.Xaml);
        Assert.Equal(" {Binding Source={x:Type ui:SourceLabel}}", (string?)entries[0].Attribute(key));
        Assert.Equal(" {x:Type ui:SourceLabel}", (string?)entries[1].Attribute(key));
        Assert.Equal("{}{x:Type ui:SourceLabel}", (string?)entries[2].Attribute(key));
        var typeKey = entries[3].Attribute(key)!.Value;
        Assert.StartsWith("{x:Type ", typeKey, StringComparison.Ordinal);
        Assert.EndsWith(":SourceLabel}", typeKey, StringComparison.Ordinal);
        var prefix = typeKey["{x:Type ".Length..typeKey.LastIndexOf(':')];
        Assert.Equal("clr-namespace:NativePrepareFixture.Mapped", entries[3].GetNamespaceOfPrefix(prefix)?.NamespaceName);
    }

    private const string DerivedDictionary = """
        namespace NativePrepareFixture;
        public sealed class ThemeDictionary : System.Windows.ResourceDictionary { }
        """;

    private const string ElementConstructionSource = """
        namespace NativePrepareFixture;
        public sealed class SeededBorder : System.Windows.Controls.Border
        {
            public SeededBorder() => Resources["Accent"] = System.Windows.Media.Brushes.Red;
        }
        public sealed class InitializedBorder : System.Windows.Controls.Border
        {
            public object State { get; } = new object();
        }
        public sealed class StaticInitializedBorder : System.Windows.Controls.Border
        {
            public static object State { get; } = new object();
        }
        public sealed class ImplicitBorder : System.Windows.Controls.Border
        {
            public const int Version = 1;
        }
        public sealed class MetadataSeededControl : System.Windows.Controls.Control
        {
            static MetadataSeededControl()
            {
                var template = new System.Windows.Controls.ControlTemplate(typeof(MetadataSeededControl));
                TemplateProperty.OverrideMetadata(typeof(MetadataSeededControl), new System.Windows.FrameworkPropertyMetadata(template));
            }

            protected override void OnTemplateChanged(System.Windows.Controls.ControlTemplate oldTemplate,
                System.Windows.Controls.ControlTemplate newTemplate)
            {
                base.OnTemplateChanged(oldTemplate, newTemplate);
                Resources["Accent"] = System.Windows.Media.Brushes.Red;
            }
        }
        """;

    [Fact]
    public void A_sole_stock_dictionary_replaces_owner_resources_even_if_keyed()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ResourceDictionary x:Key="Wrapped">
                    <SolidColorBrush x:Key="Accent" Color="Blue" />
                </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", App("""<Color x:Key="Accent" />"""));
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" x:Key=\"Wrapped\"")]
    public void A_sole_derived_dictionary_can_override_application_resources(string key)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <local:ThemeDictionary{{key}}>
                    <SolidColorBrush x:Key="Accent" Color="Blue" />
                </local:ThemeDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", [App("""<Color x:Key="Accent" />""")], [], DerivedDictionary);
        AssertUnverifiedLookup(fixture);
    }

    [Fact]
    public void A_reference_inside_a_derived_dictionary_does_not_use_the_application_type()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <local:ThemeDictionary>
                    <SolidColorBrush x:Key="Accent" Color="Blue" />
                    <Border x:Key="Preview" Background="{tx:Resource Accent}" />
                </local:ThemeDictionary>
            </UserControl.Resources>
            """, "urn:typed-xaml", [App("""<Color x:Key="Accent" />""")], [], DerivedDictionary);
        AssertUnverifiedLookup(fixture);
    }

    [Theory]
    [InlineData("StaticResource")]
    [InlineData("StaticResourceExtension")]
    public void An_object_form_markup_extension_can_replace_owner_resources(string element)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <ResourceDictionary>
                    <ResourceDictionary x:Key="Wrapped">
                        <SolidColorBrush x:Key="Accent" Color="Blue" />
                    </ResourceDictionary>
                </ResourceDictionary>
            </UserControl.Resources>
            <StackPanel>
                <StackPanel.Resources>
                    <{{element}} ResourceKey="Wrapped" />
                </StackPanel.Resources>
                <Border Background="{tx:Resource Accent}" />
            </StackPanel>
            """, "urn:typed-xaml", App("""<Color x:Key="Accent" />"""));
        AssertUnverifiedLookup(fixture);
    }

    [Fact]
    public void A_keyed_derived_dictionary_inside_a_stock_dictionary_remains_an_entry()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ResourceDictionary>
                    <local:ThemeDictionary x:Key="Wrapped">
                        <SolidColorBrush x:Key="Accent" Color="Blue" />
                    </local:ThemeDictionary>
                </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", [App("""<Color x:Key="Accent" />""")], [], DerivedDictionary);
        fixture.AssertFailure("TX0227");
        Assert.Contains(fixture.Result.Diagnostics, item =>
            item.Message.Contains("System.Windows.Media.Color", StringComparison.Ordinal));
    }

    private static void AssertUnverifiedLookup(NativeFixture fixture)
    {
        fixture.AssertSuccess(0);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0228" && !item.IsError);
        Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Button", "TextBox", false)]
    [InlineData("Button", "Control", true)]
    [InlineData("Run", "Button", false)]
    [InlineData("Run", "TextElement", true)]
    [InlineData("Button", "", true)]
    public void Checks_literal_style_targets_at_canonical_element_style_properties(
        string element, string styleTarget, bool compatible)
    {
        var declaration = styleTarget.Length == 0 ? "" : $$""" TargetType="{type:Type p:{{styleTarget}}}" """;
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <Style xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                       xmlns:type="http://schemas.microsoft.com/winfx/2006/xaml"
                       x:Key="Theme"{{declaration}} />
            </UserControl.Resources>
            <{{element}} Style="{tx:Resource Theme}" />
            """);
        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("Style=\"{StaticResource ResourceKey=Theme}\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var mismatch = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains("Theme", mismatch.Message, StringComparison.Ordinal);
            Assert.Contains(styleTarget, mismatch.Message, StringComparison.Ordinal);
            Assert.Contains(element, mismatch.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Template", "TargetType=\"TextBox\"", false)]
    [InlineData("p:Control.Template", "TargetType=\"{x:Type p:TextBox}\"", false)]
    [InlineData("Control.Template", "TargetType=\"Control\"", true)]
    [InlineData("Template", "TargetType=\"ButtonBase\"", true)]
    [InlineData("Template", "", true)]
    public void Checks_literal_control_template_targets_at_the_canonical_control_template_property(
        string property, string target, bool compatible)
    {
        var fixture = Prepare($$"""
            <StackPanel xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <StackPanel.Resources>
                    <ControlTemplate x:Key="Chrome" {{target}}><Border /></ControlTemplate>
                </StackPanel.Resources>
                <Button {{property}}="{tx:Resource Chrome}" />
            </StackPanel>
            """);
        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=Chrome}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var mismatch = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains("Chrome", mismatch.Message, StringComparison.Ordinal);
            Assert.Contains("TextBox", mismatch.Message, StringComparison.Ordinal);
            Assert.Contains("Button", mismatch.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false, false, "Button", "TextBox", false)]
    [InlineData(true, true, "Button", "TextBox", false)]
    [InlineData(false, true, "Button", "Control", true)]
    [InlineData(true, false, "Button", "local:SpecialButton", true)]
    [InlineData(true, true, "local:SpecialButton", "ButtonBase", true)]
    [InlineData(false, false, "Button", "", true)]
    public void Checks_disjoint_control_template_targets_in_direct_style_setters(
        bool classless, bool explicitSetters, string styleTarget, string templateTarget, bool compatible)
    {
        const string source = """
            namespace NativePrepareFixture;
            public sealed class SpecialButton : System.Windows.Controls.Button { }
            """;
        var property = explicitSetters ? "wpf:Control.Template" : "Template";
        var setter = $$"""<Setter Property="{{property}}" Value="{tx:Resource Chrome}" />""";
        if (explicitSetters)
            setter = """<wpf:Style.Setters xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation">""" +
                setter + "</wpf:Style.Setters>";
        var target = templateTarget.Length == 0 ? "" : $$""" TargetType="{{templateTarget}}" """;
        var resources = $$"""
            <ControlTemplate x:Key="Chrome"{{target}}><Border /></ControlTemplate>
            <Style xmlns:tx="urn:typed-xaml" x:Key="ButtonStyle" TargetType="{{styleTarget}}">
                {{setter}}
            </Style>
            """;

        var fixture = classless
            ? PrepareClasslessDictionary(resources, source)
            : Prepare("<UserControl.Resources>" + resources + "</UserControl.Resources>", "urn:typed-xaml", [], [], source);
        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=Chrome}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var diagnostic = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains("Chrome", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("TextBox", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("Button", diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true, "Chrome", "Button", "TX0227")]
    [InlineData(false, "Chrome", "Button", "TX0228")]
    [InlineData(false, "OtherChrome", "TextBox", "TX0227")]
    public void Template_setters_respect_the_order_of_their_own_style_dictionary(
        bool resourcesFirst, string ownKey, string outerTarget, string expected)
    {
        var ownResources = $$"""
            <Style.Resources>
                <ControlTemplate x:Key="{{ownKey}}" TargetType="TextBox"><Border /></ControlTemplate>
            </Style.Resources>
            """;
        const string setter = """
            <Style.Setters><Setter Property="Template" Value="{tx:Resource Chrome}" /></Style.Setters>
            """;
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <ControlTemplate x:Key="Chrome" TargetType="{{outerTarget}}"><Border /></ControlTemplate>
                <Style x:Key="ButtonStyle" TargetType="Button">
                    {{(resourcesFirst ? ownResources + setter : setter + ownResources)}}
                </Style>
            </UserControl.Resources>
            """);

        if (expected == "TX0227") fixture.AssertFailure(expected);
        else fixture.AssertSuccess(0);
        Assert.Equal(expected, Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData(true, "TX0227")]
    [InlineData(false, "TX0228")]
    public void Background_setter_only_trusts_a_style_resource_declared_before_it(bool resourcesFirst, string diagnostic)
    {
        const string resources = """<Style.Resources><Color x:Key="Accent">Blue</Color></Style.Resources>""";
        const string setters = """<Style.Setters><Setter Property="Background" Value="{tx:Resource Accent}" /></Style.Setters>""";
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <SolidColorBrush x:Key="Accent" Color="Red" />
                <Style x:Key="ButtonStyle" TargetType="Button">
                    {{(resourcesFirst ? resources + setters : setters + resources)}}
                </Style>
            </UserControl.Resources>
            """);

        if (resourcesFirst)
            fixture.AssertFailure(diagnostic);
        else
        {
            fixture.AssertSuccess(0);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        Assert.Equal(diagnostic, Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Fact]
    public void A_late_same_key_brush_does_not_disprove_the_earlier_control_template()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ControlTemplate x:Key="Chrome" TargetType="Button"><Border /></ControlTemplate>
                <Style x:Key="ButtonStyle" TargetType="Button">
                    <Style.Setters><Setter Property="Template" Value="{tx:Resource Chrome}" /></Style.Setters>
                    <Style.Resources><SolidColorBrush x:Key="Chrome" Color="Blue" /></Style.Resources>
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("Control.Template", true)]
    [InlineData("Tag", false)]
    public void A_later_setter_avoids_a_template_target_mismatch_only_if_it_can_replace_that_property(
        string laterProperty, bool supersedes)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <ControlTemplate x:Key="ForTextBox" TargetType="TextBox"><Border /></ControlTemplate>
                <ControlTemplate x:Key="ForButton" TargetType="Button"><Border /></ControlTemplate>
                <Style x:Key="ButtonStyle" TargetType="Button">
                    <Setter Property="Template" Value="{tx:Resource ForTextBox}" />
                    <Setter Property="{{laterProperty}}" Value="{StaticResource ForButton}" />
                </Style>
            </UserControl.Resources>
            """);
        if (supersedes)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("ForTextBox", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_same_named_dependency_property_alias_can_supersede_the_stock_template_setter()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ControlTemplate x:Key="ForTextBox" TargetType="TextBox"><Border /></ControlTemplate>
                <ControlTemplate x:Key="ForButton" TargetType="Button"><Border /></ControlTemplate>
                <Style x:Key="ButtonStyle" TargetType="local:AliasButton">
                    <Setter Property="Control.Template" Value="{tx:Resource ForTextBox}" />
                    <Setter Property="local:AliasButton.Template" Value="{StaticResource ForButton}" />
                </Style>
            </UserControl.Resources>
            """, "urn:typed-xaml", [], [], """
            using System.Windows;
            using System.Windows.Controls;
            namespace NativePrepareFixture;
            public sealed class AliasButton : Button
            {
                public new static readonly DependencyProperty TemplateProperty = Control.TemplateProperty.AddOwner(typeof(AliasButton));
                public new ControlTemplate? Template
                {
                    get => (ControlTemplate?)GetValue(TemplateProperty);
                    set => SetValue(TemplateProperty, value);
                }
            }
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void A_custom_template_dependency_property_does_not_use_the_stock_control_template_contract()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ControlTemplate x:Key="Chrome" TargetType="TextBox"><Border /></ControlTemplate>
                <Style x:Key="CustomStyle" TargetType="local:CustomControl">
                    <Setter Property="Template" Value="{tx:Resource Chrome}" />
                </Style>
            </UserControl.Resources>
            """, "urn:typed-xaml", [], [], """
            using System.Windows;
            using System.Windows.Controls;
            namespace NativePrepareFixture;
            public sealed class CustomControl : Button
            {
                public new static readonly DependencyProperty TemplateProperty =
                    DependencyProperty.Register(nameof(Template), typeof(ControlTemplate), typeof(CustomControl));
                public new ControlTemplate? Template
                {
                    get => (ControlTemplate?)GetValue(TemplateProperty);
                    set => SetValue(TemplateProperty, value);
                }
            }
            """);

        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void A_template_setter_retains_ordinary_resource_value_type_validation()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <SolidColorBrush x:Key="Chrome" Color="Blue" />
                <Style x:Key="ButtonStyle" TargetType="Button">
                    <Setter Property="Template" Value="{tx:Resource Chrome}" />
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertFailure("TX0227");
        Assert.Contains("has value type 'System.Windows.Media.SolidColorBrush'",
            Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    private static NativeFixture PrepareClasslessDictionary(string resources, string extraSource)
    {
        var fixture = NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource);
        var input = Dictionary("Themes/Controls.xaml", resources);
        input = input with { Text = input.Text.Replace("<ResourceDictionary ",
            "<ResourceDictionary xmlns:local=\"clr-namespace:NativePrepareFixture\" ", StringComparison.Ordinal) };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken);
        return fixture with { Input = input, Result = result };
    }

    [Fact]
    public void Control_template_target_object_uses_its_own_lexical_namespace()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <ControlTemplate x:Key="Chrome">
                    <ControlTemplate.TargetType>
                        <x:Type xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TypeName="p:TextBox" />
                    </ControlTemplate.TargetType>
                    <Border />
                </ControlTemplate>
            </UserControl.Resources>
            <Button Template="{tx:Resource Chrome}" />
            """);
        fixture.AssertFailure("TX0227");
        Assert.Contains("TextBox", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Template", true)]
    [InlineData("p:Control.Template", false)]
    public void A_hidden_template_property_is_distinct_from_a_qualified_stock_template_property(
        string property, bool compatible)
    {
        var fixture = Prepare($$"""
            <StackPanel xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <StackPanel.Resources>
                    <ControlTemplate x:Key="Chrome" TargetType="TextBox"><Border /></ControlTemplate>
                </StackPanel.Resources>
                <local:TemplateHolder {{property}}="{tx:Resource Chrome}" />
            </StackPanel>
            """, "urn:typed-xaml", [], [], """
            namespace NativePrepareFixture;
            public sealed class TemplateHolder : System.Windows.Controls.Button
            {
                public new System.Windows.Controls.ControlTemplate? Template { get; set; }
            }
            """);
        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("TemplateHolder", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_custom_control_template_keeps_its_runtime_target_contract()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <local:CustomTemplate x:Key="Chrome" TargetType="TextBox"><Border /></local:CustomTemplate>
            </UserControl.Resources>
            <Button Template="{tx:Resource Chrome}" />
            """, "urn:typed-xaml", [], [], """
            namespace NativePrepareFixture;
            public class CustomTemplate : System.Windows.Controls.ControlTemplate
            {
                protected override void ValidateTemplatedParent(System.Windows.FrameworkElement templatedParent) { }
            }
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void A_later_requesting_control_dictionary_can_leave_the_template_target_unverified()
    {
        var fixture = Prepare("""
            <StackPanel>
                <StackPanel.Resources>
                    <ControlTemplate x:Key="Chrome" TargetType="Button"><Border /></ControlTemplate>
                </StackPanel.Resources>
                <Button Template="{tx:Resource Chrome}">
                    <Button.Resources>
                        <ControlTemplate x:Key="Chrome" TargetType="TextBox"><Border /></ControlTemplate>
                    </Button.Resources>
                </Button>
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("local:HydratedView", true)]
    [InlineData("UserControl", true)]
    [InlineData("Button", false)]
    public void A_class_backed_template_receiver_can_be_hydrated_into_a_subclass(string target, bool compatible)
    {
        var fixture = NativeTestSchema.Prepare("", dataType: null, declarations: """Template="{wx:Resource Chrome}" """,
            extraSource: "namespace NativePrepareFixture; public sealed class HydratedView : View { }");
        var compiler = CreateCompiler(fixture, [
            App($$"""<ControlTemplate x:Key="Chrome" TargetType="{{target}}"><Border /></ControlTemplate>""")
            ], []);
        fixture = fixture with { Result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken) };

        if (compatible) fixture.AssertSuccess(0);
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("NativePrepareFixture.View", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("TextBox", false)]
    [InlineData("Control", true)]
    [InlineData("Button", true)]
    public void Checks_style_based_on_the_resolved_earlier_dictionary_entry(string baseTarget, bool compatible)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
                <Style x:Key="Base" TargetType="{{baseTarget}}" />
                <Style x:Key="Theme" TargetType="Button" BasedOn="{tx:Resource Base}" />
            </UserControl.Resources>
            <Button Style="{tx:Resource Theme}" />
            """);
        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("BasedOn=\"{StaticResource ResourceKey=Base}\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var mismatch = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains("Base", mismatch.Message, StringComparison.Ordinal);
            Assert.Contains(baseTarget, mismatch.Message, StringComparison.Ordinal);
            Assert.Contains("Button", mismatch.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Style", "Button")]
    [InlineData("Template", "Button")]
    [InlineData("Style", "TextBox")]
    [InlineData("Template", "TextBox")]
    public void Compact_entries_keep_their_target_type_across_merged_dictionaries(string kind, string target)
    {
        var theme = Dictionary("Themes/Common.xaml",
            $"<tx:{kind} xmlns:tx='urn:typed-xaml' x:Key='Theme' TargetType='{target}'>" +
            (kind == "Template" ? "<Border/>" : "") + $"</tx:{kind}>");
        const string ns = "urn:typed-xaml";
        var view = $$"""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="../Themes/Common.xaml" />
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Button {{kind}}="{tx:Resource Theme}" />
            """;
        var fixture = Prepare(view, ns, theme);
        var bare = theme with { Text = theme.Text.Replace(" xmlns:tx='urn:typed-xaml'", "").Replace("tx:", "") };
        var implicitFixture = Prepare(view, ns, [bare], [], implicitProperties: true);
        Assert.Equal(fixture.Result.Success, implicitFixture.Result.Success);
        Assert.Equal(fixture.Result.Diagnostics.Select(d => d.Id), implicitFixture.Result.Diagnostics.Select(d => d.Id));
        if (target == "Button")
        {
            fixture.AssertSuccess(0);
            Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0228");
        }
        else fixture.AssertFailure("TX0227");
    }

    [Fact]
    public void A_style_override_in_the_later_merge_sets_the_required_target_type()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="../Themes/Common.xaml" />
                  <ResourceDictionary Source="../Themes/Override.xaml" />
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Button Style="{tx:Resource Theme}" />
            """, "urn:typed-xaml", Dictionary("Themes/Common.xaml", """<Style x:Key="Theme" TargetType="Control" />"""),
            Dictionary("Themes/Override.xaml", """
                <Style xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation" x:Key="Theme">
                    <Style.TargetType><x:Type TypeName="p:TextBox" /></Style.TargetType>
                </Style>
                """));
        fixture.AssertFailure("TX0227");
        Assert.Contains("TextBox", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Based_on_does_not_skip_unknown_resources_contributed_by_an_ancestor_style()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <Style x:Key="Base" TargetType="TextBox" />
                <Style x:Key="Owner" TargetType="Button" BasedOn="{StaticResource RuntimeBase}">
                    <Style.Resources>
                        <Style x:Key="Nested" TargetType="Button" BasedOn="{tx:Resource Base}" />
                    </Style.Resources>
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("Theme", true)]
    [InlineData("Other", false)]
    public void A_direct_style_attribute_defers_if_later_own_resources_can_supply_its_key(
        string ownKey, bool mayShadow)
    {
        var ancestorTarget = mayShadow ? "Button" : "TextBox";
        var fixture = Prepare($$"""
            <StackPanel>
                <StackPanel.Resources>
                    <Style x:Key="Theme" TargetType="{{ancestorTarget}}" />
                </StackPanel.Resources>
                <Button Style="{tx:Resource Theme}">
                    <Button.Resources><Style x:Key="{{ownKey}}" TargetType="TextBox" /></Button.Resources>
                </Button>
            </StackPanel>
            """);

        if (mayShadow)
        {
            fixture.AssertSuccess(0);
            Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("TextBox", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Based_on_defers_to_wpf_when_the_own_style_resources_may_not_be_ambient_yet()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <Style x:Key="Base" TargetType="Control" />
                <Style x:Key="Theme" TargetType="Button" BasedOn="{tx:Resource Base}">
                    <Style.Resources><Style x:Key="Base" TargetType="TextBox" /></Style.Resources>
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("local:HydratedView", true)]
    [InlineData("UserControl", true)]
    [InlineData("Button", false)]
    public void A_class_backed_root_can_be_hydrated_into_a_subclass(string styleTarget, bool compatible)
    {
        var fixture = NativeTestSchema.Prepare("", dataType: null, declarations: """Style="{wx:Resource Theme}" """, extraSource: """
            namespace NativePrepareFixture;
            public sealed class HydratedView : View { }
            """);
        var compiler = CreateCompiler(fixture, [App($$"""<Style x:Key="Theme" TargetType="{{styleTarget}}" />""")], []);
        fixture = fixture with { Result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken) };

        if (compatible) fixture.AssertSuccess(0);
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("NativePrepareFixture.View", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_hidden_custom_style_property_does_not_impose_the_wpf_target_type_rule()
    {
        var fixture = Prepare("""
            <UserControl.Resources><Style x:Key="Theme" TargetType="TextBox" /></UserControl.Resources>
            <local:StyleHolder Style="{tx:Resource Theme}" />
            """, "urn:typed-xaml", [], [], """
            namespace NativePrepareFixture;
            public sealed class StyleHolder : System.Windows.Controls.Button
            {
                public new System.Windows.Style? Style { get; set; }
            }
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void Resource_lowers_without_a_generated_factory()
    {
        var fixture = Prepare("""
            <UserControl.Resources><SolidColorBrush x:Key="Accent, primary" Color="Blue" /></UserControl.Resources>
            <Border Background="{tx:Resource Key='Accent, primary'}" />
            """, "urn:typed-xaml");
        fixture.AssertSuccess(0);
        var border = XDocument.Parse(fixture.Result.PreparedXaml).Root!.Elements().Last();
        Assert.Equal("{StaticResource ResourceKey='Accent, primary'}", border.Attribute("Background")?.Value);
    }

    [Fact]
    public void Nearest_dictionary_shadows_an_application_resource_of_the_right_type()
    {
        var fixture = Prepare("""
            <StackPanel>
              <StackPanel.Resources><Color x:Key="Accent" A="255" R="0" G="0" B="255" /></StackPanel.Resources>
              <Border Background="{tx:Resource Accent}" />
            </StackPanel>
            """, "urn:typed-xaml",
            App("""<SolidColorBrush x:Key="Accent" Color="Blue" />"""));
        fixture.AssertFailure("TX0227");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("System.Windows.Media.Color", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("requester")]
    [InlineData("implicit child")]
    [InlineData("explicit child")]
    public void Later_element_resources_do_not_shadow_the_application_dictionary(string scope)
    {
        const string request = """<Border Background="{tx:Resource Accent}" />""";
        const string resources = """<Border.Resources><Color x:Key="Accent" /></Border.Resources>""";
        var body = scope switch
        {
            "requester" => """<Border Background="{tx:Resource Accent}">""" + resources + "</Border>",
            "implicit child" => "<Border>" + request + resources + "</Border>",
            _ => "<Border><Border.Child>" + request + "</Border.Child>" + resources + "</Border>"
        };
        var fixture = Prepare(body, "urn:typed-xaml",
            App("""<SolidColorBrush x:Key="Accent" Color="Red" />"""));

        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Element_resource_type_errors_match_the_dictionary_available_at_the_request(bool localFirst)
    {
        const string child = """<Border Background="{tx:Resource Accent}" />""";
        var local = localFirst ? """<Color x:Key="Accent" />""" : """<SolidColorBrush x:Key="Accent" Color="Blue" />""";
        var app = localFirst ? """<SolidColorBrush x:Key="Accent" Color="Red" />""" : """<Color x:Key="Accent" />""";
        var resources = "<Border.Resources>" + local + "</Border.Resources>";
        var contents = localFirst ? resources + child : child + resources;
        var fixture = Prepare("<Border>" + contents + "</Border>", "urn:typed-xaml", App(app));

        fixture.AssertFailure("TX0227");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("System.Windows.Media.Color", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("local:SeededBorder", true)]
    [InlineData("local:InitializedBorder", true)]
    [InlineData("local:StaticInitializedBorder", true)]
    [InlineData("local:MetadataSeededControl", true)]
    [InlineData("local:ImplicitBorder", false)]
    [InlineData("Border", false)]
    public void Resources_from_unproven_element_construction_can_shadow_an_outer_dictionary(string element, bool defer)
    {
        var fixture = Prepare($$"""
            <Grid>
              <Grid.Resources><Color x:Key="Accent">Blue</Color></Grid.Resources>
              <{{element}} Background="{tx:Resource Accent}" />
            </Grid>
            """, "urn:typed-xaml", [], [], ElementConstructionSource);

        if (defer)
        {
            fixture.AssertSuccess(0);
            Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("System.Windows.Media.Color", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Style", "Style", "Theme", false)]
    [InlineData("Style", "Style", "Theme", true)]
    [InlineData("Template", "ControlTemplate", "Chrome", false)]
    [InlineData("Template", "ControlTemplate", "Chrome", true)]
    public void Constructor_resources_can_shadow_a_style_or_template_from_an_outer_dictionary(
        string property, string resourceType, string key, bool laterDictionary)
    {
        var resources = laterDictionary ? """
            <Button.Resources><ResourceDictionary><SolidColorBrush x:Key="Other" Color="Green" /></ResourceDictionary></Button.Resources>
            """ : "";
        var fixture = Prepare($$"""
            <Grid>
              <Grid.Resources><{{resourceType}} x:Key="{{key}}" TargetType="TextBox" /></Grid.Resources>
              <local:SeededButton {{property}}="{tx:Resource {{key}}}">{{resources}}</local:SeededButton>
            </Grid>
            """, "urn:typed-xaml", [], [], """
            namespace NativePrepareFixture;
            public sealed class SeededButton : System.Windows.Controls.Button
            {
                public SeededButton()
                {
                    Resources["Theme"] = new System.Windows.Style(typeof(System.Windows.Controls.Button));
                    Resources["Chrome"] = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button));
                }
            }
            """);

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
        Assert.Contains("{StaticResource ResourceKey=" + key + "}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Accent")]
    [InlineData("Other")]
    public void Custom_element_construction_can_supply_the_key_before_later_resources(string authoredKey)
    {
        var fixture = Prepare($$"""
            <local:SeededBorder Background="{tx:Resource Accent}">
              <Border.Resources>
                <ResourceDictionary><SolidColorBrush x:Key="{{authoredKey}}" Color="Green" /></ResourceDictionary>
              </Border.Resources>
            </local:SeededBorder>
            """, "urn:typed-xaml", [App("""<Color x:Key="Accent" />""")], [], ElementConstructionSource);

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData("public View() { Resources[\"Accent\"] = System.Windows.Media.Brushes.Red; InitializeComponent(); }", true)]
    [InlineData("public View() => InitializeComponent();", false)]
    [InlineData("public View() : base() { this.InitializeComponent(); DataContext = new object(); }", false)]
    [InlineData("public View() { InitializeComponent(); void InitializeComponent() { Resources[\"Accent\"] = System.Windows.Media.Brushes.Red; } }", true)]
    public void Class_backed_root_can_supply_resources_before_component_initialization(string constructor, bool defer)
    {
        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            [App("""<Color x:Key="Accent">Blue</Color>""")], [], preMarkupSource: CSharpSyntaxTree.ParseText($$"""
            namespace NativePrepareFixture;
            public partial class View
            {
                {{constructor}}
            }
            """));

        if (defer)
        {
            fixture.AssertSuccess(0);
            Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("System.Windows.Media.Color", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("public App() => Resources[\"Accent\"] = System.Windows.Media.Brushes.Red;", "", "")]
    [InlineData("public App() { InitializeComponent(); Resources[\"Accent\"] = System.Windows.Media.Brushes.Red; }", "", "<Color x:Key='Accent'>Blue</Color>")]
    [InlineData("protected override void OnStartup(System.Windows.StartupEventArgs e) { Resources[\"Accent\"] = System.Windows.Media.Brushes.Red; base.OnStartup(e); }", "", "<Color x:Key='Accent'>Blue</Color>")]
    [InlineData("private void ApplyTheme(object sender, System.Windows.StartupEventArgs e) => Resources[\"Accent\"] = System.Windows.Media.Brushes.Red;", " Startup='ApplyTheme'", "")]
    [InlineData("protected override void OnActivated(System.EventArgs e) => Resources[\"Accent\"] = System.Windows.Media.Brushes.Red;", "", "<Color x:Key='Accent'>Blue</Color>")]
    [InlineData("private void ApplyTheme(object sender, System.EventArgs e) => Resources[\"Accent\"] = System.Windows.Media.Brushes.Red;", " Activated='ApplyTheme'", "")]
    public void An_application_can_supply_or_replace_a_resource_before_a_later_view(
        string appCode, string appAttributes, string resources)
    {
        var fixture = PrepareUsingClassBackedApp(appCode, appAttributes, resources);
        AssertUnverifiedLookup(fixture);
        Assert.Single(fixture.Result.Diagnostics);
    }

    [Fact]
    public void An_application_can_replace_a_resource_from_inline_startup_code()
    {
        var app = new XamlFileInput("Shell/App.xaml", "Shell/App.xaml", "ApplicationDefinition", $$"""
            <Application xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}" x:Class="NativePrepareFixture.App">
                <x:Code><![CDATA[
                    protected override void OnStartup(System.Windows.StartupEventArgs e)
                    {
                        Resources["Accent"] = System.Windows.Media.Brushes.Red;
                        base.OnStartup(e);
                    }
                ]]></x:Code>
                <Application.Resources><Color x:Key="Accent">Blue</Color></Application.Resources>
            </Application>
            """);
        AssertUnverifiedLookup(Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml", app));
    }

    [Theory]
    [InlineData("")]
    [InlineData("public App() { }")]
    [InlineData("public App() => InitializeComponent();")]
    public void A_static_application_keeps_its_authored_type_check(string appCode)
    {
        var fixture = PrepareUsingClassBackedApp(appCode, "", "<Color x:Key='Accent'>Blue</Color>");
        fixture.AssertFailure("TX0227");
        Assert.Contains("System.Windows.Media.Color", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compatible_application_key_does_not_warn_when_startup_is_authored()
    {
        var fixture = PrepareUsingClassBackedApp(
            "protected override void OnStartup(System.Windows.StartupEventArgs e) => base.OnStartup(e);",
            "", "<SolidColorBrush x:Key='Accent' Color='Blue' />");
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void A_view_resource_takes_precedence_over_an_application_startup_change()
    {
        var fixture = PrepareUsingClassBackedApp(
            "public App() => Resources[\"Accent\"] = System.Windows.Media.Brushes.Red;",
            "", "", """
            <UserControl.Resources><Color x:Key="Accent">Blue</Color></UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """);
        fixture.AssertFailure("TX0227");
        Assert.Contains("System.Windows.Media.Color", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    private static NativeFixture PrepareUsingClassBackedApp(string appCode, string appAttributes, string resources,
        string body = """<Border Background="{tx:Resource Accent}" />""")
    {
        var app = App(resources);
        app = app with
        {
            Text = app.Text.Replace("<Application ", "<Application x:Class='NativePrepareFixture.App'" + appAttributes + " ",
                StringComparison.Ordinal)
        };
        return Prepare(body, "urn:typed-xaml", [app], [], preMarkupSource: CSharpSyntaxTree.ParseText($$"""
            namespace NativePrepareFixture;
            public partial class App : System.Windows.Application
            {
                {{appCode}}
            }
            """));
    }

    [Fact]
    public void Class_backed_window_can_supply_resources_before_component_initialization()
    {
        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            [App("""<Color x:Key="Accent">Blue</Color>""")], [], rootType: "Window", className: "NativePrepareFixture.ProbeWindow",
            preMarkupSource: CSharpSyntaxTree.ParseText("""
                namespace NativePrepareFixture;
                public partial class ProbeWindow : System.Windows.Window
                {
                    public ProbeWindow()
                    {
                        Resources["Accent"] = System.Windows.Media.Brushes.Red;
                        InitializeComponent();
                    }
                }
                """));

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
        Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_viewModel = viewModel; this._layoutStore = layoutStore;", true, true)]
    [InlineData("_viewModel = viewModel; this._layoutStore = layoutStore;", true, false)]
    [InlineData("ViewModel = viewModel;", false, false)]
    [InlineData("_viewModel = InitializeViewModel(viewModel);", false, false)]
    [InlineData("_converted = viewModel;", false, false)]
    [InlineData("if (viewModel is not null) _viewModel = viewModel;", false, false)]
    public void Window_with_parameter_to_field_stores_can_validate_application_resources(
        string setup, bool proven, bool compatible)
    {
        var application = compatible ? """<SolidColorBrush x:Key="Accent" Color="Blue" />"""
            : """<Color x:Key="Accent">Blue</Color>""";
        var fixture = Prepare("""
            <Window.Resources><SolidColorBrush x:Key="Other" Color="Green" /></Window.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", [App(application)], [], rootType: "Window", className: "NativePrepareFixture.ProbeWindow",
            preMarkupSource: CSharpSyntaxTree.ParseText($$"""
                namespace NativePrepareFixture;
                public sealed class WorkspaceViewModel
                {
                    public static implicit operator ConvertedModel(WorkspaceViewModel model) => new ConvertedModel();
                }
                public sealed class ConvertedModel { }
                public sealed class LayoutStore { }
                public partial class ProbeWindow : System.Windows.Window
                {
                    private readonly WorkspaceViewModel? _viewModel;
                    private readonly LayoutStore? _layoutStore;
                    private readonly ConvertedModel? _converted;

                    public ProbeWindow(WorkspaceViewModel viewModel, LayoutStore layoutStore)
                    {
                        {{setup}}
                        InitializeComponent();
                        DataContext = viewModel;
                    }

                    private WorkspaceViewModel ViewModel
                    {
                        set => Resources["Accent"] = System.Windows.Media.Brushes.Red;
                    }

                    private WorkspaceViewModel InitializeViewModel(WorkspaceViewModel viewModel)
                    {
                        Resources["Accent"] = System.Windows.Media.Brushes.Red;
                        return viewModel;
                    }
                }
                """));

        if (proven && !compatible)
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("System.Windows.Media.Color", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertSuccess(0);
            if (proven) Assert.Empty(fixture.Result.Diagnostics);
            else Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inline_resources_keep_constructor_entries_and_an_explicit_dictionary_replaces_them(bool explicitDictionary)
    {
        const string other = """<SolidColorBrush x:Key="Other" Color="Green" />""";
        var entries = explicitDictionary ? "<ResourceDictionary>" + other + "</ResourceDictionary>" : other;
        var fixture = Prepare($$"""
            <Grid>
              <Grid.Resources><Color x:Key="Accent">Blue</Color></Grid.Resources>
              <local:SeededBorder>
                <Border.Resources>{{entries}}</Border.Resources>
                <Border Background="{tx:Resource Accent}" />
              </local:SeededBorder>
            </Grid>
            """, "urn:typed-xaml", [], [], ElementConstructionSource);

        if (explicitDictionary)
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("System.Windows.Media.Color", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertSuccess(0);
            Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Class_backed_root_can_supply_the_key_before_later_resources()
    {
        var fixture = Prepare("""
            <Border Background="{tx:Resource Accent}" />
            <UserControl.Resources>
              <ResourceDictionary><SolidColorBrush x:Key="Other" Color="Green" /></ResourceDictionary>
            </UserControl.Resources>
            """, "urn:typed-xaml", [App("""<Color x:Key="Accent" />""")], [],
            """
            namespace NativePrepareFixture
            {
                public partial class View
                {
                    public View() => Resources["Accent"] = System.Windows.Media.Brushes.Red;
                }
            }
            """);

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData(false, false, false, "TX0228")]
    [InlineData(true, false, false, "TX0228")]
    [InlineData(false, true, false, "TX0227")]
    [InlineData(false, true, true, null)]
    public void A_sourced_class_backed_dictionary_can_replace_its_authored_entries(
        bool referenced, bool initializationOnly, bool authoredBrush, string? diagnostic)
    {
        var dictionary = Dictionary("Themes/Colors.xaml", authoredBrush
            ? """<SolidColorBrush x:Key="Accent" Color="Blue" />"""
            : """<Color x:Key="Accent">Blue</Color>""");
        dictionary = dictionary with { Text = dictionary.Text.Replace("<ResourceDictionary ",
            "<ResourceDictionary x:Class='NativePrepareFixture.Theme' ", StringComparison.Ordinal) };
        var code = CSharpSyntaxTree.ParseText($$"""
            namespace NativePrepareFixture;
            public partial class Theme : System.Windows.ResourceDictionary
            {
                public Theme() { InitializeComponent(); {{(initializationOnly ? "" : """this["Accent"] = System.Windows.Media.Brushes.Gold;""")}} }
            }
            """);
        var path = referenced ? "/ThemeLibrary;component/Themes/Colors.xaml" : "../Themes/Colors.xaml";
        var fixture = Prepare(ResourceFromMergedDictionary(path), "urn:typed-xaml",
            referenced ? [] : [dictionary], referenced ? [("ThemeLibrary", dictionary)] : [], preMarkupSource: code);

        if (diagnostic == "TX0228") AssertUnverifiedLookup(fixture);
        else if (diagnostic is not null) fixture.AssertFailure(diagnostic);
        else
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
    }

    [Fact]
    public void A_sourced_dictionary_can_replace_a_value_in_its_initialization_callback()
    {
        var dictionary = Dictionary("Themes/Colors.xaml", """<Color x:Key="Accent">Red</Color>""");
        dictionary = dictionary with { Text = dictionary.Text.Replace("<ResourceDictionary ",
            "<ResourceDictionary x:Class='NativePrepareFixture.Theme' ", StringComparison.Ordinal) };
        var code = CSharpSyntaxTree.ParseText("""
            namespace NativePrepareFixture;
            public partial class Theme : System.Windows.ResourceDictionary, System.ComponentModel.ISupportInitialize
            {
                public Theme() => InitializeComponent();
                void System.ComponentModel.ISupportInitialize.BeginInit() { }
                void System.ComponentModel.ISupportInitialize.EndInit() => this["Accent"] = System.Windows.Media.Brushes.Gold;
            }
            """);
        AssertUnverifiedLookup(Prepare(ResourceFromMergedDictionary("../Themes/Colors.xaml"), "urn:typed-xaml",
            [dictionary], [], preMarkupSource: code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_later_merge_still_overrides_a_sourced_class_backed_dictionary(bool brush)
    {
        var dictionary = Dictionary("Themes/Colors.xaml", """<Color x:Key="Accent">Red</Color>""");
        dictionary = dictionary with { Text = dictionary.Text.Replace("<ResourceDictionary ",
            "<ResourceDictionary x:Class='Library.Theme' ", StringComparison.Ordinal) };
        var winner = brush ? """<SolidColorBrush x:Key="Accent" Color="Blue" />""" : """<Color x:Key="Accent">Blue</Color>""";
        var body = ResourceFromMergedDictionary("/ThemeLibrary;component/Themes/Colors.xaml").Replace(
            "</ResourceDictionary.MergedDictionaries>", $"<ResourceDictionary>{winner}</ResourceDictionary></ResourceDictionary.MergedDictionaries>",
            StringComparison.Ordinal);
        var fixture = Prepare(body, "urn:typed-xaml", [], [("ThemeLibrary", dictionary)]);
        if (!brush) fixture.AssertFailure("TX0227");
        else
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
    }

    [Fact]
    public void Application_relative_and_local_pack_dictionaries_follow_reverse_merge_order()
    {
        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            App("""
                <ResourceDictionary>
                  <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="../Themes/Earlier.xaml" />
                    <ResourceDictionary Source="pack://application:,,,/Themes/Later.xaml" />
                  </ResourceDictionary.MergedDictionaries>
                </ResourceDictionary>
                """),
            Dictionary("Themes/Earlier.xaml", """<Color x:Key="Accent" />"""),
            Dictionary("Themes/Later.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />"""));
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Theory]
    [InlineData("ComponentResourceKey", "Accent", false, null)]
    [InlineData("wpf:ComponentResourceKey", "Accent", false, null)]
    [InlineData("clr:ComponentResourceKey", "Accent", false, null)]
    [InlineData("ComponentResourceKey", "Accent", true, "cannot be assigned")]
    [InlineData("ComponentResourceKey", "MissingAccent", false, "was not found")]
    public void Stock_component_keys_do_not_hide_earlier_merged_string_keys(
        string extension, string key, bool incompatible, string? expectedError)
    {
        var componentKey = "{" + extension + " TypeInTargetAssembly={x:Type Border}, ResourceId=Accent}";
        var fixture = PrepareWithOverridingTheme(key, componentKey, incompatible);
        if (expectedError is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains(expectedError, Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("{x:Static SystemColors.HighlightBrushKey}", "Accent", false, null)]
    [InlineData("{x:Static Member=wpf:SystemColors.HighlightBrushKey}", "Accent", true, "cannot be assigned")]
    [InlineData("{x:Static clr:SystemColors.WindowBrushKey}", "MissingAccent", false, "was not found")]
    public void System_color_resource_keys_do_not_mask_earlier_string_keys(
        string markupKey, string key, bool incompatible, string? expectedError)
    {
        var fixture = PrepareWithOverridingTheme(key, markupKey, incompatible);
        if (expectedError is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains(expectedError, Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("{x:Static local:ThemeKeys.Accent}", "Accent", true, false, null)]
    [InlineData("{x:Static local:ThemeKeys.Accent}", "Accent", false, true, "cannot be assigned")]
    [InlineData("{x:Static Member=local:ThemeKeys.Other}", "Accent", true, false, "cannot be assigned")]
    [InlineData("{x:Static Member=local:ThemeKeys.Other}", "MissingAccent", false, false, "was not found")]
    public void Local_constant_string_keys_follow_wpf_merge_order(
        string markupKey, string key, bool incompatible, bool overrideIncompatible, string? expectedError)
    {
        const string keys = """
            namespace NativePrepareFixture;
            public static class ThemeKeys
            {
                public const string Accent = "Accent";
                public const string Other = "Other";
            }
            """;
        var fixture = PrepareWithOverridingTheme(key, markupKey, incompatible, keys, overrideIncompatible);
        if (expectedError is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains(expectedError, Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("{x:Static SystemColors.MissingBrushKey}")]
    [InlineData("{local:ComponentResourceKey}")]
    [InlineData("{x:Static local:ThemeKeys.Accent}")]
    [InlineData("{x:Static local:ThemeKeys.ReadonlyAccent}")]
    [InlineData("{local:Static local:ThemeKeys.ConstantAccent}")]
    [InlineData("{x:Static foreign:ThemeKeys.ConstantAccent}")]
    [InlineData("{x:Static local:ThemeKeys.PrivateAccent}")]
    [InlineData("{x:Static local:ThemeKeys.MissingAccent}")]
    [InlineData("{x:Static local:ThemeKeys.NullAccent}")]
    public void Runtime_string_keys_can_still_hide_earlier_merged_string_keys(string markupKey)
    {
        const string controls = """
            namespace NativePrepareFixture;

            public sealed class ComponentResourceKey : System.Windows.ComponentResourceKey
            {
                public override object ProvideValue(System.IServiceProvider services) => "Accent";
            }

            public sealed class StaticExtension : System.Windows.Markup.MarkupExtension
            {
                public StaticExtension(string member) { }
                public override object ProvideValue(System.IServiceProvider services) => "Accent";
            }

            public static class ThemeKeys
            {
                public static string Accent => "Accent";
                public static readonly string ReadonlyAccent = "Accent";
                public const string ConstantAccent = "Accent";
                private const string PrivateAccent = "Accent";
                public const string? NullAccent = null;
            }
            """;
        var fixture = PrepareWithOverridingTheme("Accent", markupKey, incompatible: true, extraSource: controls);
        AssertUnverifiedLookup(fixture);
    }

    [Theory]
    [InlineData("{lookalike:ComponentResourceKey}")]
    [InlineData("{redirected:ComponentResourceKey}")]
    [InlineData("{x:Static lookalike:SystemColors.HighlightBrushKey}")]
    public void A_local_key_in_the_stock_Clr_namespace_can_supply_a_string(string key)
    {
        const string controls = """
            [assembly: System.Windows.Markup.XmlnsDefinition("urn:resource-test:redirected", "System.Windows",
                AssemblyName = "PresentationFramework")]

            namespace System.Windows;

            public sealed class ComponentResourceKey : Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider services) => "Accent";
            }
            public static class SystemColors
            {
                public static string HighlightBrushKey => "Accent";
            }
            """;
        var fixture = PrepareWithOverridingTheme("Accent", key,
            incompatible: true, extraSource: controls);
        AssertUnverifiedLookup(fixture);
    }

    private static NativeFixture PrepareWithOverridingTheme(string key, string markupKey, bool incompatible,
        string extraSource = "", bool overrideIncompatible = false)
    {
        var palette = incompatible ? """<Color x:Key="Accent" />""" : """<SolidColorBrush x:Key="Accent" Color="Blue" />""";
        var overrideType = overrideIncompatible ? "Color" : "SolidColorBrush";
        var overrideValue = overrideIncompatible ? ">Red</Color>" : """ Color="Red" />""";
        return Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="../Themes/Palette.xaml" />
                  <ResourceDictionary Source="../Themes/Override.xaml" />
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource {{key}}}" />
            """, "urn:typed-xaml", [
                App(""),
                Dictionary("Themes/Palette.xaml", palette),
                Dictionary("Themes/Override.xaml", $$"""
                    <{{overrideType}} xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                     xmlns:clr="clr-namespace:System.Windows;assembly=PresentationFramework"
                                     xmlns:local="clr-namespace:NativePrepareFixture"
                                     xmlns:foreign="clr-namespace:NativePrepareFixture;assembly=DifferentAssembly"
                                     xmlns:lookalike="clr-namespace:System.Windows"
                                     xmlns:redirected="urn:resource-test:redirected"
                                     x:Key="{{markupKey}}"{{overrideValue}}
                    """)], [], extraSource);
    }

    [Theory]
    [InlineData(true, false, false, "Accent", null)]
    [InlineData(true, true, false, "Accent", "cannot be assigned")]
    [InlineData(false, false, false, "Accent", "cannot be assigned")]
    [InlineData(false, true, false, "Accent", null)]
    [InlineData(false, false, true, "Accent", "cannot be assigned")]
    [InlineData(false, true, true, "Accent", null)]
    [InlineData(false, true, false, "MissingAccent", "was not found")]
    public void Sourced_primary_entries_win_and_appended_merges_precede_sourced_merges(
        bool primary, bool sourceIsColor, bool chainedSource, string key, string? error)
    {
        const string brush = """<SolidColorBrush x:Key="Accent" Color="Blue" />""";
        const string color = """<Color x:Key="Accent">Red</Color>""";
        var sourceEntry = sourceIsColor ? color : brush;
        var appended = sourceIsColor ? brush : color;
        var palette = primary ? sourceEntry : """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Inherited.xaml" />
            </ResourceDictionary.MergedDictionaries>
            """;
        var dictionaries = new List<XamlFileInput>
        {
            App(""),
            Dictionary("Themes/Overrides.xaml", appended),
            Dictionary("Themes/Base/Inherited.xaml", sourceEntry)
        };
        if (chainedSource)
        {
            dictionaries.Add(Dictionary("Themes/Base/Nested/Palette.xaml",
                palette.Replace("Inherited.xaml", "../Inherited.xaml", StringComparison.Ordinal)));
            var wrapper = Dictionary("Themes/Base/Palette.xaml", """
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary>
                    <SolidColorBrush x:Key="Other" Color="Green" />
                  </ResourceDictionary>
                </ResourceDictionary.MergedDictionaries>
                """);
            wrapper = wrapper with
            {
                Text = wrapper.Text.Replace("<ResourceDictionary ", "<ResourceDictionary Source=\"Nested/Palette.xaml\" ",
                    StringComparison.Ordinal)
            };
            dictionaries.Add(wrapper);
        }
        else
            dictionaries.Add(Dictionary("Themes/Base/Palette.xaml", palette));

        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary Source="../Themes/Base/Palette.xaml">
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="../Themes/Overrides.xaml" />
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource {{key}}}" />
            """, "urn:typed-xaml", dictionaries.ToArray());

        if (error is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var diagnostic = Assert.Single(fixture.Result.Diagnostics);
            var background = Assert.Single(Assert.Single(fixture.ParseOriginal().RootObject.ChildObjects).PropertyAssignments);
            Assert.Equal((fixture.Input.FilePath, background.Line, background.Column),
                (diagnostic.FilePath, diagnostic.Line, diagnostic.Column));
            Assert.Contains(error, diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Cycle")]
    [InlineData("PropertyElement")]
    [InlineData("RuntimeKey")]
    public void Unproven_sourced_primary_does_not_infer_the_appended_value_type(string caseName)
    {
        const string color = """<Color x:Key="Accent">Red</Color>""";
        var context = new List<XamlFileInput> { App(color) };
        if (caseName != "Missing")
        {
            var source = Dictionary("Themes/Palette.xaml", caseName == "RuntimeKey"
                ? """<SolidColorBrush x:Key="{x:Static local:ThemeKeys.RuntimeAccent}" xmlns:local="clr-namespace:NativePrepareFixture" Color="Blue" />"""
                : "");
            context.Add(caseName == "Cycle" ? source with
            {
                Text = source.Text.Replace("<ResourceDictionary ", "<ResourceDictionary Source=\"Palette.xaml\" ", StringComparison.Ordinal)
            } : source);
        }

        var sourceAttribute = caseName == "PropertyElement" ? "" : """ Source="../Themes/Palette.xaml" """;
        var sourceElement = caseName == "PropertyElement"
            ? "<ResourceDictionary.Source>../Themes/Palette.xaml</ResourceDictionary.Source>" : "";
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary{{sourceAttribute}}>
                {{sourceElement}}
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary>
                    {{color}}
                  </ResourceDictionary>
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", context.ToArray(), [], extraSource: """
                namespace NativePrepareFixture;
                public static class ThemeKeys
                {
                    public static string RuntimeAccent => "Accent";
                }
                """);
        AssertUnverifiedLookup(fixture);
    }

    [Theory]
    [InlineData("Palette.xaml")]
    [InlineData("Wrapper.xaml")]
    public void An_appended_merge_can_reuse_the_sourced_file_without_creating_a_cycle(string appended)
    {
        var wrapper = Dictionary("Themes/Wrapper.xaml", "");
        wrapper = wrapper with
        {
            Text = wrapper.Text.Replace("<ResourceDictionary ", "<ResourceDictionary Source=\"Palette.xaml\" ",
                StringComparison.Ordinal)
        };
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary Source="../Themes/Palette.xaml">
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="../Themes/{{appended}}" />
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """, "urn:typed-xaml", App(""), wrapper,
            Dictionary("Themes/Palette.xaml", """
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="Shared.xaml" />
                </ResourceDictionary.MergedDictionaries>
                """),
            Dictionary("Themes/Shared.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />"""));
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
        Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("absent", false, "was not found")]
    [InlineData("earlier", false, null)]
    [InlineData("later", false, "was not found")]
    [InlineData("earlier", true, "cannot be assigned")]
    [InlineData("local-before", false, "cannot be assigned")]
    [InlineData("local-after", false, null)]
    public void Inline_merged_child_can_use_installed_entries_before_parent_primary_entries(
        string scope, bool sourced, string? error)
    {
        const string color = """<Color x:Key="Accent">Red</Color>""";
        const string sibling = """
            <ResourceDictionary>
              <SolidColorBrush x:Key="Accent" Color="Blue" />
            </ResourceDictionary>
            """;
        var sourceAttribute = sourced ? """ Source="../Themes/Palette.xaml" """ : "";
        var parentEntry = sourced ? "" : color;
        var before = scope is "earlier" or "local-before" or "local-after" ? sibling : "";
        var after = scope == "later" ? sibling : "";
        var localBefore = scope == "local-before" ? color : "";
        var localAfter = scope == "local-after" ? color : "";
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary{{sourceAttribute}}>
                {{parentEntry}}
                <ResourceDictionary.MergedDictionaries>
                  {{before}}
                  <ResourceDictionary>
                    {{localBefore}}
                    <Border x:Key="Consumer" Background="{tx:Resource Accent}" />
                    {{localAfter}}
                  </ResourceDictionary>
                  {{after}}
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            """, "urn:typed-xaml", App(""), Dictionary("Themes/Palette.xaml", color));

        if (error is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            var diagnostic = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains(error, diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("Background=\"{tx:Resource Accent}\"",
                fixture.Input.Text.Split('\n')[diagnostic.Line - 1].Substring(diagnostic.Column - 1), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deferred_template_lookup_across_an_inline_merge_boundary_can_observe_a_later_scope(
        bool hasTemplateResources)
    {
        var templateResources = hasTemplateResources ? """
            <DataTemplate.Resources>
              <SolidColorBrush x:Key="Accent" Color="Green" />
            </DataTemplate.Resources>
            """ : "";
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary>
                <SolidColorBrush x:Key="Accent" Color="Gold" />
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary>
                    <Color x:Key="Accent">Red</Color>
                  </ResourceDictionary>
                  <ResourceDictionary>
                    <DataTemplate x:Key="Consumer">
                      {{templateResources}}
                      <Border Background="{tx:Resource Accent}" />
                    </DataTemplate>
                  </ResourceDictionary>
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            """, "urn:typed-xaml", App(""));

        if (!hasTemplateResources)
            AssertUnverifiedLookup(fixture);
        else
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ignorable_foreign_merge_does_not_mask_a_nested_stock_merge(bool brush)
    {
        var dictionary = new XamlFileInput("Themes/Wrapper.xaml", "Themes/Wrapper.xaml", "Page", $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:p="{{NativeTestSchema.Presentation}}" xmlns:notes="urn:checkout-notes"
                                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="notes">
              <notes:ResourceDictionary.MergedDictionaries>
                <ResourceDictionary><Color x:Key="Accent">Red</Color></ResourceDictionary>
              </notes:ResourceDictionary.MergedDictionaries>
              <p:ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="Leaf.xaml" />
              </p:ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var leaf = Dictionary("Themes/Leaf.xaml", brush
            ? """<SolidColorBrush x:Key="Accent" Color="Gold" />"""
            : """<Color x:Key="Accent">Red</Color>""");
        var fixture = Prepare(ResourceFromMergedDictionary("../Themes/Wrapper.xaml"), "urn:typed-xaml",
            App(""), dictionary, leaf);

        if (brush)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("cannot be assigned", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_primary_dictionary_key_takes_precedence_over_an_unavailable_merge()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="/External;component/Themes/Colors.xaml" />
                </ResourceDictionary.MergedDictionaries>
                <SolidColorBrush x:Key="Accent" Color="Blue" />
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{tx:Resource Accent}" />
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void An_unavailable_high_priority_merge_defers_instead_of_using_a_lower_priority_type()
    {
        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            App("""
                <ResourceDictionary>
                  <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="../Themes/Local.xaml" />
                    <ResourceDictionary Source="/External;component/Themes/Colors.xaml" />
                  </ResourceDictionary.MergedDictionaries>
                </ResourceDictionary>
                """),
            Dictionary("Themes/Local.xaml", """<Color x:Key="Accent" />"""));
        fixture.AssertSuccess(0);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0228" && !item.IsError);
        Assert.Contains("{StaticResource ResourceKey=Accent}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Thickness x:Key=\"EditorPadding\">4</Thickness>", "Padding", null)]
    [InlineData("<Color x:Key=\"EditorPadding\">Red</Color>", "Padding", "System.Windows.Media.Color")]
    [InlineData("", "Tag", null)]
    public void A_null_merge_does_not_hide_an_earlier_non_null_value(
        string earlier, string property, string? invalidValueType)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary>{{earlier}}</ResourceDictionary>
                  <ResourceDictionary><x:Null x:Key="EditorPadding" /></ResourceDictionary>
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border {{property}}="{tx:Resource EditorPadding}" />
            """);

        if (invalidValueType is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
            Assert.Contains("{StaticResource ResourceKey=EditorPadding}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("has value type '" + invalidValueType + "'",
                Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("", true, false)]
    [InlineData("<ResourceDictionary><Thickness x:Key=\"Other\">4</Thickness></ResourceDictionary>", true, false)]
    [InlineData("<ResourceDictionary><x:Null x:Key=\"EditorPadding\" /></ResourceDictionary>", true, false)]
    [InlineData("<ResourceDictionary><Thickness x:Key=\"EditorPadding\">4</Thickness></ResourceDictionary>", true, true)]
    [InlineData("<ResourceDictionary Source=\"Unavailable.xaml\" />", true, true)]
    [InlineData("<ResourceDictionary><Thickness x:Key=\"EditorPadding\">4</Thickness></ResourceDictionary>", false, false)]
    public void Primary_null_remains_strict_only_when_a_merge_cannot_supply_another_value(string merges, bool shared, bool defer)
    {
        var sharing = shared ? "" : " x:Shared=\"False\"";
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>{{merges}}</ResourceDictionary.MergedDictionaries>
                <x:Null x:Key="EditorPadding"{{sharing}} />
              </ResourceDictionary>
            </UserControl.Resources>
            <StackPanel>
              <Border Tag="{tx:Resource EditorPadding}" />
              <Border Padding="{tx:Resource EditorPadding}" />
            </StackPanel>
            """);

        if (defer)
        {
            fixture.AssertSuccess(0);
            Assert.Collection(fixture.Result.Diagnostics, AssertCacheOrderWarning, AssertCacheOrderWarning);
            Assert.Contains("Padding=\"{StaticResource ResourceKey=EditorPadding}\"", fixture.Result.PreparedXaml,
                StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("has value type 'null'", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_sourced_primary_null_can_reveal_an_appended_merge_after_it_is_read()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
              <ResourceDictionary Source="../Themes/Base.xaml">
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary><Thickness x:Key="EditorPadding">4</Thickness></ResourceDictionary>
                </ResourceDictionary.MergedDictionaries>
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Padding="{tx:Resource EditorPadding}" />
            """, "urn:typed-xaml",
            Dictionary("Themes/Base.xaml", """<x:Null x:Key="EditorPadding" />"""));

        fixture.AssertSuccess(0);
        AssertCacheOrderWarning(Assert.Single(fixture.Result.Diagnostics));
    }

    private static void AssertCacheOrderWarning(DiagnosticInfo diagnostic)
    {
        Assert.Equal("TX0228", diagnostic.Id);
        Assert.False(diagnostic.IsError);
        Assert.Contains("caches its primary null", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Complete_catalog_reports_a_missing_case_sensitive_key()
    {
        var fixture = Prepare("""<Border Background="{tx:Resource accent}" />""", "urn:typed-xaml",
            App("""<SolidColorBrush x:Key="Accent" Color="Blue" />"""));
        fixture.AssertFailure("TX0227");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("was not found", StringComparison.Ordinal));
    }

    [Fact]
    public void A_resource_inside_a_dictionary_cannot_reference_a_later_local_key()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
              <ResourceDictionary>
                <Border x:Key="Early" Background="{tx:Resource Later}" />
                <SolidColorBrush x:Key="Later" Color="Blue" />
              </ResourceDictionary>
            </UserControl.Resources>
            """, "urn:typed-xaml", App(""));
        fixture.AssertFailure("TX0227");
    }

    [Fact]
    public void A_missing_library_key_stays_unverified_until_the_host_application_loads()
    {
        var fixture = Prepare("""<Border Background="{tx:Resource HostAccent}" />""");
        fixture.AssertSuccess(0);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0228" && !item.IsError);
    }

    [Fact]
    public void A_style_setter_checks_the_actual_style_target_member_type()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <Color x:Key="Accent" />
                <Style TargetType="Border">
                    <Setter Property="Background" Value="{tx:Resource Accent}" />
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertFailure("TX0227");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("System.Windows.Media.Brush", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Trigger", false, true)]
    [InlineData("Trigger", true, false)]
    [InlineData("DataTrigger", false, false)]
    [InlineData("DataTrigger", true, true)]
    [InlineData("MultiTrigger", true, false)]
    [InlineData("MultiDataTrigger", false, true)]
    public void Style_trigger_setters_check_the_resource_against_the_style_target(
        string trigger, bool explicitSetters, bool compatible)
    {
        var resource = compatible ? """<SolidColorBrush x:Key="Accent" Color="Blue" />"""
            : """<Color x:Key="Accent">Blue</Color>""";
        var setter = """<Setter Property="Background" Value="{tx:Resource Accent}" />""";
        var setters = explicitSetters ? $"<{trigger}.Setters>{setter}</{trigger}.Setters>" : setter;
        var condition = trigger switch
        {
            "Trigger" => """ Property="IsEnabled" Value="True">""",
            "DataTrigger" => """ Binding="{Binding Enabled}" Value="True">""",
            "MultiTrigger" => """><MultiTrigger.Conditions><Condition Property="IsEnabled" Value="True" /></MultiTrigger.Conditions>""",
            _ => """><MultiDataTrigger.Conditions><Condition Binding="{Binding Enabled}" Value="True" /></MultiDataTrigger.Conditions>"""
        };
        var fixture = Prepare($$"""
            <UserControl.Resources>
                {{resource}}
                <Style TargetType="Button">
                    <Style.Triggers><{{trigger}}{{condition}}{{setters}}</{{trigger}}></Style.Triggers>
                </Style>
            </UserControl.Resources>
            """);

        if (compatible)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("System.Windows.Media.Brush", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Style_trigger_setter_can_defer_a_resource_declared_later_in_its_style()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <SolidColorBrush x:Key="Accent" Color="Blue" />
                <Style TargetType="Button">
                    <Style.Triggers>
                        <Trigger Property="IsEnabled" Value="True">
                            <Setter Property="Background" Value="{tx:Resource Accent}" />
                        </Trigger>
                    </Style.Triggers>
                    <Style.Resources><Color x:Key="Accent">Green</Color></Style.Resources>
                </Style>
            </UserControl.Resources>
            """);

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Fact]
    public void A_named_template_trigger_setter_does_not_take_its_style_target_type()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <SolidColorBrush x:Key="Accent" Color="Blue" />
                <Style TargetType="Button">
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="Button">
                                <Border x:Name="Chrome" />
                                <ControlTemplate.Triggers>
                                    <Trigger Property="IsEnabled" Value="True">
                                        <Setter TargetName="Chrome" Property="Background" Value="{tx:Resource Accent}" />
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </UserControl.Resources>
            """);

        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Fact]
    public void A_nested_style_trigger_uses_the_nested_styles_target()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <SolidColorBrush x:Key="Accent" Color="Blue" />
                <Style TargetType="Button">
                    <Style.Resources>
                        <Style x:Key="Inner" TargetType="TextBox">
                            <Style.Triggers>
                                <Trigger Property="IsEnabled" Value="True">
                                    <Setter Property="MaxLength" Value="{tx:Resource Accent}" />
                                </Trigger>
                            </Style.Triggers>
                        </Style>
                    </Style.Resources>
                </Style>
            </UserControl.Resources>
            """);

        fixture.AssertFailure("TX0227");
        Assert.Contains("'int'", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{tx:Resource}")]
    [InlineData("{tx:Resource {x:Type Border}}")]
    [InlineData("{Binding Converter={tx:Resource Converter}}")]
    public void Invalid_resource_forms_report_the_authored_usage(string value)
        => Prepare("<Border Background=\"" + value + "\" />").AssertFailure("TX0227");

    [Theory]
    [InlineData("../Checkout%20Themes/Status%20Colors.xaml", false, false)]
    [InlineData("pack://application:,,,/Checkout%20Themes/Status%20Colors.xaml", false, true)]
    [InlineData("../Checkout Themes/Status Colors.xaml", false, false)]
    [InlineData("/ThemeLibrary;component/Checkout%20Themes/Status%20Colors.xaml", true, false)]
    [InlineData("/ThemeLibrary;component/Checkout%20Themes/Status%20Colors.xaml", true, true)]
    public void Escaped_spaces_resolve_the_dictionary_at_its_logical_path(string source, bool referenced, bool incompatible)
    {
        var colors = Dictionary("Checkout Themes/Status Colors.xaml", incompatible
            ? """<Color x:Key="Accent" />"""
            : """<SolidColorBrush x:Key="Accent" Color="Coral" />""");
        var fixture = Prepare(ResourceFromMergedDictionary(source), "urn:typed-xaml",
            referenced ? [] : [colors], referenced ? [("ThemeLibrary", colors)] : []);

        if (incompatible)
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("cannot be assigned", Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
    }

    [Theory]
    [InlineData("../Checkout%2520Themes/Status%20Colors.xaml", "Checkout%20Themes/Status Colors.xaml")]
    [InlineData("../Checkout%2FThemes/Status%20Colors.xaml", "Checkout/Themes/Status Colors.xaml")]
    [InlineData("../Checkout%23Themes/Status%20Colors.xaml", "Checkout#Themes/Status Colors.xaml")]
    [InlineData("../Checkout%Themes/Status%20Colors.xaml", "Checkout%Themes/Status Colors.xaml")]
    public void Other_percent_escapes_keep_dictionary_lookup_unverified(string source, string logicalPath)
    {
        var fixture = Prepare(ResourceFromMergedDictionary(source), "urn:typed-xaml",
            Dictionary(logicalPath, """<Color x:Key="Accent" />"""));
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Fact]
    public void Escaped_spaces_in_pack_URIs_do_not_decode_literal_percent_in_catalog_paths()
    {
        var brush = Dictionary("Themes/Status Colors.xaml", """<SolidColorBrush x:Key="Accent" Color="Coral" />""");
        var sameSpellingWithPercent = Dictionary("Themes/Status%20Colors.xaml", """<Color x:Key="Accent" />""");

        var relative = Prepare(ResourceFromMergedDictionary("../Themes/Status%20Colors.xaml"), "urn:typed-xaml", brush, sameSpellingWithPercent);
        relative.AssertSuccess(0);
        Assert.Empty(relative.Result.Diagnostics);

        var escapedAssembly = Prepare(ResourceFromMergedDictionary("/Theme%20Library;component/Themes/Status%20Colors.xaml"),
            "urn:typed-xaml", [], [("Theme Library", brush)]);
        escapedAssembly.AssertSuccess(0);
        Assert.Empty(escapedAssembly.Result.Diagnostics);
    }

    [Theory]
    [InlineData("/Checkout%20Themes;v2.3.4.0;component/Themes/Palette.xaml", "TX0227")]
    [InlineData("pack://application:,,,/Checkout%20Themes;V2.3.4.0;component/Themes/Palette.xaml", "TX0227")]
    [InlineData("/Checkout%20Themes;v2.3.5.0;component/Themes/Palette.xaml", "TX0228")]
    [InlineData("/Checkout%20Themes;v2.3.4.0;0000000000000000;component/Themes/Palette.xaml", "TX0228")]
    [InlineData("/Checkout%20Themes;v2.3.4.0;v2.3.4.0;component/Themes/Palette.xaml", "TX0228")]
    [InlineData("/Checkout%2520Themes;v2.3.4.0;component/Themes/Palette.xaml", "TX0228")]
    public void Versioned_pack_URI_requires_matching_theme_assembly(string source, string diagnostic)
    {
        var reference = NativeTestSchema.ControlReference("Checkout Themes",
            """[assembly: System.Reflection.AssemblyVersion("2.3.4.0")]""");
        var palette = Dictionary("Themes/Palette.xaml", """<Color x:Key="Accent" />""");
        var fixture = Prepare(ResourceFromMergedDictionary(source), "urn:typed-xaml", [],
            [("Checkout Themes", palette)], reference: reference);

        var actual = Assert.Single(fixture.Result.Diagnostics);
        Assert.Equal(diagnostic, actual.Id);
        Assert.Equal(diagnostic == "TX0227", actual.IsError);
    }

    [Theory]
    [InlineData(false, true, "TX0227")]
    [InlineData(true, true, "TX0228")]
    [InlineData(true, false, "TX0227")]
    public void Local_component_URI_requires_neutral_identity_while_relative_lookup_checks_local_pages(
        bool nonNeutral, bool componentUri, string expected)
    {
        var schema = NativeTestSchema.Prepare("", dataType: null,
            extraSource: nonNeutral ? """[assembly: System.Reflection.AssemblyCulture("fr-FR")]""" : "");
        var source = componentUri ? $"/{schema.Compilation.AssemblyName};component/Themes/Palette.xaml" : "../Themes/Palette.xaml";
        var fixture = Prepare(ResourceFromMergedDictionary(source), "urn:typed-xaml",
            [Dictionary("Themes/Palette.xaml", """<Color x:Key="Accent" />""")], [], schema: schema);
        var actual = Assert.Single(fixture.Result.Diagnostics);
        Assert.Equal(expected, actual.Id);
        Assert.Equal(expected == "TX0227", actual.IsError);
    }

    [Fact]
    public void Qualified_pack_URI_cannot_use_a_non_neutral_theme_assembly_as_proof()
    {
        var reference = NativeTestSchema.ControlReference("RegionalThemes", """
            [assembly: System.Reflection.AssemblyVersion("2.3.4.0")]
            [assembly: System.Reflection.AssemblyCulture("fr-FR")]
            """);
        var fixture = Prepare(ResourceFromMergedDictionary("/RegionalThemes;v2.3.4.0;component/Themes/Palette.xaml"),
            "urn:typed-xaml", [], [("RegionalThemes", Dictionary("Themes/Palette.xaml", """<Color x:Key="Accent" />"""))],
            reference: reference);
        fixture.AssertSuccess(0);
        Assert.Equal("TX0228", Assert.Single(fixture.Result.Diagnostics).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Signed_pack_URI_matches_the_reference_token_and_version_in_either_order(bool versionFirst)
    {
        var identity = typeof(System.Windows.Media.Brush).Assembly.GetName();
        var token = Convert.ToHexString(identity.GetPublicKeyToken()!);
        var qualifiers = versionFirst ? $"v{identity.Version};{token}" : $"{token};v{identity.Version}";
        var palette = Dictionary("Themes/Palette.xaml", """<SolidColorBrush x:Key="Accent" Color="Coral" />""");
        var source = $"/{identity.Name};{qualifiers};component/Themes/Palette.xaml";
        var fixture = Prepare(ResourceFromMergedDictionary(source), "urn:typed-xaml", [], [(identity.Name!, palette)]);
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    private static string ResourceFromMergedDictionary(string source) => $$"""
        <UserControl.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>
          <ResourceDictionary Source="{{source}}" />
        </ResourceDictionary.MergedDictionaries></ResourceDictionary></UserControl.Resources>
        <Border Background="{tx:Resource Accent}" />
        """;

    [Theory]
    [InlineData("Accent", false, null)]
    [InlineData("accent", false, "was not found")]
    [InlineData("Accent", true, "cannot be assigned")]
    public void A_referenced_dictionary_follows_its_own_relative_pack_paths(string key, bool useColor, string? error)
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/External.Themes;component/Themes/Generic.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var theme = Dictionary("Themes/Generic.xaml", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Colors.xaml" />
            </ResourceDictionary.MergedDictionaries>
            <SolidColorBrush x:Key="{x:Static SystemColors.HighlightBrushKey}" Color="Red" />
            """);
        var colors = Dictionary("Themes/Colors.xaml", useColor
            ? """<Color x:Key="Accent" />"""
            : """<SolidColorBrush x:Key="Accent" Color="Blue" />""");
        var local = Dictionary("Themes/Colors.xaml", """<Color x:Key="Accent" />""");

        var fixture = Prepare("<Border Background=\"{tx:Resource " + key + "}\" />", "urn:typed-xaml",
            [app, local], [("External.Themes", theme), ("External.Themes", colors)]);

        if (error is null)
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
        else
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(error, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("<Style x:Key='Shared' baml:TargetTypeId='-55' />", "<Border Style='{tx:Resource Shared}' />", true)]
    [InlineData("<Style x:Key='Shared' baml:TargetTypeId='-55' />", "<Button Style='{tx:Resource Shared}' />", false)]
    [InlineData("<ControlTemplate x:Key='Shared' baml:TargetTypeId='-55' />", "<ToggleButton Template='{tx:Resource Shared}' />", true)]
    [InlineData("<ControlTemplate x:Key='Shared' baml:TargetTypeId='-107' />", "<Button Template='{tx:Resource Shared}' />", false)]
    [InlineData("<Style x:Key='Shared' baml:TargetTypeId='-55' />",
        "<UserControl.Resources><Style x:Key='Derived' TargetType='Border' BasedOn='{tx:Resource Shared}' /></UserControl.Resources>", true)]
    [InlineData("<Style x:Key='Shared' baml:TargetTypeId='-226' />",
        "<UserControl.Resources><Style x:Key='Derived' TargetType='Button' BasedOn='{tx:Resource Shared}' /></UserControl.Resources>", false)]
    [InlineData("<Style x:Key='Shared' baml:TargetTypeId='-9999' />", "<Border Style='{tx:Resource Shared}' />", false)]
    [InlineData("<Style x:Key='Shared' />", "<Border Style='{tx:Resource Shared}' />", false)]
    public void Referenced_BAML_uses_known_targets_without_resolving_consumer_XML_names(
        string resource, string consumer, bool incompatible)
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/External.Themes;component/Themes/Generic.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var theme = Dictionary("Themes/Generic.xaml", resource.Replace("x:Key",
            "xmlns:baml='urn:typed-xaml:opaque-baml-resource' x:Key", StringComparison.Ordinal));
        var fixture = Prepare(consumer, "urn:typed-xaml", [app], [("External.Themes", theme)], extraSource: """
            [assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "NativePrepareFixture.Shadows")]
            namespace NativePrepareFixture.Shadows;
            public class Button : System.Windows.Controls.Border { }
            """);

        if (incompatible)
        {
            fixture.AssertFailure("TX0227");
            Assert.Contains("targeting 'System.Windows.Controls.Button'", Assert.Single(fixture.Result.Diagnostics).Message,
                StringComparison.Ordinal);
        }
        else
        {
            fixture.AssertSuccess(0);
            Assert.Empty(fixture.Result.Diagnostics);
        }
    }

    [Fact]
    public void Missing_reference_evidence_defers_even_if_another_assembly_has_the_path()
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/Missing;component/Themes/Generic.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var other = Dictionary("Themes/Generic.xaml", """<Color x:Key="Accent" />""");
        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            [app], [("Other", other)]);
        fixture.AssertSuccess(0);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0228" && !diagnostic.IsError);
    }

    [Theory]
    [InlineData("/Themes/Colors.xaml")]
    [InlineData("pack://application:,,,/Themes/Colors.xaml")]
    [InlineData("Other;component/Themes/Colors.xaml")]
    public void An_unproven_pack_root_cannot_use_a_referenced_library_catalog(string source)
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/Library;component/Themes/Generic.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var theme = Dictionary("Themes/Generic.xaml",
            "<ResourceDictionary.MergedDictionaries><ResourceDictionary Source=\"" + source +
            "\" /></ResourceDictionary.MergedDictionaries>");
        var colors = Dictionary("Themes/Colors.xaml", """<Color x:Key="Accent" />""");

        var fixture = Prepare("""<Border Background="{tx:Resource Accent}" />""", "urn:typed-xaml",
            [app], [("Library", theme), ("Library", colors), ("Other", colors)]);
        fixture.AssertSuccess(0);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0228" && !diagnostic.IsError);
    }

    [Fact]
    public void Resource_key_audit_reports_a_proven_duplicate_in_one_dictionary()
    {
        var dictionary = Dictionary("Themes/Colors.xaml", """
            <SolidColorBrush x:Key="Accent" Color="Blue" />
            <SolidColorBrush x:Key="accent" Color="White" />
            <SolidColorBrush x:Key="{}Accent" Color="Red" />
            """);

        var diagnostic = Assert.Single(AuditKeys([dictionary]));
        Assert.Equal("TX0232", diagnostic.Id);
        Assert.True(diagnostic.IsError);
        Assert.Equal(dictionary.FilePath, diagnostic.FilePath);
        Assert.Equal(3, diagnostic.Line);
        Assert.Contains("Accent", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resource_key_audit_reports_a_merge_of_two_distinct_relative_or_pack_declarations()
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="../Themes/Light.xaml" />
                <ResourceDictionary Source="pack://application:,,,/Themes/Dark.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var light = Dictionary("Themes/Light.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />""");
        var dark = Dictionary("Themes/Dark.xaml", """<SolidColorBrush x:Key="Accent" Color="Red" />""");

        Assert.Empty(AuditKeys([light, dark]));
        var diagnostic = Assert.Single(AuditKeys([app, light, dark]));
        Assert.Equal("TX0231", diagnostic.Id);
        Assert.False(diagnostic.IsError);
        Assert.Equal(app.FilePath, diagnostic.FilePath);
        Assert.Contains("Accent", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(light.FilePath, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(dark.FilePath, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resource_key_audit_checks_both_sourced_layers_against_appended_merges(bool forwardedSource)
    {
        var source = forwardedSource ? "Forwarded.xaml" : "Base.xaml";
        var app = App($$"""
            <ResourceDictionary Source="../Themes/{{source}}">
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="../Themes/Overrides.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var foundation = Dictionary("Themes/Base.xaml", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Fallback.xaml" />
            </ResourceDictionary.MergedDictionaries>
            <SolidColorBrush x:Key="PrimaryAccent" Color="Gold" />
            """);
        var fallback = Dictionary("Themes/Fallback.xaml", """
            <SolidColorBrush x:Key="MergedAccent" Color="SteelBlue" />
            """);
        var overrides = Dictionary("Themes/Overrides.xaml", """
            <SolidColorBrush x:Key="PrimaryAccent" Color="Purple" />
            <SolidColorBrush x:Key="MergedAccent" Color="Coral" />
            """);
        var forwarded = Dictionary("Themes/Forwarded.xaml", "");
        forwarded = forwarded with
        {
            Text = forwarded.Text.Replace("<ResourceDictionary ", "<ResourceDictionary Source=\"Base.xaml\" ",
                StringComparison.Ordinal)
        };

        var warnings = AuditKeys([app, foundation, fallback, overrides, forwarded]);
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, warning =>
        {
            Assert.Equal("TX0231", warning.Id);
            Assert.False(warning.IsError);
            Assert.Equal(app.FilePath, warning.FilePath);
        });
        var primary = Assert.Single(warnings, warning => warning.Message.Contains("'PrimaryAccent'", StringComparison.Ordinal));
        Assert.Contains(foundation.FilePath, primary.Message, StringComparison.Ordinal);
        Assert.Contains(overrides.FilePath, primary.Message, StringComparison.Ordinal);
        Assert.Contains("Local entries take precedence", primary.Message, StringComparison.Ordinal);
        var merged = Assert.Single(warnings, warning => warning.Message.Contains("'MergedAccent'", StringComparison.Ordinal));
        Assert.Contains(fallback.FilePath, merged.Message, StringComparison.Ordinal);
        Assert.Contains(overrides.FilePath, merged.Message, StringComparison.Ordinal);
        Assert.Contains("reverse order", merged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resource_key_audit_does_not_duplicate_a_sourced_primary_loaded_again_as_a_merge()
    {
        var app = App("""
            <ResourceDictionary Source="../Themes/Base.xaml">
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="../Themes/Base.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var foundation = Dictionary("Themes/Base.xaml", """<SolidColorBrush x:Key="Accent" Color="Gold" />""");

        Assert.Empty(AuditKeys([app, foundation]));
    }

    [Fact]
    public void Resource_key_audit_finds_an_overlap_with_a_referenced_dictionaries_relative_source()
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/External.Themes;component/Themes/Generic.xaml" />
              </ResourceDictionary.MergedDictionaries>
              <SolidColorBrush x:Key="Accent" Color="Red" />
            </ResourceDictionary>
            """);
        var generic = Dictionary("Themes/Generic.xaml", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary>
                <ResourceDictionary.Source>Colors.xaml</ResourceDictionary.Source>
              </ResourceDictionary>
            </ResourceDictionary.MergedDictionaries>
            """);
        var colors = Dictionary("Themes/Colors.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />""");

        var diagnostic = Assert.Single(AuditKeys([app], [("External.Themes", generic), ("External.Themes", colors)]));
        Assert.Equal("TX0231", diagnostic.Id);
        Assert.False(diagnostic.IsError);
        Assert.Equal(app.FilePath, diagnostic.FilePath);
        Assert.Contains(colors.TargetPath, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resource_key_audit_does_not_report_the_same_authored_key_through_two_imports()
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="../Themes/Left.xaml" />
                <ResourceDictionary Source="../Themes/Right.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var left = Dictionary("Themes/Left.xaml", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Shared.xaml" />
              <ResourceDictionary Source="Right.xaml" />
            </ResourceDictionary.MergedDictionaries>
            """);
        var right = Dictionary("Themes/Right.xaml", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Left.xaml" />
              <ResourceDictionary Source="Shared.xaml" />
            </ResourceDictionary.MergedDictionaries>
            """);
        var shared = Dictionary("Themes/Shared.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />""");

        Assert.Empty(AuditKeys([app, left, right, shared]));
    }

    [Fact]
    public void Resource_key_audit_recognizes_two_casings_of_the_same_referenced_dictionary()
    {
        var app = App("""
            <ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="/External.Themes;component/Themes/Colors.xaml" />
                <ResourceDictionary Source="/external.themes;component/themes/colors.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        var colors = Dictionary("Themes/Colors.xaml", """<SolidColorBrush x:Key="Accent" Color="Blue" />""");

        Assert.Empty(AuditKeys([app], [("External.Themes", colors)]));
    }

    [Theory]
    [InlineData("Constant", "TX0232")]
    [InlineData("Runtime", null)]
    [InlineData("DifferentCase", null)]
    public void Resource_key_audit_compares_proven_local_static_keys_with_literals(string member, string? expected)
    {
        var dictionary = Dictionary("Colors.xaml", $$"""
            <SolidColorBrush x:Key="Accent" />
            <Color xmlns:keys="clr-namespace:NativePrepareFixture" x:Key="{x:Static keys:AuditKeys.{{member}}}" />
            """);

        var diagnostics = AuditKeys([dictionary], extraSource: AuditKeyDeclarations);
        if (expected is null) Assert.Empty(diagnostics);
        else
        {
            var duplicate = Assert.Single(diagnostics);
            Assert.Equal(expected, duplicate.Id);
            Assert.True(duplicate.IsError);
            Assert.Equal(2, duplicate.Line);
        }
    }

    [Fact]
    public void Resource_key_audit_reports_a_local_constant_shadowed_in_a_later_merge()
    {
        var first = Dictionary("Themes/Light.xaml",
            """<Color xmlns:keys="clr-namespace:NativePrepareFixture" x:Key="{x:Static Member=keys:AuditKeys.Constant}" />""");
        var second = Dictionary("Themes/Dark.xaml", """<SolidColorBrush x:Key="Accent" />""");
        var app = App("""
            <ResourceDictionary><ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="../Themes/Light.xaml" />
              <ResourceDictionary Source="../Themes/Dark.xaml" />
            </ResourceDictionary.MergedDictionaries></ResourceDictionary>
            """);
        var warning = Assert.Single(AuditKeys([app, first, second], extraSource: AuditKeyDeclarations));
        Assert.Equal("TX0231", warning.Id);
        Assert.False(warning.IsError);
        Assert.Contains("Accent", warning.Message, StringComparison.Ordinal);
    }

    private const string AuditKeyDeclarations = """
        namespace NativePrepareFixture;
        public static class AuditKeys
        {
            public const string Constant = "Accent";
            public const string DifferentCase = "accent";
            public static string Runtime => "Accent";
        }
        """;

    private static DiagnosticInfo[] AuditKeys(XamlFileInput[] context,
        (string AssemblyName, XamlFileInput Input)[]? referenced = null, string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource);
        var compiler = CreateCompiler(schema, context, referenced ?? []);
        return compiler.ValidateResourceKeys(schema.Compilation, TestContext.Current.CancellationToken).ToArray();
    }

    private static NativeFixture Prepare(string body, string xmlNamespace = "urn:typed-xaml", params XamlFileInput[] context) =>
        Prepare(body, xmlNamespace, context, []);

    private static NativeFixture Prepare(string body, string xmlNamespace, XamlFileInput[] context,
        (string AssemblyName, XamlFileInput Input)[] referenced, string extraSource = "",
        string rootType = "UserControl", string className = "NativePrepareFixture.View", SyntaxTree? preMarkupSource = null,
        MetadataReference? reference = null, NativeFixture? schema = null, bool implicitProperties = false)
    {
        schema ??= NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource, reference: reference);
        // Before WPF generates the partial class, InitializeComponent may be unresolved in authored code.
        if (preMarkupSource is not null)
            schema = schema with { Compilation = schema.Compilation.AddSyntaxTrees(preMarkupSource) };
        var input = schema.Input with
        {
            Text = "<" + rootType + " xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml +
                "\" xmlns:tx=\"" + xmlNamespace + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\"" +
                " x:Class=\"" + className + "\">" + body + "</" + rootType + ">"
        };
        var compiler = CreateCompiler(schema, context, referenced, implicitProperties);
        var result = compiler.Prepare(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }

    private static WpfNativeBindingCompiler CreateCompiler(NativeFixture schema, XamlFileInput[] context,
        (string AssemblyName, XamlFileInput Input)[] referenced, bool implicitProperties = false)
    {
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(schema.Compilation, schema.Options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        var documents = context.Select(file => parser.Parse(file).Document).OfType<XamlDocumentModel>().ToArray();
        Assert.Equal(context.Length, documents.Length);
        var resources = referenced.Select(reference => new WpfNativeReferencedResourceDictionary(reference.AssemblyName,
            Assert.IsType<XamlDocumentModel>(parser.Parse(reference.Input).Document))).ToArray();
        return new WpfNativeBindingCompiler(useBatchedValidation: true, documents, resources,
            preferStockBindings: false, sharedSupportOwner: null, constantFingerprints: null, implicitProperties);
    }

    private static XamlFileInput App(string resources) => new("Shell/App.xaml", "Shell/App.xaml", "ApplicationDefinition",
        "<Application xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml +
            "\"><Application.Resources>" + resources + "</Application.Resources></Application>");

    private static XamlFileInput Dictionary(string targetPath, string resources) => new(targetPath, targetPath, "Page",
        "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml +
            "\">" + resources + "</ResourceDictionary>");
}
