using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeThemeParityTests
{
    private const string Presentation = NativeTestSchema.Presentation;
    private const string Xaml = NativeTestSchema.Xaml;
    private const string Typed = WpfXmlNamespaces.TypedXaml;
    private const string SysNamespace = "clr-namespace:System;assembly=mscorlib";

    private const string ThemeKeySource = """
        namespace NativePrepareFixture
        {
            public partial class LightThemeDictionary : System.Windows.ResourceDictionary { }
            public static class ThemeKeys
            {
                public const string AccentBrush = "AccentBrush";
                public static readonly object DynamicSurfaceKey = new object();
            }
        }
        """;

    [Fact]
    public void Matching_theme_dictionaries_including_compatible_brush_subclasses_produce_zero_diagnostics()
    {
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="#0078D4" />
            <SolidColorBrush x:Key="HeroBrush" Color="#FFFFFF" />
            <Color x:Key="SurfaceColor">#FFF3F3F3</Color>
            <Style x:Key="PrimaryButton" TargetType="Button" />
            <Thickness x:Key="CardPadding">12</Thickness>
            <sys:Double x:Key="BodyFontSize">14</sys:Double>
            <DropShadowEffect x:Key="CardShadow" BlurRadius="8" />
            """);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <LinearGradientBrush x:Key="AccentBrush" StartPoint="0,0" EndPoint="1,1" />
            <RadialGradientBrush x:Key="HeroBrush" />
            <Color x:Key="SurfaceColor">#FF1E1E1E</Color>
            <Style x:Key="PrimaryButton" TargetType="Button" />
            <Thickness x:Key="CardPadding">12</Thickness>
            <sys:Double x:Key="BodyFontSize">14</sys:Double>
            <BlurEffect x:Key="CardShadow" Radius="6" />
            """);

        Assert.Empty(Analyze([light, dark]));
        Assert.Empty(ValidateKeys([light, dark]));
    }

    [Fact]
    public void Missing_key_in_theme_dictionary_reports_TX0242_naming_key_and_both_dictionaries()
    {
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="#0078D4" />
            <SolidColorBrush x:Key="SurfaceBrush" Color="#FFFFFF" />
            """);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <SolidColorBrush x:Key="SurfaceBrush" Color="#1E1E1E" />
            """);

        var diagnostics = Analyze([light, dark]);
        var error = Assert.Single(diagnostics);
        Assert.Equal("TX0242", error.Id);
        Assert.True(error.IsError);
        Assert.Equal("Themes/Dark.xaml", error.FilePath);
        Assert.Equal(1, error.Line);
        Assert.Equal(
            "Theme dictionary 'Dark.xaml' in group 'AppTheme' is missing resource key 'AccentBrush' declared in 'Light.xaml'.",
            error.Message);

        var catalogError = Assert.Single(ValidateKeys([light, dark]));
        Assert.Equal(error, catalogError);
    }

    [Fact]
    public void Missing_keys_are_reported_in_both_directions_and_across_three_themes()
    {
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="SharedBrush" Color="White" />
            <SolidColorBrush x:Key="LightOnlyBrush" Color="Blue" />
            """);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <SolidColorBrush x:Key="SharedBrush" Color="Black" />
            <SolidColorBrush x:Key="DarkOnlyBrush" Color="Navy" />
            """);
        var highContrast = ThemeDictionary("Themes/HighContrast.xaml", "AppTheme", """
            <SolidColorBrush x:Key="SharedBrush" Color="Yellow" />
            """);

        var diagnostics = Analyze([light, dark, highContrast]);
        Assert.All(diagnostics, d =>
        {
            Assert.Equal("TX0242", d.Id);
            Assert.True(d.IsError);
        });
        Assert.Contains(diagnostics, d => d.FilePath == "Themes/Dark.xaml" && d.Message.Contains("'LightOnlyBrush'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.FilePath == "Themes/HighContrast.xaml" && d.Message.Contains("'LightOnlyBrush'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.FilePath == "Themes/Light.xaml" && d.Message.Contains("'DarkOnlyBrush'", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.FilePath == "Themes/HighContrast.xaml" && d.Message.Contains("'DarkOnlyBrush'", StringComparison.Ordinal));
        Assert.Equal(4, diagnostics.Length);
    }

    [Theory]
    [InlineData("<SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"White\" />", "<Color x:Key=\"SurfaceBrush\">Black</Color>", "SolidColorBrush", "Color")]
    [InlineData("<Style x:Key=\"SurfaceBrush\" TargetType=\"Border\" />", "<SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"Black\" />", "Style", "SolidColorBrush")]
    [InlineData("<Thickness x:Key=\"SurfaceBrush\">8</Thickness>", "<sys:Double x:Key=\"SurfaceBrush\">8</sys:Double>", "Thickness", "Double")]
    [InlineData("<ControlTemplate x:Key=\"SurfaceBrush\" TargetType=\"Button\"><Border/></ControlTemplate>", "<DataTemplate x:Key=\"SurfaceBrush\"><Border/></DataTemplate>", "ControlTemplate", "DataTemplate")]
    public void Incompatible_resource_types_report_TX0242_at_conflicting_entry(
        string lightEntry, string darkEntry, string expectedLightType, string expectedDarkType)
    {
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", lightEntry);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", "\n" + darkEntry);

        var diagnostics = Analyze([light, dark]);
        var error = Assert.Single(diagnostics);
        Assert.Equal("TX0242", error.Id);
        Assert.True(error.IsError);
        Assert.Equal("Themes/Dark.xaml", error.FilePath);
        Assert.True(error.Line >= 2, $"Expected line >= 2 for conflicting entry, got {error.Line}.");
        Assert.Equal(
            $"Resource key 'SurfaceBrush' has incompatible types across theme group 'AppTheme': '{expectedLightType}' in 'Light.xaml' vs '{expectedDarkType}' in 'Dark.xaml'.",
            error.Message);
    }

    [Fact]
    public void Static_keys_match_constants_and_non_const_members_across_themes()
    {
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="{x:Static local:ThemeKeys.AccentBrush}" Color="Blue" />
            <SolidColorBrush x:Key="{x:Static local:ThemeKeys.DynamicSurfaceKey}" Color="White" />
            """, extraDeclarations: """xmlns:local="clr-namespace:NativePrepareFixture" """);
        var darkMatching = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <LinearGradientBrush x:Key="AccentBrush" />
            <SolidColorBrush x:Key="{x:Static keys:ThemeKeys.DynamicSurfaceKey}" Color="Black" />
            """, extraDeclarations: """xmlns:keys="clr-namespace:NativePrepareFixture" """);

        Assert.Empty(Analyze([light, darkMatching], extraSource: ThemeKeySource));

        var darkMissing = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="Navy" />
            """);
        var missing = Assert.Single(Analyze([light, darkMissing], extraSource: ThemeKeySource));
        Assert.Equal("TX0242", missing.Id);
        Assert.Contains("ThemeKeys.DynamicSurfaceKey", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Dark.xaml", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Light.xaml", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Separate_theme_groups_do_not_cross_check_each_other()
    {
        var appLight = ThemeDictionary("Themes/AppLight.xaml", "AppTheme", """<SolidColorBrush x:Key="AppAccent" Color="Blue" />""");
        var appDark = ThemeDictionary("Themes/AppDark.xaml", "AppTheme", """<SolidColorBrush x:Key="AppAccent" Color="SkyBlue" />""");
        var editorLight = ThemeDictionary("Themes/EditorLight.xaml", "EditorTheme", """<Color x:Key="AppAccent">White</Color><Thickness x:Key="EditorMargin">4</Thickness>""");
        var editorDark = ThemeDictionary("Themes/EditorDark.xaml", "EditorTheme", """<Color x:Key="AppAccent">Black</Color><Thickness x:Key="EditorMargin">4</Thickness>""");

        Assert.Empty(Analyze([appLight, appDark, editorLight, editorDark]));
    }

    [Fact]
    public void Single_file_theme_group_produces_zero_errors()
    {
        var solo = ThemeDictionary("Themes/Light.xaml", "SoloTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="Blue" />
            <Color x:Key="SurfaceColor">White</Color>
            """);

        Assert.Empty(Analyze([solo]));
        Assert.Empty(ValidateKeys([solo]));
    }

    [Fact]
    public void Merged_dictionaries_satisfy_theme_parity_and_missing_merged_keys_are_reported()
    {
        var shared = PlainDictionary("Themes/Shared.xaml", """
            <SolidColorBrush x:Key="SharedBrush" Color="Gray" />
            """);
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Shared.xaml" />
            </ResourceDictionary.MergedDictionaries>
            <SolidColorBrush x:Key="AccentBrush" Color="Blue" />
            """);
        var darkComplete = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary Source="Shared.xaml" />
            </ResourceDictionary.MergedDictionaries>
            <SolidColorBrush x:Key="AccentBrush" Color="CornflowerBlue" />
            """);
        var darkMissingMerge = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="CornflowerBlue" />
            """);

        Assert.Empty(Analyze([shared, light, darkComplete]));

        var error = Assert.Single(Analyze([shared, light, darkMissingMerge]));
        Assert.Equal("TX0242", error.Id);
        Assert.Contains("SharedBrush", error.Message, StringComparison.Ordinal);
        Assert.Contains("Dark.xaml", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Colliding_file_names_in_subfolders_use_disambiguated_paths()
    {
        var light = ThemeDictionary("Themes/Light/Colors.xaml", "AppTheme", """<SolidColorBrush x:Key="AccentBrush" Color="Blue" />""");
        var dark = ThemeDictionary("Themes/Dark/Colors.xaml", "AppTheme", "");

        var error = Assert.Single(Analyze([light, dark]));
        Assert.Equal("TX0242", error.Id);
        Assert.Contains("Themes/Dark/Colors.xaml", error.Message, StringComparison.Ordinal);
        Assert.Contains("Themes/Light/Colors.xaml", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThemeGroup_attribute_is_stripped_cleanly_from_prepared_xaml(bool classBacked)
    {
        var schema = NativeTestSchema.Prepare("", dataType: null, extraSource: ThemeKeySource);
        var classAttr = classBacked ? "x:Class=\"NativePrepareFixture.LightThemeDictionary\" " : "";
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="#0078D4" />
            <SolidColorBrush x:Key="SurfaceBrush" Color="#FFFFFF" />
            """, extraDeclarations: classAttr);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <LinearGradientBrush x:Key="AccentBrush" />
            <SolidColorBrush x:Key="SurfaceBrush" Color="#1E1E1E" />
            """);

        var compiler = CreateCompiler(schema, [light, dark]);
        var token = TestContext.Current.CancellationToken;
        var result = classBacked
            ? compiler.Prepare(light, schema.Compilation, schema.Options, token)
            : compiler.PrepareResourceDictionary(light, schema.Compilation, schema.Options, token);

        var fixture = new NativeFixture(schema.Compilation, light, schema.Options, result);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain("ThemeGroup", result.PreparedXaml, StringComparison.Ordinal);
        var root = XDocument.Parse(result.PreparedXaml).Root!;
        Assert.DoesNotContain(root.Attributes(), a => a.Name.LocalName == "ThemeGroup");
    }

    [Fact]
    public void Designer_preview_strips_ThemeGroup_cleanly()
    {
        var schema = NativeTestSchema.Prepare("", dataType: null);
        var input = new XamlFileInput("Themes/Light.xaml", "Themes/Light.xaml", "Page",
            $"""
            <ResourceDictionary xmlns="{Presentation}" xmlns:x="{Xaml}" xmlns:tx="{Typed}" tx:ThemeGroup="AppTheme">
              <SolidColorBrush x:Key="AccentBrush" Color="Blue" />
              <Style x:Key="PrimaryButton" TargetType="Button" Padding="8" />
            </ResourceDictionary>
            """);

        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true) { CompactPreviewLine = 3 };
        var preview = compiler.PrepareResourceDictionary(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);

        Assert.True(preview.Success, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.DoesNotContain("ThemeGroup", preview.PreparedXaml, StringComparison.Ordinal);
        var root = XDocument.Parse(preview.PreparedXaml).Root!;
        Assert.DoesNotContain(root.Attributes(), a => a.Name.LocalName == "ThemeGroup");
    }

    [Fact]
    public void Preparing_mismatched_theme_dictionary_with_catalog_reports_TX0242()
    {
        var schema = NativeTestSchema.Prepare("", dataType: null);
        var light = ThemeDictionary("Themes/Light.xaml", "AppTheme", """
            <SolidColorBrush x:Key="AccentBrush" Color="Blue" />
            <SolidColorBrush x:Key="SurfaceBrush" Color="White" />
            """);
        var dark = ThemeDictionary("Themes/Dark.xaml", "AppTheme", """
            <Color x:Key="SurfaceBrush">Black</Color>
            """);

        var compiler = CreateCompiler(schema, [light, dark]);
        var token = TestContext.Current.CancellationToken;

        var lightFixture = new NativeFixture(schema.Compilation, light, schema.Options,
            compiler.PrepareResourceDictionary(light, schema.Compilation, schema.Options, token));
        lightFixture.AssertSuccess(0);

        var darkFixture = new NativeFixture(schema.Compilation, dark, schema.Options,
            compiler.PrepareResourceDictionary(dark, schema.Compilation, schema.Options, token));
        darkFixture.AssertFailure("TX0242");
        Assert.Contains(darkFixture.Result.Diagnostics, d => d.Id == "TX0242" && d.Message.Contains("AccentBrush", StringComparison.Ordinal));
        Assert.Contains(darkFixture.Result.Diagnostics, d => d.Id == "TX0242" && d.Message.Contains("SurfaceBrush", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tx:ThemeGroup=\"\"", "")]
    [InlineData("", "<SolidColorBrush x:Key=\"Accent\" tx:ThemeGroup=\"AppTheme\" Color=\"Blue\" />")]
    public void Invalid_ThemeGroup_declarations_fail_preparation_with_TX0218(string rootAttr, string body)
    {
        var schema = NativeTestSchema.Prepare("", dataType: null);
        var input = new XamlFileInput("Themes/Bad.xaml", "Themes/Bad.xaml", "Page",
            $"<ResourceDictionary xmlns=\"{Presentation}\" xmlns:x=\"{Xaml}\" xmlns:tx=\"{Typed}\" {rootAttr}>{body}</ResourceDictionary>");

        var compiler = new WpfNativeBindingCompiler();
        var result = compiler.PrepareResourceDictionary(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        var fixture = new NativeFixture(schema.Compilation, input, schema.Options, result);
        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void ThemeGroup_on_non_dictionary_root_fails_preparation_with_TX0218()
    {
        var fixture = NativeTestSchema.Prepare("<Border />", dataType: null, declarations: "wx:ThemeGroup=\"AppTheme\"");
        fixture.AssertFailure("TX0218");
    }

    private static DiagnosticInfo[] Analyze(XamlFileInput[] inputs, string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource);
        var documents = ParseAll(schema, inputs);
        return WpfNativeThemeParity.Analyze(documents, schema.Compilation, TestContext.Current.CancellationToken).ToArray();
    }

    private static DiagnosticInfo[] ValidateKeys(XamlFileInput[] inputs, string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare("", dataType: null, extraSource: extraSource);
        var compiler = CreateCompiler(schema, inputs);
        return compiler.ValidateResourceKeys(schema.Compilation, TestContext.Current.CancellationToken).ToArray();
    }

    private static WpfNativeBindingCompiler CreateCompiler(NativeFixture schema, XamlFileInput[] context)
    {
        var documents = ParseAll(schema, context);
        return new WpfNativeBindingCompiler(useBatchedValidation: true, documents);
    }

    private static XamlDocumentModel[] ParseAll(NativeFixture schema, XamlFileInput[] context)
    {
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(schema.Compilation, schema.Options);
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        var documents = context.Select(file => parser.Parse(file).Document).OfType<XamlDocumentModel>().ToArray();
        Assert.Equal(context.Length, documents.Length);
        return documents;
    }

    private static XamlFileInput ThemeDictionary(string targetPath, string group, string body, string extraDeclarations = "") =>
        new(targetPath, targetPath, "Page",
            $"<ResourceDictionary xmlns=\"{Presentation}\" xmlns:x=\"{Xaml}\" xmlns:tx=\"{Typed}\" xmlns:sys=\"{SysNamespace}\" {extraDeclarations}tx:ThemeGroup=\"{group}\">{body}</ResourceDictionary>");

    private static XamlFileInput PlainDictionary(string targetPath, string body) =>
        new(targetPath, targetPath, "Page",
            $"<ResourceDictionary xmlns=\"{Presentation}\" xmlns:x=\"{Xaml}\" xmlns:sys=\"{SysNamespace}\">{body}</ResourceDictionary>");
}
