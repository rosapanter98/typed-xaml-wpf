using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

namespace Wxsg.Tests;

/// <summary>
/// Builds the WXSG generator projects once before any sample test runs.
/// Without this, parallel tests that each run `dotnet build -t:Rebuild` on
/// samples with shared ProjectReferences race to clean/write the same DLLs.
/// </summary>
public sealed class WxsgBuildFixture : IDisposable
{
    public WxsgBuildFixture()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var repoRoot = GetWxsgRepositoryRoot();
        var buildTasksProjectPath = Path.Combine(
            repoRoot,
            "src",
            "XamlToCSharpGenerator.Build.Tasks",
            "XamlToCSharpGenerator.Build.Tasks.csproj");
        var generatorProjectPath = Path.Combine(
            repoRoot,
            "src",
            "XamlToCSharpGenerator.Generator.WPF",
            "XamlToCSharpGenerator.Generator.WPF.csproj");

        var (buildTasksCode, buildTasksOutput) = RunProcess(
            repoRoot, "dotnet",
            $"build \"{buildTasksProjectPath}\" --nologo -c Debug -m:1 /nodeReuse:false --disable-build-servers");
        if (buildTasksCode != 0)
            throw new InvalidOperationException($"WXSG task pre-build failed:\n{buildTasksOutput}");

        var (buildGeneratorCode, buildGeneratorOutput) = RunProcess(
            repoRoot, "dotnet",
            $"build \"{generatorProjectPath}\" --nologo -c Debug -f netstandard2.0 -m:1 /nodeReuse:false --disable-build-servers");
        if (buildGeneratorCode != 0)
            throw new InvalidOperationException($"WXSG generator pre-build failed:\n{buildGeneratorOutput}");
    }

    public void Dispose() { }

    private static string GetWxsgRepositoryRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));

    private static (int ExitCode, string Output) RunProcess(string workingDirectory, string fileName, string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)TimeSpan.FromMinutes(5).TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            catch
            {
            }
        }

        System.Threading.Tasks.Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}

public class WpfSampleRegressionTests : IClassFixture<WxsgBuildFixture>
{
    private const string DefaultSampleFramework = "net10.0-windows";

    [Fact]
    public void VisualBasic_build_preserves_resource_lifetimes_and_baml_click_handlers()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = GetWxsgRepositoryRoot();
        var project = Path.Combine(root, "samples", "vb-classless-resources", "VbClasslessResources.vbproj");
        var restore = RunProcess(root, "dotnet", RestoreArguments(project));
        Assert.True(restore.ExitCode == 0, restore.Output);

        var workspace = CreateTemporaryDirectory("vb-baml");
        using var artifact = new SampleBuildArtifact(workspace, Path.Combine(workspace, "generated"));

        // Force a cold compiler invocation so a previous C# compile cannot mask missing VB analyzer dependencies.
        var build = RunProcess(root, "dotnet",
            BuildArguments(project, artifact.GeneratedDirectory) + " -p:WarningsAsErrors=BC42502");
        Assert.True(build.ExitCode == 0, build.Output);

        var generatedView = Assert.Single(
            Directory.GetFiles(artifact.GeneratedDirectory, "*Screens_ClickView.wpf.g.vb", SearchOption.AllDirectories));
        Assert.DoesNotContain("Sub InitializeComponent", File.ReadAllText(generatedView), StringComparison.OrdinalIgnoreCase);

