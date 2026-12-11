using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Framework.Abstractions;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Framework;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class WpfXamlInputFailureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Migration_scan_reports_resource_facts_only_on_request(bool requested)
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources><ResourceDictionary x:Key="SuppliesDictionary">
              <SolidColorBrush x:Key="Accent" />
              <SolidColorBrush x:Key="Unused" />
            </ResourceDictionary></UserControl.Resources>
            <StackPanel>
              <Border Background="{Binding FallbackValue={StaticResource A\,B}}" />
              <Border Background="{DynamicResource A\=B}" />
              <Border Background="{StaticResource ResourceKey=A\{B}" />
              <Border Tag="{tx:Resource TypedKey}" xmlns:tx="urn:typed-xaml" />
              <Border Background="{StaticResource {x:Static local:ResourceKeys.Brush}}" />
              <Border><Border.Background><StaticResourceExtension ResourceKey="Inline" /></Border.Background></Border>
              <Border><Border.Background><StaticResource ResourceKey="Short" /></Border.Background></Border>
              <Border><Border.Background><DynamicResource ResourceKey="ShortDynamic" /></Border.Background></Border>
              <Border><Border.Background><StaticResourceExtension xmlns:fake="urn:foreign"
                  xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="fake">
                <fake:StaticResourceExtension.ResourceKey>Ignored</fake:StaticResourceExtension.ResourceKey>
                <StaticResourceExtension.ResourceKey>ObjectKey</StaticResourceExtension.ResourceKey>
              </StaticResourceExtension></Border.Background></Border>
            </StackPanel>
            """, dataType: null, extraSource: "namespace NativePrepareFixture; public static class ResourceKeys { public const string Brush = \"Accent\"; }");
        var file = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text));
        var settings = new Dictionary<string, string>
        {
            ["build_property.TypedXamlAnalyzeMigration"] = "true",
            ["build_property.TypedXamlAnalyzeResources"] = requested ? "true" : "false",
            ["build_property.TypedXamlMigrationProject"] = "Demo.csproj",
            ["build_property.TargetFramework"] = "net8.0-windows"
        };
        var options = new OptionsProvider(native: true, globalOverrides: settings,
            itemMetadata: new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                [file.Path] = new Dictionary<string, string> { ["build_metadata.AdditionalFiles.TypedXamlMigrationItem"] = "Page" }
            });
        var analysis = fixture.Compilation.WithAnalyzers([new WpfMigrationAnalyzer()], new AnalyzerOptions([file], options));
        var diagnostics = await analysis.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        var coverage = Assert.Single(diagnostics, d => d.Id == "TX0700");
        Assert.Equal(requested, coverage.Properties.TryGetValue("TypedXamlResourceInventory", out var serialized));
        if (!requested) return;

        using var json = System.Text.Json.JsonDocument.Parse(serialized!);
        var root = json.RootElement;
        Assert.False(root.GetProperty("HasUnresolvedReferences").GetBoolean());
        Assert.Equal(["Accent", "Unused"], root.GetProperty("Declarations").EnumerateArray()
            .Select(d => d.GetProperty("Key").GetString()).ToArray());
        Assert.Equal(["A,B", "A=B", "Accent", "A{B", "Inline", "ObjectKey", "Short", "ShortDynamic", "TypedKey"],
            root.GetProperty("References").EnumerateArray().Select(key => key.GetString()).ToArray());
    }

    private const string UnreadablePath = "Views/AUnreadable.xaml";

    [Fact]
    public void SourceGen_resolves_a_prefix_from_the_typed_xaml_project_setting()
    {
        var fixture = NativeTestSchema.Prepare("""<mapped:MappedPanel x:Name="NamedPanel" />""", dataType: null,
            extraSource: "namespace NativePrepareFixture { public sealed class MappedPanel : System.Windows.Controls.StackPanel { } }");
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new OptionsProvider(native: false, globalOverrides: new Dictionary<string, string>
        {
            ["build_property.TypedXamlGlobalXmlnsPrefixes"] = "mapped=clr-namespace:NativePrepareFixture",
            ["build_property.AvaloniaSourceGenGlobalXmlnsPrefixes"] = "mapped=clr-namespace:WrongNamespace"
        });
        var result = CreateDriver(fixture.Compilation, [input], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken).GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains(result.GeneratedTrees, tree => tree.GetText().ToString().Contains(
            "NativePrepareFixture.MappedPanel NamedPanel", StringComparison.Ordinal));
    }

    [Fact]
    public void Native_host_resolves_typed_xaml_options_without_enabling_sourcegen()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var options = new OptionsProvider(native: true, globalOverrides: new Dictionary<string, string>
        {
            ["build_property.TypedXamlGlobalXmlnsPrefixes"] = "mapped=clr-namespace:NativePrepareFixture",
            ["build_property.TypedXamlInferClassFromPath"] = "true",
            ["build_property.RootNamespace"] = "NativePrepareFixture",
            ["build_property.AvaloniaSourceGenGlobalXmlnsPrefixes"] = "mapped=clr-namespace:WrongNamespace",
            ["build_property.AvaloniaSourceGenInferClassFromPath"] = "false",
            ["build_property.AvaloniaSourceGenImplicitProjectNamespacesEnabled"] = "true",
            ["build_property.XamlSourceGenEnabled"] = "true",
            ["build_property.XamlSourceGenBackend"] = "SourceGen"
        });

        var effective = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(fixture.Compilation, options, [],
            WpfFrameworkProfile.Instance, out var issues, TestContext.Current.CancellationToken);

        Assert.Empty(issues);
        Assert.False(effective.IsEnabled);
        Assert.True(effective.InferClassFromPath);
        Assert.False(effective.ImplicitProjectNamespacesEnabled);
        Assert.Equal("NativePrepareFixture", effective.RootNamespace);
        var parser = WpfFrameworkProfile.Instance.BuildParserSettings(fixture.Compilation, effective);
        Assert.Equal("clr-namespace:NativePrepareFixture", parser.GlobalXmlnsPrefixes["mapped"]);
    }

    [Fact]
    public void Parser_prefixes_follow_the_current_compilation_and_options()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var referenceCompilation = fixture.Compilation.RemoveAllSyntaxTrees().WithAssemblyName("PrefixReference")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                [assembly: System.Windows.Markup.XmlnsPrefix(" urn:reference ", " shared ")]
                """));
        using var referenceImage = new MemoryStream();
        var emit = referenceCompilation.Emit(referenceImage, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        var compilation = fixture.Compilation.AddReferences(MetadataReference.CreateFromImage(referenceImage.ToArray()));
        var profile = WpfFrameworkProfile.Instance;

        Assert.Equal("urn:reference", profile.BuildParserSettings(compilation, fixture.Options).GlobalXmlnsPrefixes["shared"]);

        var updated = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            [assembly: System.Windows.Markup.XmlnsPrefix("urn:project", "shared")]
            """));
        var overrides = fixture.Options with { GlobalXmlnsPrefixes = "shared=urn:option" };

        Assert.Equal("urn:option", profile.BuildParserSettings(updated, overrides).GlobalXmlnsPrefixes["shared"]);
        Assert.Equal("urn:project", profile.BuildParserSettings(updated, fixture.Options).GlobalXmlnsPrefixes["shared"]);
        Assert.Equal("urn:reference", profile.BuildParserSettings(compilation, fixture.Options).GlobalXmlnsPrefixes["shared"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Obsolete_configuration_flags_do_not_activate_sourcegen(bool disabledByBuild)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock x:Name=\"HealthyLabel\" />");
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var obsoleteOptions = new Dictionary<string, string>
        {
            ["build_property.XamlSourceGenEnabled"] = "true",
            ["build_property.XamlSourceGenBackend"] = "SourceGen",
            ["build_property.AvaloniaSourceGenCompilerEnabled"] = "true",
            ["build_property.AvaloniaXamlCompilerBackend"] = "SourceGen"
        };
        if (disabledByBuild)
            obsoleteOptions["build_property._TypedXamlSourceGenEnabled"] = "false";
        var options = new OptionsProvider(native: false, graphEnabled: disabledByBuild, globalOverrides: obsoleteOptions);
        var result = CreateDriver(fixture.Compilation, [input], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken).GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void Native_editor_exposes_dictionary_constants_to_CSharp_and_updates_them_after_a_rename()
    {
        const string path = "Theme.xaml";
        const string markup = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:tx="urn:typed-xaml"
                tx:ResourceKeys.Class="Demo.ThemeKeys">
                <SolidColorBrush x:Key="Accent" Color="Red" />
            </ResourceDictionary>
            """;
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var input = new XamlText(path, _ => SourceText.From(markup, Encoding.UTF8));
        var options = new OptionsProvider(native: true, groups: new Dictionary<string, string> { [path] = "WxsgNativeResourceDictionary" });
        var cancellation = TestContext.Current.CancellationToken;
        var driver = CreateDriver(fixture.Compilation, [input], options)
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var initial, out var diagnostics, cancellation);
        Assert.Empty(diagnostics);
        Assert.Equal("Accent", Assert.IsAssignableFrom<IFieldSymbol>(
            Assert.Single(initial.GetTypeByMetadataName("Demo.ThemeKeys")!.GetMembers("Accent"))).ConstantValue);

        var renamedInput = new XamlText(path, _ => SourceText.From(markup.Replace("Accent", "Highlight"), Encoding.UTF8));
        driver.ReplaceAdditionalText(input, renamedInput)
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var updated, out diagnostics, cancellation);
        Assert.Empty(diagnostics);
        var keys = updated.GetTypeByMetadataName("Demo.ThemeKeys")!;
        Assert.Empty(keys.GetMembers("Accent"));
        Assert.Equal("Highlight", Assert.IsAssignableFrom<IFieldSymbol>(Assert.Single(keys.GetMembers("Highlight"))).ConstantValue);
    }

    [Fact]
    public void Native_design_time_generation_keeps_a_valid_sibling_after_a_read_failure()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock x:Name=\"HealthyLabel\" />");
        var options = new OptionsProvider(native: true);
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var driver = CreateDriver(fixture.Compilation, [UnreadableFile(), input], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var declarations = Assert.Single(result.Results.SelectMany(generator => generator.GeneratedSources)
            .Where(source => source.HintName.EndsWith(".native-design-time.g.cs", StringComparison.Ordinal)));
        Assert.Contains("HealthyLabel", declarations.SourceText.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Analyzers_report_an_unreadable_file_and_continue_with_later_files(bool native, bool throws)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{Binding MissingProperty}\" />");
        DiagnosticAnalyzer analyzer = native ? new WpfNativeDesignTimeAnalyzer() : new WpfBindingPathAnalyzer();
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new AnalyzerOptions([throws ? UnreadableFile() : new XamlText(UnreadablePath, _ => null), input],
            new OptionsProvider(native));
        var diagnostics = await fixture.Compilation.WithAnalyzers([analyzer], options)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        var readError = Assert.Single(diagnostics.Where(diagnostic => diagnostic.Id == "TX0313"));
        var location = readError.Location.GetLineSpan();
        Assert.Equal(UnreadablePath, location.Path);
        Assert.Equal(new LinePosition(0, 0), location.StartLinePosition);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");

        var warning = Assert.Single(diagnostics.Where(diagnostic => diagnostic.Id == "TX0210"));
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        var authored = warning.Location.GetLineSpan();
        Assert.Equal(fixture.Input.FilePath, authored.Path);
        var source = SourceText.From(fixture.Input.Text);
        var attributeStart = fixture.Input.Text.IndexOf("Text=\"{Binding MissingProperty}\"", StringComparison.Ordinal);
        var expectedSpan = native
            ? new TextSpan(fixture.Input.Text.IndexOf("MissingProperty", StringComparison.Ordinal), "MissingProperty".Length)
            : new TextSpan(attributeStart, 1);
        Assert.Equal(source.Lines.GetLinePositionSpan(expectedSpan), authored.Span);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_analysis_flags_unchanged_XAML_after_a_CSharp_member_rename(bool fileOnly)
    {
        const string markup = "<TextBlock Text=\"{wx:Bind TitleLine}\" />";
        const string model = "namespace NativePrepareFixture { public sealed class RenameModel : Model { public string TitleLine => \"title\"; } }";
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:RenameModel", extraSource: model);
        var xaml = SourceText.From(fixture.Input.Text, Encoding.UTF8);
        var input = new XamlText(fixture.Input.FilePath, _ => xaml);
        var options = new OptionsProvider(native: true);
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var cancellation = TestContext.Current.CancellationToken;
        var modelTree = fixture.Compilation.SyntaxTrees.Last();
        var updatedModel = modelTree.WithChangedText(SourceText.From(model.Replace("TitleLine", "TitleLines"), Encoding.UTF8));
        var updatedCompilation = fixture.Compilation.ReplaceSyntaxTree(modelTree, updatedModel);

        var initial = await Analyze(fixture.Compilation, input);
        Assert.DoesNotContain(initial, diagnostic => diagnostic.Id == "TX0215");
        var updated = await Analyze(updatedCompilation, input);
        var broken = Assert.Single(updated, diagnostic => diagnostic.Id == "TX0215");
        var location = broken.Location.GetLineSpan();
        Assert.Equal(input.Path, location.Path);
        var memberStart = fixture.Input.Text.IndexOf("TitleLine", StringComparison.Ordinal);
        var span = new TextSpan(memberStart, "TitleLine".Length);
        Assert.Equal(span, broken.Location.SourceSpan);
        Assert.Equal(xaml.Lines.GetLinePositionSpan(span), location.Span);
        Assert.Equal(DiagnosticSeverity.Error, broken.Severity);
        Assert.Contains("Did you mean 'TitleLines'?", broken.GetMessage(), StringComparison.Ordinal);

        var repairedText = SourceText.From(fixture.Input.Text.Replace("TitleLine", "TitleLines"), Encoding.UTF8);
        var repaired = await Analyze(updatedCompilation, new XamlText(input.Path, _ => repairedText));
        Assert.DoesNotContain(repaired, diagnostic => diagnostic.Id == "TX0215");

        async Task<ImmutableArray<Diagnostic>> Analyze(Compilation compilation, AdditionalText file)
        {
            var analysis = compilation.WithAnalyzers([analyzer], new AnalyzerOptions([file], options));
            if (!fileOnly) return await analysis.GetAnalyzerDiagnosticsAsync(cancellation);

            var result = await analysis.GetAnalysisResultAsync(file, cancellation);
            return result.AdditionalFileDiagnostics.TryGetValue(file, out var fileDiagnostics) &&
                fileDiagnostics.TryGetValue(analyzer, out var diagnostics) ? diagnostics : [];
        }
    }

    [Theory]
    [InlineData("Accent", "SharedKeys", "Key", "TX0227")]
    [InlineData("Different", "SharedKeys", "Key", "TX0228")]
    [InlineData("Accent", "OtherAssembly", "Key", "TX0228")]
    [InlineData("Accent", "SharedKeys", "OtherField", "TX0228")]
    public async Task A_referenced_key_needs_matching_implementation_and_compilation_evidence(
        string runtimeValue, string runtimeAssembly, string runtimeField, string diagnosticId)
    {
        var reference = NativeTestSchema.ControlReference("SharedKeys", """
            namespace Theme;
            public static class Keys { public const string Key = "Accent"; }
            """);
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <Color x:Key="{x:Static ext:Keys.Key}">Red</Color>
            </UserControl.Resources>
            <Border Background="{wx:Resource Accent}" />
            """, declarations: """xmlns:ext="clr-namespace:Theme;assembly=SharedKeys" """, reference: reference);
        var file = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text));
        var identity = new AssemblyIdentity(runtimeAssembly).GetDisplayName();
        using var hash = System.Security.Cryptography.SHA256.Create();
        var fingerprint = WpfResourceConstantFingerprint.Compute(hash, identity, "Theme.Keys", runtimeField, runtimeValue);
        var global = new Dictionary<string, string> { ["build_property._TypedXamlDesignTimeResourceConstants"] = fingerprint! };
        var options = new AnalyzerOptions([file], new OptionsProvider(native: true, globalOverrides: global));
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var analysis = fixture.Compilation.WithAnalyzers([analyzer], options);
        var result = await analysis.GetAnalysisResultAsync(file, TestContext.Current.CancellationToken);
        var diagnostics = result.AdditionalFileDiagnostics[file][analyzer];
        Assert.Equal(diagnosticId, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void Distinct_unpaired_utf16_code_units_keep_distinct_constant_fingerprints()
    {
        using var hash = System.Security.Cryptography.SHA256.Create();
        string? Compute(string value) => WpfResourceConstantFingerprint.Compute(hash, "Keys", "Theme.Keys", "Key", value);
        Assert.NotEqual(Compute("\uD800"), Compute("\uD801"));
        Assert.NotEqual(Compute("\uD800"), Compute("\uFFFD"));
    }

    [Theory]
    [InlineData(false, "N&#109;ae")]
    [InlineData(false, "CannotResolveThisMember")]
    [InlineData(true, "N&#109;ae")]
    public async Task Native_analysis_marks_the_authored_missing_member(bool dictionary, string rawMember)
    {
        var markup = $$"""
            <StackPanel>
              <TextBlock Text="{wx:Bind Path='Child.{{rawMember}}', Mode=OneWay}" />
            </StackPanel>
            """;
        var fixture = NativeTestSchema.Prepare(markup);
        var source = dictionary ? $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:wx="urn:typed-xaml" xmlns:local="clr-namespace:NativePrepareFixture">
              <DataTemplate x:Key="NameTemplate" x:DataType="local:Model">
                {{markup}}
              </DataTemplate>
            </ResourceDictionary>
            """ : fixture.Input.Text;
        source = source.Replace("\r\n", "\n").Replace("\n", "\r\n");

        var xaml = SourceText.From(source, Encoding.UTF8);
        var input = new XamlText(fixture.Input.FilePath, _ => xaml);
        var group = dictionary ? "WxsgNativeResourceDictionary" : "WxsgNativePage";
        var options = new OptionsProvider(native: true, groups: new Dictionary<string, string> { [input.Path] = group });
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var analysis = fixture.Compilation.WithAnalyzers([analyzer], new AnalyzerOptions([input], options));
        var result = await analysis.GetAnalysisResultAsync(input, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(result.AdditionalFileDiagnostics[input][analyzer],
            diagnostic => diagnostic.Id == "TX0215");

        var memberStart = source.IndexOf("Child." + rawMember, StringComparison.Ordinal) + "Child.".Length;
        var expectedSpan = new TextSpan(memberStart, rawMember.Length);
        Assert.Equal(expectedSpan, diagnostic.Location.SourceSpan);
        Assert.Equal(rawMember, xaml.ToString(diagnostic.Location.SourceSpan));
        Assert.Equal(xaml.Lines.GetLinePositionSpan(expectedSpan), diagnostic.Location.GetLineSpan().Span);
        if (rawMember == "CannotResolveThisMember")
            Assert.DoesNotContain("Did you mean", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, """<TextBlock Text="{Binding Child.Nmae}" />""", "Nmae", true)]
    [InlineData(false, """<TextBlock Text="{Binding Missing.Name}" />""", "Missing", true)]
    [InlineData(false, """<TextBlock Text="{Binding Mode=OneWay, Path='Child.N&#109;ae'}" />""", "N&#109;ae", true)]
    [InlineData(true, """<TextBlock Text="{Binding Path=Child.Nmae}" />""", "Nmae", true)]
    [InlineData(false, """<TextBlock Text="{Binding Child.Name, Path=Child.Nmae}" />""", "Nmae", false)]
    [InlineData(false, """<TextBlock Text="{Binding Path=DataContext.Child.Nmae, RelativeSource={RelativeSource AncestorType=ListBox}, x:DataType=local:Model}" />""", "Nmae", true)]
    [InlineData(false, """<TextBlock Text="{Binding FallbackValue=N&#97;meX, RelativeSource={RelativeSource Self}, Path=N&#97;meX}" />""", "N&#97;meX", true, "TX0219")]
    [InlineData(false, """<TextBlock x:Name="Source" Text="{Binding WrongProperty, ElementName=Source}" />""", "WrongProperty", true, "TX0219")]
    [InlineData(false, """<TextBlock Text="{wx:Self WrongProperty}" />""", "WrongProperty", true, "TX0219")]
    [InlineData(false, """<TextBlock><TextBlock.Text><Binding FallbackValue="B&#97;d" Path="Child.B&#97;d" /></TextBlock.Text></TextBlock>""", "B&#97;d", true)]
    [InlineData(false, """<TextBlock><TextBlock.Text><Binding Path="DataContext.Child.Oops" x:DataType="local:Model" RelativeSource="{RelativeSource AncestorType=ListBox}" /></TextBlock.Text></TextBlock>""", "Oops", true)]
    public async Task Native_ordinary_binding_warning_marks_the_verified_member(
        bool dictionary, string markup, string member, bool precise, string code = "TX0210")
    {
        var fixture = NativeTestSchema.Prepare(markup);
        var source = dictionary ? $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:local="clr-namespace:NativePrepareFixture">
              <DataTemplate DataType="{x:Type local:Model}">
                {{markup}}
              </DataTemplate>
            </ResourceDictionary>
            """ : fixture.Input.Text;
        var xaml = SourceText.From(source.Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.UTF8);
        var input = new XamlText(fixture.Input.FilePath, _ => xaml);
        var group = dictionary ? "WxsgNativeResourceDictionary" : "WxsgNativePage";
        var provider = new OptionsProvider(native: true, groups: new Dictionary<string, string> { [input.Path] = group });
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var analysis = fixture.Compilation.WithAnalyzers([analyzer], new AnalyzerOptions([input], provider));
        var result = await analysis.GetAnalysisResultAsync(input, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(result.AdditionalFileDiagnostics[input][analyzer],
            diagnostic => diagnostic.Id == code);

        var expected = precise ? member : "T";
        var text = xaml.ToString();
        var expectedStart = precise ? text.LastIndexOf(member, StringComparison.Ordinal) : text.IndexOf("Text=", StringComparison.Ordinal);
        var span = new TextSpan(expectedStart, expected.Length);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(input.Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(span, diagnostic.Location.SourceSpan);
        Assert.Equal(expected, xaml.ToString(diagnostic.Location.SourceSpan));
        Assert.Equal(xaml.Lines.GetLinePositionSpan(span), diagnostic.Location.GetLineSpan().Span);
    }

    [Theory]
    [InlineData("""{wx:Resource Accent}""", "Accent", "TX0228")]
    [InlineData("""{wx:Resource Key = 'Key'}""", "Key", "TX0228")]
    [InlineData("""{wx:Resource Key = 'R&#x1F4A1;&amp; Accent'}""", "R&#x1F4A1;&amp; Accent", "TX0228")]
    [InlineData("""{wx:Resource &quot;Accent, primary&quot;}""", "Accent, primary", "TX0228")]
    [InlineData("""{wx:Resource Key=A, Key=B}""", null, "TX0227")]
    [InlineData("""{Binding Converter={wx:Resource Accent}}""", null, "TX0227")]
    [InlineData("""{wx:Resource Key=Key}""", "Key", "TX0228", true)]
    public async Task Native_resource_editor_marks_only_the_verified_authored_key(string value, string? key, string id, bool dictionary = false)
    {
        var markup = "<Border x:Key=\"Preview\" Tag=\"Accent\" Background=\"" + value + "\" />";
        var fixture = NativeTestSchema.Prepare(markup);
        var text = dictionary ? $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:wx="urn:typed-xaml">
              {{markup}}
            </ResourceDictionary>
            """ : fixture.Input.Text;
        var source = SourceText.From(text);
        var input = new XamlText(fixture.Input.FilePath, _ => source);
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var group = dictionary ? "WxsgNativeResourceDictionary" : "WxsgNativePage";
        var provider = new OptionsProvider(native: true, groups: new Dictionary<string, string> { [input.Path] = group });
        var analysis = fixture.Compilation.WithAnalyzers([analyzer], new AnalyzerOptions([input], provider));
        var result = await analysis.GetAnalysisResultAsync(input, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(result.AdditionalFileDiagnostics[input][analyzer], item => item.Id == id);
        var offset = key is null ? text.IndexOf("Background=", StringComparison.Ordinal)
            : text.LastIndexOf(key, StringComparison.Ordinal);
        var expected = new TextSpan(offset, key?.Length ?? 1);
        Assert.Equal(expected, diagnostic.Location.SourceSpan);
        Assert.Equal(source.Lines.GetLinePositionSpan(expected), diagnostic.Location.GetLineSpan().Span);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Native_analysis_uses_live_application_and_dictionary_resource_snapshots(bool selectedResources, bool fileOnly)
    {
        const string markup = """<Border Background="{wx:Resource Accent}" />""";
        const string application = """
            <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         x:Class="NativePrepareFixture.TestApp">
              <Application.Resources>
                <ResourceDictionary Source="Themes/Accent.xaml" />
              </Application.Resources>
            </Application>
            """;
        const string applicationPath = "App.xaml";
        const string dictionaryPath = "Linked/Physical.xaml";
        var fixture = NativeTestSchema.Prepare(markup, extraSource: """
            namespace NativePrepareFixture { public partial class TestApp : System.Windows.Application { } }
            """);
        var view = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text));
        var app = new XamlText(applicationPath, _ => SourceText.From(application));
        var options = new OptionsProvider(native: true, itemMetadata: new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            [applicationPath] = ResourceMetadata("WxsgNativeApplicationDefinition", applicationPath),
            [dictionaryPath] = ResourceMetadata("WxsgNativeResourceDictionary", "Themes/Accent.xaml")
        });
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.DoesNotContain(await Analyze(_ => ResourceDictionary("""<SolidColorBrush x:Key="Accent" />""")),
            diagnostic => diagnostic.Id is "TX0227" or "TX0228");

        var incompatible = await Analyze(_ => ResourceDictionary("""<Color x:Key="Accent">Green</Color>"""));
        var mismatch = Assert.Single(incompatible, diagnostic => diagnostic.Id == "TX0227");
        Assert.Equal(view.Path, mismatch.Location.GetLineSpan().Path);
        Assert.Equal(new LinePosition(1, markup.IndexOf("Accent}", StringComparison.Ordinal)),
            mismatch.Location.GetLineSpan().StartLinePosition);
        Assert.Contains("cannot be assigned", mismatch.GetMessage(), StringComparison.Ordinal);

        var missing = await Analyze(_ => ResourceDictionary("""<SolidColorBrush x:Key="AnotherKey" />"""));
        Assert.Contains("was not found", Assert.Single(missing, diagnostic => diagnostic.Id == "TX0227").GetMessage(),
            StringComparison.Ordinal);

        if (!selectedResources)
        {
            var unavailable = await Analyze(_ => throw new IOException("Unavailable resource buffer."));
            var warning = Assert.Single(unavailable, diagnostic => diagnostic.Id == "TX0228");
            Assert.Equal(view.Path, warning.Location.GetLineSpan().Path);
            Assert.DoesNotContain(unavailable, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        }

        Dictionary<string, string> ResourceMetadata(string group, string targetPath) =>
            selectedResources
                ? new Dictionary<string, string>
                {
                    ["build_metadata.AdditionalFiles.SourceItemGroup"] = group,
                    ["build_metadata.AdditionalFiles.TargetPath"] = targetPath
                }
                : new Dictionary<string, string>
                {
                    ["build_metadata.AdditionalFiles.SourceItemGroup"] = "AnotherAnalyzer",
                    ["build_metadata.AdditionalFiles.TargetPath"] = "AnotherAnalyzer.xaml",
                    ["build_metadata._TypedXamlResourceContext.TargetPath"] = targetPath
                };

        static SourceText ResourceDictionary(string entries) => SourceText.From(
            $"""
             <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                 {entries}
             </ResourceDictionary>
             """);

        async Task<ImmutableArray<Diagnostic>> Analyze(Func<CancellationToken, SourceText?> readResources)
        {
            var analysis = fixture.Compilation.WithAnalyzers([analyzer],
                new AnalyzerOptions([view, app, new XamlText(dictionaryPath, readResources)], options));
            if (!fileOnly) return await analysis.GetAnalyzerDiagnosticsAsync(cancellationToken);

            var result = await analysis.GetAnalysisResultAsync(view, cancellationToken);
            return result.AdditionalFileDiagnostics.TryGetValue(view, out var fileDiagnostics) &&
                fileDiagnostics.TryGetValue(analyzer, out var diagnostics) ? diagnostics : [];
        }
    }

    [Theory]
    [InlineData("<x:Code><![CDATA[int Fault() => MissingSymbol;]]></x:Code>")]
    [InlineData("<x:Code><![CDATA[\n\nint Fault() => MissingSymbol;\n]]></x:Code>")]
    [InlineData("<x:Code\n>\n  <![CDATA[\nint Fault() => MissingSymbol;]]></x:Code>")]
    [InlineData("<x:Code>\r\nint Fault() =&gt; MissingSymbol;</x:Code>")]
    [InlineData("<x:Code><![CDATA[int First() => 1;\n]]><!-- skipped\nxml lines --><![CDATA[\nint Fault() => MissingSymbol;]]></x:Code>")]
    public void SourceGen_maps_inline_code_and_named_fields_to_their_authored_Xaml_lines(string code)
    {
        var fixture = NativeTestSchema.Prepare("<Border x:Name=\"LocationProbe\" />\n" + code, dataType: null);
        var text = SourceText.From(fixture.Input.Text, Encoding.UTF8);
        var input = new XamlText(fixture.Input.FilePath, _ => text);
        CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: false))
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out _, TestContext.Current.CancellationToken);

        var diagnostic = Assert.Single(output.GetDiagnostics(TestContext.Current.CancellationToken),
            value => value.Id == "CS0103" && value.GetMessage().Contains("MissingSymbol", StringComparison.Ordinal));
        AssertAuthoredLine(diagnostic.Location, "MissingSymbol");

        var field = Assert.Single(output.GetTypeByMetadataName("NativePrepareFixture.View")!.GetMembers("LocationProbe"));
        AssertAuthoredLine(Assert.Single(field.Locations), "LocationProbe");

        void AssertAuthoredLine(Location location, string token)
        {
            var mapped = location.GetMappedLineSpan();
            Assert.Equal(input.Path, mapped.Path);
            Assert.Equal(text.Lines.GetLinePosition(fixture.Input.Text.IndexOf(token, StringComparison.Ordinal)).Line,
                mapped.StartLinePosition.Line);
        }
    }

    [Fact]
    public void Xml_fragment_boundaries_do_not_insert_CSharp_directives_inside_literals_or_identifiers()
    {
        const string body = """
            <x:Code><![CDATA[public const string Split]]><!-- split
            identifier --><![CDATA[Value = @"one]]><!-- split
            string --><![CDATA[
            two";
            private string Interpolated() => $@"total {1 +
            ]]><!-- split expression
            across XML --><![CDATA[  2} today";
            private int Fault() => MissingSymbol;]]></x:Code>
            """;
        var fixture = NativeTestSchema.Prepare(body, dataType: null);
        var text = SourceText.From(fixture.Input.Text, Encoding.UTF8);
        var input = new XamlText(fixture.Input.FilePath, _ => text);
        CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: false))
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out _, TestContext.Current.CancellationToken);

        var constant = Assert.IsAssignableFrom<IFieldSymbol>(
            Assert.Single(output.GetTypeByMetadataName("NativePrepareFixture.View")!.GetMembers("SplitValue")));
        Assert.Equal("one\ntwo", constant.ConstantValue);
        var issue = Assert.Single(output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0103", issue.Id);
        var mapped = issue.Location.GetMappedLineSpan();
        Assert.Equal(input.Path, mapped.Path);
        Assert.Equal(text.Lines.GetLinePosition(fixture.Input.Text.IndexOf("MissingSymbol", StringComparison.Ordinal)).Line,
            mapped.StartLinePosition.Line);
    }

    [Fact]
    public void Xml_fragments_preserve_conditional_CSharp_lexing_with_the_consumers_defined_symbols()
    {
        const string body = """
            <x:Code><![CDATA[
            #if XAML_FEATURE
            public const string FeatureValue = @"start
            #else
            first fake
            ]]><!-- skipped
            XML line --><![CDATA[second fake
            #endif
            ";
            #endif
            ]]></x:Code>
            """;
        var fixture = NativeTestSchema.Prepare(body, dataType: null);
        var compilation = fixture.Compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(
            fixture.Compilation.SyntaxTrees.Select(tree => CSharpSyntaxTree.ParseText(tree.GetText(),
                ((CSharpParseOptions)tree.Options).WithPreprocessorSymbols("XAML_FEATURE"), tree.FilePath)));
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        CreateDriver(compilation, [input], new OptionsProvider(native: false))
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics,
                TestContext.Current.CancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        using var image = new MemoryStream();
        var result = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var constant = Assert.IsAssignableFrom<IFieldSymbol>(
            Assert.Single(output.GetTypeByMetadataName("NativePrepareFixture.View")!.GetMembers("FeatureValue")));
        Assert.Equal("start\n#else\nfirst fake\nsecond fake\n#endif\n", constant.ConstantValue);
    }

    [Fact]
    public void A_class_backed_SourceGen_view_can_call_an_inline_member_and_keep_its_real_content()
    {
        var fixture = NativeTestSchema.Prepare("""
            <x:Code><![CDATA[public string ReadLabel() => Label.Text;]]></x:Code>
            <TextBlock x:Name="Label" Text="Ready" />
            """, dataType: null);
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: false))
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out var diagnostics,
                TestContext.Current.CancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "TX0101" ||
            diagnostic.Severity == DiagnosticSeverity.Error);
        using var image = new MemoryStream();
        Assert.True(output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        Assert.Single(output.GetTypeByMetadataName("NativePrepareFixture.View")!.GetMembers("ReadLabel"));
    }

    [Fact]
    public void SourceGen_reports_the_retired_namespace_at_the_authored_declaration()
    {
        const string markup = """<TextBlock xmlns:legacy="urn:wxsg" Text="{legacy:Bind Name}" />""";
        var fixture = NativeTestSchema.Prepare(markup);
        var input = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var result = CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: false))
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken).GetRunResult();

        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "TX0229");
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(input.Path, error.Location.GetLineSpan().Path);
        Assert.Equal(new LinePosition(1, markup.IndexOf("xmlns:legacy", StringComparison.Ordinal)),
            error.Location.GetLineSpan().StartLinePosition);
        Assert.Contains("urn:typed-xaml", error.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cancellation_during_a_read_cancels_the_design_time_generation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var input = new XamlText(UnreadablePath, token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return null;
        });

        var driver = CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: true));
        Assert.ThrowsAny<OperationCanceledException>(() => driver.RunGenerators(fixture.Compilation, cancellation.Token));
    }

    [Fact]
    public void Native_design_time_generation_keeps_later_sources_after_a_duplicate_hint_failure()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock x:Name=\"HealthyLabel\" />",
            extraSource: "namespace NativePrepareFixture { public partial class OtherView : System.Windows.Controls.UserControl { } }");
        const string firstPath = "Views/First/Page.xaml";
        const string duplicatePath = "Views/Second/Page.xaml";
        const string laterPath = "Views/Third/Other.xaml";
        var driver = CreateDriver(fixture.Compilation,
            [new XamlText(firstPath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8)),
             new XamlText(duplicatePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8)),
             new XamlText(laterPath, _ => SourceText.From(
                 fixture.Input.Text.Replace("NativePrepareFixture.View", "NativePrepareFixture.OtherView"), Encoding.UTF8))],
            new OptionsProvider(native: true)).RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "TX0314");
        Assert.Equal(duplicatePath, error.Location.GetLineSpan().Path);
        Assert.Contains("generating Native design-time declarations", error.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("ArgumentException", error.GetMessage(), StringComparison.Ordinal);
        var declarations = result.Results.SelectMany(generator => generator.GeneratedSources)
            .Where(source => source.HintName.EndsWith(".native-design-time.g.cs", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, declarations.Length);
        Assert.Contains(declarations, source => source.SourceText.ToString().Contains("class OtherView", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Analysis_reports_an_unexpected_callback_failure_and_preserves_other_diagnostics(bool native)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{Binding MissingProperty}\" />");
        var invalid = new XamlText(UnreadablePath, _ => new InvalidLineMapText(fixture.Input.Text));
        var valid = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new AnalyzerOptions([invalid, valid], new OptionsProvider(native));
        DiagnosticAnalyzer analyzer = native ? new WpfNativeDesignTimeAnalyzer() : new WpfBindingPathAnalyzer();
        var diagnostics = await fixture.Compilation.WithAnalyzers([analyzer], options)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        var error = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "TX0314");
        Assert.Equal(UnreadablePath, error.Location.GetLineSpan().Path);
        Assert.Contains(native ? "analyzing Native design-time XAML" : "analyzing SourceGen binding paths",
            error.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("Fixture line map failed.", error.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Id == "TX0210" && diagnostic.Location.GetLineSpan().Path == fixture.Input.FilePath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_during_a_read_cancels_analysis(bool native)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var input = new XamlText(UnreadablePath, token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return null;
        });

        var options = new AnalyzerOptions([input], new OptionsProvider(native));
        DiagnosticAnalyzer analyzer = native ? new WpfNativeDesignTimeAnalyzer() : new WpfBindingPathAnalyzer();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await fixture.Compilation.WithAnalyzers([analyzer], options)
                .GetAnalyzerDiagnosticsAsync(cancellation.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Theme_input_failure_is_reported_only_when_opted_in_and_preserves_other_callbacks(bool enabled)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        const string appPath = "App.xaml";
        const string themePath = "Themes/Generic.xaml";
        var brokenApp = new XamlText(appPath, _ => throw new InvalidOperationException("Fixture application read failed."));
        var theme = new XamlText(themePath, _ => throw new InvalidOperationException("Classless input uses metadata only."));
        var options = new OptionsProvider(native: false, graphEnabled: false, enableThemes: enabled, attribution: true,
            groups: new Dictionary<string, string> { [appPath] = "ApplicationDefinition", [themePath] = "ClasslessPage" });
        var driver = CreateDriver(fixture.Compilation, [brokenApp, theme], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        var sources = result.Results.SelectMany(generator => generator.GeneratedSources).ToArray();
        Assert.Contains(sources, source => source.HintName == "__WxsgPoweredBy.wpf.g.cs");
        if (enabled)
        {
            var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "TX0314");
            Assert.Equal(appPath, error.Location.GetLineSpan().Path);
            Assert.Contains("Fixture application read failed.", error.GetMessage(), StringComparison.Ordinal);
            var loader = Assert.Single(sources, source => source.HintName == "__WxsgThemeLoader.wpf.g.cs");
            Assert.Contains("Generic.xaml", loader.SourceText.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Id == "TX0314");
            Assert.DoesNotContain(sources, source => source.HintName == "__WxsgThemeLoader.wpf.g.cs");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shared_SourceGen_reports_unreadable_XAML_and_configuration_and_keeps_a_healthy_page(bool throws)
    {
        const string configurationPath = "Configuration/xaml-sourcegen.config.json";
        var fixture = NativeTestSchema.Prepare("<TextBlock x:Name=\"HealthyLabel\" />");
        var config = new XamlText(configurationPath, ReadBrokenFile);
        var xaml = new XamlText(UnreadablePath, ReadBrokenFile);
        var healthy = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new OptionsProvider(native: false);
        var driver = CreateDriver(fixture.Compilation, [config, xaml, healthy], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        var configError = Assert.Single(result.Diagnostics, item => item.Location.GetLineSpan().Path == configurationPath);
        AssertReadFailure(configError, configurationPath, "configuration", throws);
        var xamlError = Assert.Single(result.Diagnostics, item => item.Location.GetLineSpan().Path == UnreadablePath);
        AssertReadFailure(xamlError, UnreadablePath, "XAML", throws);
        Assert.Contains(result.GeneratedTrees, tree => tree.GetText().ToString().Contains("HealthyLabel", StringComparison.Ordinal));

        var effective = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(fixture.Compilation, options, [config],
            WpfFrameworkProfile.Instance, out var issues, TestContext.Current.CancellationToken);
        Assert.True(effective.IsEnabled);
        var issue = Assert.Single(issues, item => item.Code == "AXSG0201");
        Assert.Equal(configurationPath, issue.SourceName);

        SourceText? ReadBrokenFile(CancellationToken _) =>
            throws ? throw new IOException("Shared input fixture failed.") : null;
    }

    [Fact]
    public void Shared_SourceGen_reports_an_unreadable_transform_rule_and_keeps_a_healthy_page()
    {
        const string rulePath = "Transforms/Unreadable.rules";
        var fixture = NativeTestSchema.Prepare("<TextBlock x:Name=\"HealthyLabel\" />");
        var rule = new XamlText(rulePath, _ => throw new IOException("Shared input fixture failed."));
        var healthy = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new OptionsProvider(native: false, groups: new Dictionary<string, string> { [rulePath] = "TransformRule" });
        var driver = CreateDriver(fixture.Compilation, [rule, healthy], options, new TransformInputGenerator())
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();

        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        AssertReadFailure(Assert.Single(result.Diagnostics, item => item.Id == "AXSG0201"), rulePath, "transform rule", throws: true, expectedId: "AXSG0201");
        Assert.Contains(result.GeneratedTrees, tree => tree.GetText().ToString().Contains("HealthyLabel", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(UnreadablePath)]
    [InlineData("Configuration/xaml-sourcegen.config.json")]
    public void Cancellation_during_a_shared_SourceGen_read_cancels_generation(string path)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var input = new XamlText(path, token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return null;
        });

        var driver = CreateDriver(fixture.Compilation, [input], new OptionsProvider(native: false));
        Assert.ThrowsAny<OperationCanceledException>(() => driver.RunGenerators(fixture.Compilation, cancellation.Token));
    }

    [Fact]
    public void Cancellation_signaled_by_the_last_configuration_read_cancels_the_direct_options_query()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var configuration = new XamlText("Configuration/xaml-sourcegen.config.json", _ =>
        {
            cancellation.Cancel();
            return SourceText.From("""{"schemaVersion":1}""", Encoding.UTF8);
        });

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            XamlSourceGeneratorCompilerHost.GetGeneratorOptions(fixture.Compilation, new OptionsProvider(native: false),
                [configuration], WpfFrameworkProfile.Instance, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    private static void AssertReadFailure(Diagnostic error, string path, string kind, bool throws, string expectedId = "TX0841")
    {
        Assert.Equal(expectedId, error.Id);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(path, error.Location.GetLineSpan().Path);
        Assert.Equal(new LinePosition(0, 0), error.Location.GetLineSpan().StartLinePosition);
        Assert.Contains("Could not read " + kind + " input.", error.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(throws ? "Shared input fixture failed." : "supplied no text", error.GetMessage(), StringComparison.Ordinal);
    }

    // WPF does not import legacy transform-rule files. Enable that input group for the shared host regression.
    private sealed class TransformInputGenerator : IIncrementalGenerator, IXamlFrameworkProfile, IXamlFrameworkBuildContract,
        IXamlFrameworkConfigurationOptionsProvider
    {
        private static WpfFrameworkProfile Wpf => WpfFrameworkProfile.Instance;
        private static IXamlFrameworkBuildContract WpfContract => Wpf.BuildContract;

        public string Id => Wpf.Id;
        public IXamlFrameworkBuildContract BuildContract => this;
        public AnalyzerConfigOptions MapGlobalOptions(AnalyzerConfigOptions options) =>
            ((IXamlFrameworkConfigurationOptionsProvider)Wpf).MapGlobalOptions(options);
        public IXamlFrameworkTransformProvider TransformProvider => Wpf.TransformProvider;
        public ImmutableArray<string> Tier1SeedClrNamespaces => Wpf.Tier1SeedClrNamespaces;
        public IXamlFrameworkSemanticBinder CreateSemanticBinder() => Wpf.CreateSemanticBinder();
        public IXamlFrameworkEmitter CreateEmitter() => Wpf.CreateEmitter();
        public ImmutableArray<IXamlDocumentEnricher> CreateDocumentEnrichers() => Wpf.CreateDocumentEnrichers();
        public XamlFrameworkParserSettings BuildParserSettings(Compilation compilation, GeneratorOptions options) =>
            Wpf.BuildParserSettings(compilation, options);

        public string SourceItemGroupMetadataName => WpfContract.SourceItemGroupMetadataName;
        public string TargetPathMetadataName => WpfContract.TargetPathMetadataName;
        public string XamlSourceItemGroup => WpfContract.XamlSourceItemGroup;
        public string TransformRuleSourceItemGroup => "TransformRule";
        public bool IsXamlPath(string path) => WpfContract.IsXamlPath(path);
        public bool IsXamlSourceItemGroup(string? sourceItemGroup) => WpfContract.IsXamlSourceItemGroup(sourceItemGroup);
        public bool IsTransformRuleSourceItemGroup(string? sourceItemGroup) => sourceItemGroup == TransformRuleSourceItemGroup;
        public string NormalizeSourceItemGroup(string? sourceItemGroup) => WpfContract.NormalizeSourceItemGroup(sourceItemGroup);

        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            XamlSourceGeneratorCompilerHost.Initialize(context, this);
    }

    private sealed class InvalidLineMapText(string content) : SourceText
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override int Length => content.Length;
        public override char this[int position] => content[position];
        public override void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count) =>
            content.CopyTo(sourceIndex, destination, destinationIndex, count);

        public override string ToString() => content;

        protected override TextLineCollection GetLinesCore() => throw new InvalidOperationException("Fixture line map failed.");
    }

    [Fact]
    public async Task A_shared_parse_failure_keeps_its_location_and_peer_diagnostics_keep_their_IDs()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock>");
        var raw = Assert.Single(fixture.Result.Diagnostics, item => item.Id == "AXSG0001");
        var file = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var cancellation = TestContext.Current.CancellationToken;

        var driver = CSharpGeneratorDriver.Create(
            [new WpfXamlSourceGenerator().AsSourceGenerator(), new PeerDiagnosticGenerator()],
            [file], (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options, new OptionsProvider(native: false));
        var generated = driver.RunGenerators(fixture.Compilation, cancellation).GetRunResult().Diagnostics;
        AssertTypedParseFailure(generated);
        var peer = Assert.Single(generated, item => item.Id == "AXSG0001");
        Assert.Equal("Peer diagnostic", peer.GetMessage());
        Assert.Equal(DiagnosticSeverity.Warning, peer.Severity);

        var options = new AnalyzerOptions([file], new OptionsProvider(native: true));
        var analyzer = new WpfNativeDesignTimeAnalyzer();
        var analyzed = await fixture.Compilation.WithAnalyzers([analyzer], options).GetAnalyzerDiagnosticsAsync(cancellation);
        Assert.DoesNotContain(analyzed, item => item.Id is "AXSG0001" or "AD0001");
        AssertTypedParseFailure(analyzed);

        void AssertTypedParseFailure(ImmutableArray<Diagnostic> diagnostics)
        {
            var error = Assert.Single(diagnostics, item => item.Id == "TX0801");
            var location = error.Location.GetLineSpan();
            Assert.Equal(raw.FilePath, location.Path);
            Assert.Equal(new LinePosition(raw.Line - 1, raw.Column - 1), location.StartLinePosition);
            Assert.Equal(DiagnosticSeverity.Error, error.Severity);
            Assert.Equal(raw.Message, error.GetMessage());
            Assert.EndsWith("#shared-compiler-diagnostics", error.Descriptor.HelpLinkUri, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Invalid_parser_setting_mentions_the_WPF_project_property()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var file = new XamlText(fixture.Input.FilePath, _ => SourceText.From(fixture.Input.Text, Encoding.UTF8));
        var options = new OptionsProvider(native: false, globalOverrides: new Dictionary<string, string>
        {
            ["build_property.TypedXamlInferClassFromPath"] = "AvaloniaSourceGenInferClassFromPath"
        });
        var result = CreateDriver(fixture.Compilation, [file], options)
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken).GetRunResult();

        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "TX0911");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("[MsBuild] Invalid boolean value 'AvaloniaSourceGenInferClassFromPath' for MSBuild property 'TypedXamlInferClassFromPath'.",
            warning.GetMessage());
    }

    private sealed class PeerDiagnosticGenerator : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context) { }

        public void Execute(GeneratorExecutionContext context)
        {
            var descriptor = new DiagnosticDescriptor("AXSG0001", "Peer diagnostic", "Peer diagnostic", "Peer",
                DiagnosticSeverity.Warning, isEnabledByDefault: true);
            context.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None));
        }
    }

    private static GeneratorDriver CreateDriver(Compilation compilation, ImmutableArray<AdditionalText> files,
        AnalyzerConfigOptionsProvider options, IIncrementalGenerator? generator = null) =>
        CSharpGeneratorDriver.Create([(generator ?? new WpfXamlSourceGenerator()).AsSourceGenerator()], files,
            (CSharpParseOptions)compilation.SyntaxTrees.First().Options, options);

    private static AdditionalText UnreadableFile() =>
        new XamlText(UnreadablePath, _ => throw new IOException("Could not read the test fixture."));

    private sealed class XamlText(string path, Func<CancellationToken, SourceText?> read) : AdditionalText
    {
        public override string Path => path;
        public override SourceText? GetText(CancellationToken cancellationToken = default) => read(cancellationToken);
    }

    private sealed class OptionsProvider(bool native, bool graphEnabled = true, bool enableThemes = false,
        bool attribution = false, IReadOnlyDictionary<string, string>? groups = null,
        IReadOnlyDictionary<string, string>? globalOverrides = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? itemMetadata = null) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(new Dictionary<string, string>
        {
            ["build_property.TypedXamlEnabled"] = native || graphEnabled ? "true" : "false",
            ["build_property.TypedXamlBackend"] = native ? "Native" : "SourceGen",
            ["build_property.TypedXamlValidateBindings"] = "true",
            ["build_property.DesignTimeBuild"] = native ? "true" : "false",
            ["build_property.SkipCompilerExecution"] = native ? "true" : "false",
            ["build_property.TypedXamlAutoMergeClasslessResources"] = enableThemes ? "true" : "false",
            ["build_property.TypedXamlAppendPoweredBy"] = attribution ? "true" : "false"
        }, globalOverrides);

        private AnalyzerConfigOptions FileOptions { get; } = new Options(new Dictionary<string, string>
        {
            ["build_metadata.AdditionalFiles.SourceItemGroup"] = native ? "WxsgNativePage" : "Page"
        });

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
        {
            if (itemMetadata is not null && itemMetadata.TryGetValue(textFile.Path, out var metadata))
                return new Options(metadata);
            return groups is not null && groups.TryGetValue(textFile.Path, out var group)
                ? new Options(new Dictionary<string, string> { ["build_metadata.AdditionalFiles.SourceItemGroup"] = group })
                : FileOptions;
        }
    }

    private sealed class Options(IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string>? overrides = null) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) =>
            (overrides is not null && overrides.TryGetValue(key, out value!)) || values.TryGetValue(key, out value!);
    }
}