        var run = RunProcess(root, "dotnet", $"run --project \"{project}\" -c Debug --no-build --no-restore");
        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("WXSG-SAMPLE-OK", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiBinding_ItemsSource_Sample_Builds_And_Uses_DependencyProperty_Binding()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/multibinding/MultiBindingSample.csproj",
            "wpf-sample-multibinding-itemsource");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("new global::System.Windows.Data.MultiBinding()", generatedCode, StringComparison.Ordinal);
        Assert.Matches(
            @"ProvideValue\(new __WxsgContentServiceProvider\([^,]+, global::System\.Windows\.Controls\.ItemsControl\.ItemsSourceProperty,",
            generatedCode);
        Assert.Contains(".SetValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty,", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".ItemsSource.Add(", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("IEnumerable.Add(", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void CompositeCollection_ItemsSource_Sample_Builds_And_Assigns_ItemsSource()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/compositecollection-itemsource/CompositeCollectionItemsSourceSample.csproj",
            "wpf-sample-compositecollection-itemsource");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("global::System.Windows.Data.CompositeCollection", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".ItemsSource.Add(", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("IEnumerable.Add(", generatedCode, StringComparison.Ordinal);
        Assert.Contains(".SetValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty,", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Geometry_TextNode_Sample_Builds_And_Uses_TypeConverter()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/geometry-textnode/GeometryTextNodeSample.csproj",
            "wpf-sample-geometry-textnode");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("typeof(global::System.Windows.Media.Geometry)", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Media.Geometry()", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiBinding_DependencyProperty_Sample_Builds_And_Uses_DependencyProperty_Binding()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/multibinding-properties/MultiBindingPropertySample.csproj",
            "wpf-sample-multibinding-properties");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("BindingOperations.SetBinding(", generatedCode, StringComparison.Ordinal);
        Assert.Contains("TextBlock.TextProperty", generatedCode, StringComparison.Ordinal);
        Assert.Contains("UIElement.VisibilityProperty", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".Visibility = __node", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".Text = __node", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void MergedDictionaries_Sample_Builds_Successfully()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/mergeddictionaries/MergedDictionariesSample.csproj",
            "wpf-sample-mergeddictionaries");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("MergedDictionaries.Add(", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void ResourceDictionary_XArray_Binding_Sample_Assigns_Keyed_Array_Resources()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/resourcearraybinding/ResourceArrayBindingSample.csproj",
            "wpf-sample-resource-array-binding");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("__root.Resources = __node0;", generatedCode, StringComparison.Ordinal);
        Assert.Contains("__node0Init?.BeginInit();", generatedCode, StringComparison.Ordinal);
        Assert.Contains("__node0Init?.EndInit();", generatedCode, StringComparison.Ordinal);
        Assert.Contains("__node0.Add(\"toolBoxItems\", __node1);", generatedCode, StringComparison.Ordinal);
        Assert.Matches(
            @"Source = __WXSG_ResolveStaticResource\(new object\[\] \{ [^}]+ \}, ""\{StaticResource toolBoxItems\}""\)",
            generatedCode);
        Assert.DoesNotContain(
            "__root.Resources.Add(\"System.Windows.ResourceDictionary\"",
            generatedCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Template_NameScope_Sample_Does_Not_Register_Template_Names_On_Root()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/templatenamescope/TemplateNameScopeSample.csproj",
            "wpf-sample-template-namescope");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.DoesNotContain("this.RegisterName(\"thumb\"", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(" this.thumb;", generatedCode, StringComparison.Ordinal);
        Assert.Contains("TargetName = \"thumb\"", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void XStatic_CustomNs_Sample_Builds_And_Emits_Valid_XStatic_Lowering()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/xstatic-customns/XStaticCustomNsSample.csproj",
            "wpf-sample-xstatic-customns");

        var generatedCode = artifact.ReadGeneratedCSharp();

        var hasDirectLowering = System.Text.RegularExpressions.Regex.IsMatch(
            generatedCode,
            @"\.Converter\s*=\s*[^;\r\n]*global::XStaticCustomNsSample\.Converters\.CollectionsToComposite\b");
        var hasRuntimeLowering = generatedCode.Contains(
            "__WXSG_ResolveXStatic(\"{x:Static clr-namespace:XStaticCustomNsSample:Converters.CollectionsToComposite}\")",
            StringComparison.Ordinal);

        Assert.True(
            hasDirectLowering || hasRuntimeLowering,
            "Expected either direct static member access or runtime x:Static resolution for CollectionsToComposite.");
    }

    [Fact]
    public void XStatic_ShortType_Sample_Builds_And_Does_Not_Use_NoAssembly_RuntimeResolver()
    {
        // Regression for issue #15: {x:Static local:FontHelper.DefaultFont} with a
        // clr-namespace: prefix that has no assembly= part must NOT be routed through
        // __WXSG_ResolveXStatic with a bare clr-namespace: token (no assembly=).
        // That path iterates AppDomain.GetAssemblies() + GetType(), which can throw
        // FileNotFoundException when an assembly in the process has missing dependencies.
        // The fix: lower to a direct member-access expression when the namespace is explicit.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/xstatic-shorttype/XStaticShortTypeSample.csproj",
            "wpf-sample-xstatic-shorttype");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Must reference FontHelper in some form (direct or assembly-qualified runtime call).
        Assert.Contains("FontHelper.DefaultFont", generatedCode, StringComparison.Ordinal);
        Assert.Contains("FontHelper.DefaultSize", generatedCode, StringComparison.Ordinal);

        // Must NOT use the bare (no assembly=) runtime resolver token for these members.
        Assert.DoesNotContain(
            "__WXSG_ResolveXStatic(\"{x:Static clr-namespace:XStaticShortTypeSample:FontHelper.",
            generatedCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ThemeXStaticRepro_Sample_Builds_And_RawDeferredXaml_Rewritten()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/theme-xstatic-repro/ThemeXStaticRepro.csproj",
            "wpf-sample-theme-xstatic-repro");

        var repositoryRoot = GetWxsgRepositoryRoot();
        var rawDeferredXaml = Path.Combine(
            repositoryRoot,
            "samples",
            "theme-xstatic-repro",
            "obj",
            "Debug",
            "net10.0-windows",
            "wxsg",
            "raw-deferred",
            "Themes",
            "Theme.Dark.xaml");

        Assert.True(File.Exists(rawDeferredXaml), $"Expected raw deferred XAML at '{rawDeferredXaml}'.");

        var content = File.ReadAllText(rawDeferredXaml);
        Assert.Contains("xmlns:wxsg_asm", content, StringComparison.Ordinal);
        Assert.Contains("{x:Static wxsg_asm0:ResourceKeys.TextBackgroundBrush}", content, StringComparison.Ordinal);
        Assert.DoesNotContain("{x:Static clr-namespace:ThemeXStaticRepro.Themes;assembly=ThemeXStaticRepro:", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorType_NamespaceCollision_Sample_Builds_And_Uses_Full_Type_Name()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/ancestor-type-namespacecollision/AncestorTypeNamespaceCollisionSample.csproj",
            "wpf-sample-ancestor-type-namespacecollision");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains(
            "typeof(global::AncestorTypeNamespaceCollisionSample.Mapping.Mapping)",
            generatedCode,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "typeof(global::System.Xml.Serialization.Mapping)",
            generatedCode,
            StringComparison.Ordinal);
    }

    [Fact]
    public void InlineTextContent_Sample_Builds_And_Adds_Run_Children_To_Inlines()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/inline-textcontent/InlineTextContentSample.csproj",
            "wpf-sample-inline-textcontent");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains(".Inlines.Add(__node", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".Inlines =", generatedCode, StringComparison.Ordinal);

        // Regression: multi-line XAML text content must be escaped in the generated string
        // literal. Previously AsStringLiteral() emitted raw newlines/tabs, causing CS1010
        // "Newline in constant" errors in the generated .g.cs file.
        Assert.Contains("\\n", generatedCode, StringComparison.Ordinal);
        Assert.Contains("\\t", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void ContentHiddenReadonly_Sample_Builds_And_Uses_SetValue_For_Content_Attach()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/content-hidden-readonly/ContentHiddenReadonlySample.csproj",
            "wpf-sample-content-hidden-readonly");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains(".SetValue(", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain(".Content =", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void EventSetter_Loaded_Sample_Does_Not_Use_TypeDescriptor_Converters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/eventsetter-loaded/EventSetterLoadedSample.csproj",
            "wpf-sample-eventsetter-loaded");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Generator should not rely on TypeDescriptor.ConvertFromInvariantString for RoutedEvent/Delegate
        Assert.DoesNotContain("TypeDescriptor.GetConverter(typeof(global::System.Windows.RoutedEvent)).ConvertFromInvariantString", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("TypeDescriptor.GetConverter(typeof(global::System.Delegate)).ConvertFromInvariantString", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void SimpleSampleCrashRepro_Runs_And_ReflectsCustomAttributeMetadata()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(
            repositoryRoot,
            "samples",
            "simple-sample-crash-repro",
            "SimpleSampleCrashRepro.csproj");

        var restoreOutput = RunProcess(repositoryRoot, "dotnet", RestoreArguments(projectPath));
        Assert.True(restoreOutput.ExitCode == 0, restoreOutput.Output);

        var runOutput = RunProcess(
            repositoryRoot,
            "dotnet",
            "run --project \"" + projectPath + "\" -c Debug --no-restore /nodeReuse:false --disable-build-servers");

        Assert.True(runOutput.ExitCode == 0, runOutput.Output);
        Assert.Contains("OK: ExtensionForAttribute Type and Type[] metadata is reflectable.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: SimpleSample-style classless designer resources loaded as BAML and merged into Application.Resources.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: x:Static Member=Fonts.SystemFontFamilies resolved for toolbar-style binding.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: Setter.Value StaticResource resolved for FocusVisualStyle.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: ElementName=root binding resolved through generated namescope.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: XamlDesigner-style AvalonDock outline pane resolved CurrentDocument.OutlineRoot.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: XamlDesigner-style outline tree theme template resolved.", runOutput.Output, StringComparison.Ordinal);
        Assert.Contains("OK: SimpleSample-style designer load and toolbox selection completed without crashing.", runOutput.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomAttributeFormatException", runOutput.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NullReferenceException", runOutput.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AttachedProperty_UnqualifiedAttribute_Resolves_As_AttachedProperty()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/AttachedPropertySample/AttachedPropertySample.csproj",
            "wpf-sample-attachedproperty");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains(".SetShowAlternation(", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void DynamicResource_Sample_Builds_And_Emits_DynamicResourceHandling()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/dynamicresource-sample/DynamicResourceSample.csproj",
            "wpf-sample-dynamicresource");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Generator should not rely on TypeDescriptor to parse Brush tokens like "{DynamicResource ...}"
        Assert.DoesNotContain("TypeDescriptor.GetConverter(typeof(global::System.Windows.Media.Brush)).ConvertFromInvariantString", generatedCode, StringComparison.Ordinal);

        // Expect the generator to either emit a DynamicResourceExtension or resolve via TryFindResource at runtime
        Assert.Contains("TryFindResource(", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void MainView_Sample_With_No_MainWindow_Builds_And_Does_Not_Reference_MainWindow()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/mainview-sample/MainViewSample.csproj",
            "wpf-sample-mainview");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Ensure generator does not emit a hard dependency on a MainWindow type
        Assert.DoesNotContain("typeof(MainWindow).Assembly", generatedCode, StringComparison.Ordinal);
        // Ensure startup window creation targets the MainView type (allow custom namespace in sample)
        Assert.True(
            generatedCode.Contains("MainViewSample.CustomStartup.MainView", StringComparison.Ordinal),
            "Generated code does not reference the expected MainView type.");
    }
    
    [Fact]
    public void OnStartup_Sample_Builds_With_WXSG()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/onstartup-sample/OnStartupSample.csproj",
            "wpf-sample-onstartup");

        var generatedCode = artifact.ReadGeneratedCSharp();
        Assert.NotEmpty(generatedCode);
    }

    [Fact]
    public void WindowWithCustomBase_Does_Not_Emit_DefaultStyleKey_Override()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var artifact = BuildSample(
            "samples/window-custom-base/WindowCustomBaseSample.csproj",
            "wpf-sample-window-custom-base");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Window subclasses with a custom base (e.g. FullScreenEnabledWindow) must NOT get
        // DefaultStyleKeyProperty.OverrideMetadata — that would point WPF to a type with no
        // theme style, leaving Template null and the window black.
        Assert.DoesNotContain("__WxsgOverrideDefaultStyleKey", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("DefaultStyleKeyProperty.OverrideMetadata", generatedCode, StringComparison.Ordinal);

        // Regression: x:Class = "..." (spaces around =) must be recognized as a classed page.
        // Previously Contains('x:Class=') missed this form, misclassifying SecondWindow.xaml as
        // classless and never generating its InitializeComponent (pattern: SharpDevelop WpfWorkbench.xaml).
        Assert.Contains("SecondWindow", generatedCode, StringComparison.Ordinal);
        Assert.Contains("partial class SecondWindow", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public void WpfEmitter_Treats_XNull_As_Clr_Null_For_BrushProperties()
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var generatorProject = Path.Combine(
            repositoryRoot,
            "src",
            "XamlToCSharpGenerator.WPF",
            "XamlToCSharpGenerator.WPF.csproj");

        var buildOutput = RunProcess(
            repositoryRoot,
            "dotnet",
            "build \"" + generatorProject + "\" -c Debug --no-restore --nologo -f netstandard2.0");
        Assert.True(buildOutput.ExitCode == 0, buildOutput.Output);

        var generatorAssemblyPath = Path.Combine(
            repositoryRoot,
            "src",
            "XamlToCSharpGenerator.WPF",
            "bin",
            "Debug",
            "netstandard2.0",
            "XamlToCSharpGenerator.WPF.dll");

        var generatorAssembly = LoadAssemblyWithoutLocking(generatorAssemblyPath);
        var utilitiesType = generatorAssembly.GetType(
            "XamlToCSharpGenerator.WPF.Emission.CodeGenUtilities",
            throwOnError: true);

        var method = utilitiesType!.GetMethod(
            "ConvertLiteralExpression",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);

        var converted = method!.Invoke(
            null,
            new object[] { "\"{x:Null}\"", "System.Windows.Media.Brush", null!, null!, true });

        Assert.Equal("null", converted);
    }

    [Fact]
    public void WpfEmitter_Uses_WpfDoubleParser_For_UnitSuffixed_Double_Literals()
    {
        var generatorAssembly = BuildAndLoadWpfEmitterAssembly();
        var utilitiesType = generatorAssembly.GetType(
            "XamlToCSharpGenerator.WPF.Emission.CodeGenUtilities",
            throwOnError: true);

        var method = utilitiesType!.GetMethod(
            "ConvertLiteralExpression",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);

        var converted = method!.Invoke(
            null,
            new object[] { "\"10pt\"", "System.Double", null!, null!, true }) as string;

        Assert.Equal("__WXSG_ParseWpfDouble(\"10pt\")", converted);
    }

    [Fact]
    public void WpfEmitter_Converts_Relative_ImageSource_To_Runtime_PackUri()
    {
        var generatorAssembly = BuildAndLoadWpfEmitterAssembly();
        var utilitiesType = generatorAssembly.GetType(
            "XamlToCSharpGenerator.WPF.Emission.CodeGenUtilities",
            throwOnError: true);

        var method = utilitiesType!.GetMethod(
            "ConvertLiteralExpression",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);

        var converted = method!.Invoke(
            null,
            new object[] { "\"../Resources/balken_links.gif\"", "System.Windows.Media.ImageSource", "this", null!, true }) as string;

        Assert.Equal(
            "__WXSG_LoadImageSource(this, \"resources/balken_links.gif\")",
            converted);
    }

    [Fact]
    public void WpfEmitter_Resolves_StaticResource_In_Binding_Source_Arguments()
    {
        var generatorAssembly = BuildAndLoadWpfEmitterAssembly();
        var graphEmitterType = generatorAssembly.GetType(
            "XamlToCSharpGenerator.WPF.Emission.GraphEmitter",
            throwOnError: true);

        var method = graphEmitterType!.GetMethod(
            "BuildBindingMarkupArgumentExpression",
            BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(method);

        var converted = method!.Invoke(
            CreateGraphEmitter(graphEmitterType),
            new object[] { "{StaticResource toolBoxItems}", "object", "owner" }) as string;

        Assert.Equal("__WXSG_ResolveStaticResource(new object[] { owner }, \"{StaticResource toolBoxItems}\")", converted);
    }

    [Fact]
    public void WpfEmitter_Resolves_XType_In_RelativeSource_AncestorType_Arguments()
    {
        var generatorAssembly = BuildAndLoadWpfEmitterAssembly();
        var graphEmitterType = generatorAssembly.GetType(
            "XamlToCSharpGenerator.WPF.Emission.GraphEmitter",
            throwOnError: true);

        var method = graphEmitterType!.GetMethod(
            "TryBuildRelativeSourceExpression",
            BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(method);

        var arguments = new object[]
        {
            "{RelativeSource FindAncestor, AncestorType={x:Type Button}, AncestorLevel=2}",
            string.Empty,
            Type.Missing,
            null,
            false
        };
        var success = (bool)method!.Invoke(CreateGraphEmitter(graphEmitterType), arguments)!;

        Assert.True(success);
        Assert.Equal(
            "new global::System.Windows.Data.RelativeSource(global::System.Windows.Data.RelativeSourceMode.FindAncestor, __WXSG_ResolveTypeToken(\"Button\"), 2)",
            arguments[1]);
    }

    // -------------------------------------------------------------------------
    // Regression: _wpftmp stub gap — WXSG + classless XAML referencing local types
    // -------------------------------------------------------------------------
    //
    // The sample includes Themes/Generic.xaml, a classless resource dictionary with
    // {x:Type local:MyControl}.  This is the same pattern as SharpDevelop's
    // ICSharpCode.AvalonEdit.AddIn/Themes/generic.xaml which uses
    // {x:Type local:SharpDevelopTextEditor}.
    //
    // MarkupCompilePass1 cannot resolve local types at Pass1 time, so it defers the
    // file to MarkupCompilePass2.  MarkupCompilePass2 calls
    // GenerateTemporaryTargetAssembly (_wpftmp): a temporary project compiled from
    // all user .cs sources WITHOUT Roslyn source generators.  Without WXSG output,
    // code-behind files fail:
    //   CS0115 — override with no base  (MyControl.xaml.cs — Scenario1)
    //   CS1061 — member not found       (possible depending on scenario ordering)
    //   CS0019 / CS1977 — dynamic event binding
    //
    // This is a KNOWN LIMITATION of WXSG.  The failure occurs on ALL target
    // frameworks; GenerateTemporaryTargetAssembly is present in modern .NET too.

    [Fact]
    public void WpfTmpStubIssue_Net10_Builds_Successfully()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (exitCode, output) = BuildSampleRaw(
            "samples/wpftmp-stub-issue/WpfTmpStubIssue.csproj",
            "net10.0-windows");

        Assert.Equal(0, exitCode);
        AssertRawDeferredXamlPreservesBareLocalClrNamespace("net10.0-windows");
    }

    [Fact]
    public void WpfTmpStubIssue_Net48_Builds_Successfully()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (exitCode, output) = BuildSampleRaw(
            "samples/wpftmp-stub-issue/WpfTmpStubIssue.csproj",
            "net48");

        Assert.Equal(0, exitCode);
        AssertRawDeferredXamlPreservesBareLocalClrNamespace("net48");
    }

    private static void AssertRawDeferredXamlPreservesBareLocalClrNamespace(string framework)
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var rawDeferredXaml = Path.Combine(
            repositoryRoot,
            "samples",
            "wpftmp-stub-issue",
            "obj",
            "Debug",
            framework,
            "wxsg",
            "raw-deferred",
            "Themes",
            "Generic.xaml");

        Assert.True(File.Exists(rawDeferredXaml), $"Expected raw deferred XAML at '{rawDeferredXaml}'.");

        var content = File.ReadAllText(rawDeferredXaml);
        Assert.Contains(
            "xmlns:local=\"clr-namespace:WpfTmpStubIssue.Scenario1_MissingBase\"",
            content,
            StringComparison.Ordinal);
        Assert.Contains(
            "xmlns:wxsg_asm",
            content,
            StringComparison.Ordinal);
        Assert.Contains(
            "{x:Static wxsg_asm0:ResourceKeys.AccentBrush}",
            content,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{x:Static clr-namespace:WpfTmpStubIssue.Scenario1_MissingBase;assembly=WpfTmpStubIssue:",
            content,
            StringComparison.Ordinal);

        var looseDictionary = Path.Combine(
            repositoryRoot,
            "samples",
            "wpftmp-stub-issue",
            "obj",
            "Debug",
            framework,
            "wxsg",
            "raw-deferred",
            "LooseDictionaries",
            "UnusedLocalXmlns.xaml");

        Assert.True(File.Exists(looseDictionary), $"Expected raw deferred XAML at '{looseDictionary}'.");

        var looseContent = File.ReadAllText(looseDictionary);
        Assert.Contains(
            "xmlns:local=\"clr-namespace:WpfTmpStubIssue.Scenario1_MissingBase\"",
            looseContent,
            StringComparison.Ordinal);
    }

    private static (int ExitCode, string Output) BuildSampleRaw(
        string relativeProjectPath,
        string framework)
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(repositoryRoot, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));

        RunProcess(repositoryRoot, "dotnet", RestoreArguments(projectPath));

        return RunProcess(
            repositoryRoot,
            "dotnet",
            new StringBuilder()
                .Append("build \"")
                .Append(projectPath)
                .Append("\" --no-restore -t:Rebuild --nologo -c Debug -m:1 /nodeReuse:false --disable-build-servers")
                .Append(" /p:BuildProjectReferences=false")
                .Append(" -f ")
                .Append(framework)
                .ToString());
    }

    // -------------------------------------------------------------------------
    // ClasslessOnlyLibrary — library-only project with no App.xaml and no
    // classed pages; verifies __WxsgThemeLoader is still generated.
    //
    // Regression: WXSG build targets gated classless page processing on
    // _WxsgHasClassedPages == 'true', so library-only projects (such as
    // SharpDevelop's AvalonEdit.AddIn) never got __WxsgThemeLoader, leaving
    // DefaultStyleKey-based controls with null Template at runtime.
    // -------------------------------------------------------------------------

    [Fact]
    public void ClasslessOnlyLibrary_Net10_Generates_WxsgThemeLoader()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var artifact = BuildSampleForFramework(
            "samples/classless-only-library/ClasslessOnlyLibrary.csproj",
            "net10.0-windows",
            "classless-only-library-net10");

        var generatedCode = artifact.ReadGeneratedCSharp();

        // Library-only project with only a classless Themes/Generic.xaml must
        // still get __WxsgThemeLoader generated so its styles merge into
        // Application.Resources at runtime.
        Assert.Contains("__WxsgThemeLoader", generatedCode, StringComparison.Ordinal);
        Assert.Contains("RegisterForAppResources", generatedCode, StringComparison.Ordinal);

        // The classless page path must appear so __WxsgThemeLoader knows what to load.
        Assert.Contains("Themes/Generic.xaml", generatedCode, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClasslessOnlyLibrary_Net48_Generates_WxsgThemeLoader()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var artifact = BuildSampleForFramework(
            "samples/classless-only-library/ClasslessOnlyLibrary.csproj",
            "net48",
            "classless-only-library-net48");

        var generatedCode = artifact.ReadGeneratedCSharp();

        Assert.Contains("__WxsgThemeLoader", generatedCode, StringComparison.Ordinal);
        Assert.Contains("RegisterForAppResources", generatedCode, StringComparison.Ordinal);
        Assert.Contains("Themes/Generic.xaml", generatedCode, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // PathStyleTrigger — covers lextudio/wxsg#12:
    //   1. <Style TargetType="Path"> must resolve to System.Windows.Shapes.Path,
    //      not System.IO.Path. The compile-time fast-path in CodeGenUtilities
    //      cannot see WPF assemblies inside the Roslyn host, so unqualified XAML
    //      type names must route through __WXSG_ResolveTypeToken at runtime.
    //   2. <DataTrigger Value="False"> against a bool source must compare correctly.
    // The sample is a runnable Exe whose self-check writes WXSG-SAMPLE-OK on
    // success; runtime exception means Style.set_TargetType failed (issue 1) or
    // the trigger did not fire (issue 2).
    // -------------------------------------------------------------------------

    [Fact]
    public void PathStyleTrigger_Sample_Runs_And_Resolves_Path_To_Shapes_Path()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(
            repositoryRoot,
            "samples",
            "path-style-trigger",
            "PathStyleTriggerSample.csproj");

        var restoreOutput = RunProcess(repositoryRoot, "dotnet", RestoreArguments(projectPath));
        Assert.True(restoreOutput.ExitCode == 0, restoreOutput.Output);

        var runOutput = RunProcess(
            repositoryRoot,
            "dotnet",
            "run --project \"" + projectPath + "\" -c Debug --no-restore /nodeReuse:false --disable-build-servers");

        Assert.Contains("WXSG-SAMPLE-OK", runOutput.Output, StringComparison.Ordinal);
        Assert.True(runOutput.ExitCode == 0, runOutput.Output);

        // Issue 1: must NOT misresolve "Path" to System.IO.Path in any generated source.
        Assert.DoesNotContain("typeof(global::System.IO.Path)", runOutput.Output, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // ClasslessLibraryChain — theme library referencing another WXSG-enabled
    // library; both assemblies generate __WxsgThemeLoader.
    //
    // Regression: __WxsgThemeLoader was declared 'public', causing CS0436 when
    // a second WXSG-enabled library referenced a first one (both in the same
    // compilation). Pattern: AvalonDock.Themes.VS2013 referencing AvalonDock.
    // Fix: __WxsgThemeLoader is now 'internal'.
    // -------------------------------------------------------------------------

    [Fact]
    public void ClasslessLibraryChain_BuildsWithoutCS0436()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var baseLibrary = BuildSampleForFramework(
            "samples/classless-only-library/ClasslessOnlyLibrary.csproj",
            "net10.0-windows",
            "classless-library-chain-base-net10");

        using var artifact = BuildSampleForFramework(
            "samples/classless-library-chain/ThemeOverlay/ThemeOverlay.csproj",
            "net10.0-windows",
            "classless-library-chain-net10");

        // Build succeeding without CS0436 is the regression check.
        // Additionally verify __WxsgThemeLoader is internal in the generated output.
        var generatedCode = artifact.ReadGeneratedCSharp();
        Assert.Contains("internal static class __WxsgThemeLoader", generatedCode, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // GeometryInClasslessXaml — abstract Geometry type (text-node value) inside
    // a classless ResourceDictionary; verifies build succeeds.
    //
    // SharpDevelop's QueryView.xaml used <Geometry x:Key="...">path data</Geometry>.
    // The abstract Geometry type requires a TypeConverter and cannot be new'd up.
    // WXSG must handle this in classless pages (deferred via raw XAML path) just
    // as it handles it in classed Window XAML (covered by geometry-textnode sample).
    // -------------------------------------------------------------------------

    [Fact]
    public void GeometryInClasslessXaml_Sample_Builds_Successfully()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var artifact = BuildSample(
            "samples/geometry-in-classless-xaml/GeometryInClasslessXamlSample.csproj",
            "wpf-sample-geometry-in-classless-xaml");

        // Build succeeding is sufficient: it validates that WXSG does not attempt
        // new Geometry() for abstract types in classless resource dictionaries.
        var generatedCode = artifact.ReadGeneratedCSharp();
        Assert.NotEmpty(generatedCode);
    }

    // -------------------------------------------------------------------------
    // VisualMarkupExtensionTemplate — covers lextudio/wxsg#14:
    //   A custom markup extension returning a Visual (TextBlock) used as
    //   Button.Content inside a ControlTemplate caused the generator to emit
    //   FrameworkElementFactory.SetValue(dp, ProvideValue()) which throws
    //   NotSupportedException because FEF.SetValue rejects Visual-derived values.
    //   Fix: in the FEF codegen path, pass the MarkupExtension instance itself
    //   (via __WXSG_CreateUnknownMarkupExtensionForFef) so WPF defers ProvideValue
    //   to template-instantiation time with the correct service context.
    // -------------------------------------------------------------------------

    [Fact]
    public void VisualMarkupExtensionTemplate_Sample_Runs_Without_FefSetValue_Exception()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(
            repositoryRoot,
            "samples",
            "visual-markup-extension-template",
            "VisualMarkupExtensionTemplateSample.csproj");

        var restoreOutput = RunProcess(repositoryRoot, "dotnet", RestoreArguments(projectPath));
        Assert.True(restoreOutput.ExitCode == 0, restoreOutput.Output);

        var runOutput = RunProcess(
            repositoryRoot,
            "dotnet",
            "run --project \"" + projectPath + "\" -c Debug --no-restore /nodeReuse:false --disable-build-servers");

        Assert.Contains("WXSG-SAMPLE-OK", runOutput.Output, StringComparison.Ordinal);
        Assert.True(runOutput.ExitCode == 0, runOutput.Output);

        var generated = Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", "Debug", DefaultSampleFramework, "generated");
        Assert.True(Directory.Exists(generated), $"Expected compiler-generated files under '{generated}'.");
        Assert.NotEmpty(Directory.EnumerateFiles(generated, "*.wpf.g.cs", SearchOption.AllDirectories));

        // Confirm the FEF path now uses the deferred helper, not the evaluating one.
        Assert.DoesNotContain("WXSG-SAMPLE-ERROR", runOutput.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void EarlyTargetsImport_ExcludesPreviousGeneratorOutputAfterUpgrade()
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var workspace = CreateTemporaryDirectory("sourcegen-output-upgrade");
        try
        {
            var project = Path.Combine(workspace, "Upgrade.csproj");
            var targets = Path.Combine(repositoryRoot, "src", "XamlToCSharpGenerator.Build.WPF",
                "buildTransitive", "XamlToCSharpGenerator.Build.WPF.targets");
            var importPath = System.Security.SecurityElement.Escape(targets);
            File.WriteAllText(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>{DefaultSampleFramework}</TargetFramework>
                    <TypedXamlEnabled>true</TypedXamlEnabled>
                    <TypedXamlEmitGeneratedFiles>true</TypedXamlEmitGeneratedFiles>
                  </PropertyGroup>
                  <Import Project="{importPath}" />
                </Project>
                """);
            var generated = Directory.CreateDirectory(Path.Combine(workspace, "generated"));
            File.WriteAllText(Path.Combine(generated.FullName, "Example.cs"), "");
            var arguments = $"msbuild \"{project}\" -nologo -getItem:Compile";
            var fresh = RunProcess(repositoryRoot, "dotnet", arguments);
            Assert.True(fresh.ExitCode == 0, fresh.Output);
            Assert.Contains("Example.cs", fresh.Output, StringComparison.Ordinal);

            var legacy = generated.CreateSubdirectory(Path.Combine("XamlToCSharpGenerator.Generator.WPF",
                "XamlToCSharpGenerator.Generator.WPF.WpfXamlSourceGenerator"));
            File.WriteAllText(Path.Combine(legacy.FullName, "Window.wpf.g.cs"), "");
            File.WriteAllText(Path.Combine(workspace, "Window.cs"), "");
            var upgraded = RunProcess(repositoryRoot, "dotnet", arguments);
            Assert.True(upgraded.ExitCode == 0, upgraded.Output);
            Assert.Contains("Window.cs", upgraded.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Window.wpf.g.cs", upgraded.Output, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(workspace);
        }
    }

    private static SampleBuildArtifact BuildSampleForFramework(
        string relativeProjectPath,
        string framework,
        string scenario)
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(repositoryRoot, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));
        var workspaceDirectory = CreateTemporaryDirectory(scenario);
        var generatedDirectory = Path.Combine(workspaceDirectory, "generated");

        try
        {
            Directory.CreateDirectory(generatedDirectory);

            var restoreOutput = RunProcess(
                repositoryRoot,
                "dotnet",
                RestoreArguments(projectPath));
            Assert.True(restoreOutput.ExitCode == 0, restoreOutput.Output);

            var buildArgs = new StringBuilder()
                .Append("build \"")
                .Append(projectPath)
                .Append("\" --no-restore -t:Rebuild --nologo -c Debug -m:1 /nodeReuse:false --disable-build-servers")
                .Append(" /p:BuildProjectReferences=false")
                .Append(" -f ")
                .Append(framework)
                .Append(BuildPropertyArguments(generatedDirectory))
                .ToString();

            var buildOutput = RunProcess(repositoryRoot, "dotnet", buildArgs);

            Assert.True(buildOutput.ExitCode == 0, buildOutput.Output);
            return new SampleBuildArtifact(workspaceDirectory, generatedDirectory);
        }
        catch
        {
            TryDeleteDirectory(workspaceDirectory);
            throw;
        }
    }

    private static object CreateGraphEmitter(Type graphEmitterType)
    {
        var constructor = graphEmitterType.GetConstructors().Single();
        var viewModelConstructor = constructor.GetParameters()[0].ParameterType.GetConstructors().Single();
        var arguments = viewModelConstructor.GetParameters().Select(parameter =>
        {
            var type = parameter.ParameterType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>))
            {
                return type.GetField("Empty", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
            }

            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }).ToArray();
        var viewModel = viewModelConstructor.Invoke(arguments);
        return constructor.Invoke(new object[] { viewModel, new StringBuilder(), string.Empty });
    }

    private static Assembly BuildAndLoadWpfEmitterAssembly()
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var generatorProject = Path.Combine(
            repositoryRoot,
            "src",
            "XamlToCSharpGenerator.WPF",
            "XamlToCSharpGenerator.WPF.csproj");

        var buildOutput = RunProcess(
            repositoryRoot,
            "dotnet",
            "build \"" + generatorProject + "\" -c Debug --no-restore --nologo -f netstandard2.0");
        Assert.True(buildOutput.ExitCode == 0, buildOutput.Output);

        var generatorAssemblyPath = Path.Combine(
            repositoryRoot,
            "src",
            "XamlToCSharpGenerator.WPF",
            "bin",
            "Debug",
            "netstandard2.0",
            "XamlToCSharpGenerator.WPF.dll");

        return LoadAssemblyWithoutLocking(generatorAssemblyPath);
    }

    private static Assembly LoadAssemblyWithoutLocking(string assemblyPath)
    {
        var loadContext = new ByteArrayAssemblyLoadContext(Path.GetDirectoryName(assemblyPath)!);
        return loadContext.LoadFromAssemblyPathWithoutLocking(assemblyPath);
    }

    private static SampleBuildArtifact BuildSample(string relativeProjectPath, string scenario)
    {
        var repositoryRoot = GetWxsgRepositoryRoot();
        var projectPath = Path.Combine(repositoryRoot, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));
        var workspaceDirectory = CreateTemporaryDirectory(scenario);
        var generatedDirectory = Path.Combine(workspaceDirectory, "generated");

        try
        {
            Directory.CreateDirectory(generatedDirectory);

            var restoreOutput = RunProcess(
                repositoryRoot,
                "dotnet",
                RestoreArguments(projectPath));
            Assert.True(restoreOutput.ExitCode == 0, restoreOutput.Output);

            var buildOutput = RunProcess(
                repositoryRoot,
                "dotnet",
                BuildArguments(projectPath, generatedDirectory));

            Assert.True(buildOutput.ExitCode == 0, buildOutput.Output);
            return new SampleBuildArtifact(workspaceDirectory, generatedDirectory);
        }
        catch
        {
            TryDeleteDirectory(workspaceDirectory);
            throw;
        }
    }

    private static string BuildArguments(string projectPath, string generatedDirectory)
    {
        return new StringBuilder()
            .Append("build \"")
            .Append(projectPath)
            .Append("\" --no-restore -t:Rebuild --nologo -c Debug -m:1 /nodeReuse:false --disable-build-servers")
            .Append(" /p:BuildProjectReferences=false")
            .Append(" -f ")
            .Append(DefaultSampleFramework)
            .Append(BuildPropertyArguments(generatedDirectory))
            .ToString();
    }

    private static string RestoreArguments(string projectPath)
    {
        return new StringBuilder()
            .Append("restore \"")
            .Append(projectPath)
            .Append("\" --nologo -m:1 /nodeReuse:false --disable-build-servers")
            .ToString();
    }

    private static string BuildPropertyArguments(string generatedDirectory)
    {
        return new StringBuilder()
            .Append(" -p:EmitCompilerGeneratedFiles=true")
            .Append(" -p:CompilerGeneratedFilesOutputPath=\"")
            .Append(NormalizeForMsBuild(generatedDirectory))
            .Append('"')
            .ToString();
    }

    private static (int ExitCode, string Output) RunProcess(string workingDirectory, string fileName, string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);

        var stdoutTask = process!.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)TimeSpan.FromMinutes(5).TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            catch
            {
            }
        }

        System.Threading.Tasks.Task.WaitAll(stdoutTask, stderrTask);

        var outputBuilder = new StringBuilder();
        outputBuilder.Append(stdoutTask.Result);
        outputBuilder.Append(stderrTask.Result);
        return (process.ExitCode, outputBuilder.ToString());
    }

    private static string GetWxsgRepositoryRoot()
    {
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    }

    private static string NormalizeForMsBuild(string path)
    {
        return path.Replace('\\', '/');
    }

    private static string CreateTemporaryDirectory(string scenario)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "wxsg-tests",
            scenario,
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDeleteDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for test workspaces.
        }
    }

    private sealed class SampleBuildArtifact : IDisposable
    {
        public SampleBuildArtifact(string workspaceDirectory, string generatedDirectory)
        {
            WorkspaceDirectory = workspaceDirectory;
            GeneratedDirectory = generatedDirectory;
        }

        public string WorkspaceDirectory { get; }

        public string GeneratedDirectory { get; }

        public string ReadGeneratedCSharp()
        {
            var generatedFiles = Directory.GetFiles(GeneratedDirectory, "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(generatedFiles);

            var builder = new StringBuilder();
            foreach (var file in generatedFiles.OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
            {
                builder.AppendLine(File.ReadAllText(file));
            }

            return builder.ToString();
        }

        public void Dispose()
        {
            TryDeleteDirectory(WorkspaceDirectory);
        }
    }

    private sealed class ByteArrayAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly string _assemblyDirectory;

        public ByteArrayAssemblyLoadContext(string assemblyDirectory)
            : base(isCollectible: false) // Reflection can resolve sibling assemblies for the lifetime of the test process.
        {
            _assemblyDirectory = assemblyDirectory;
        }

        public Assembly LoadFromAssemblyPathWithoutLocking(string assemblyPath)
        {
            using var stream = OpenReadWithoutLocking(assemblyPath);
            return LoadFromStream(stream);
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            var candidate = Path.Combine(_assemblyDirectory, assemblyName.Name + ".dll");
            if (!File.Exists(candidate))
            {
                return null;
            }

            using var stream = OpenReadWithoutLocking(candidate);
            return LoadFromStream(stream);
        }

        private static MemoryStream OpenReadWithoutLocking(string assemblyPath)
        {
            return new MemoryStream(File.ReadAllBytes(assemblyPath), writable: false);
        }
    }
}
