using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class NativeImportTests
{
    [Theory]
    [InlineData("SourceGen", "CSharp", "TX0317")]
    [InlineData("Unknown", "CSharp", "TX0304")]
    [InlineData("Native", "VB", "TX0318")]
    [InlineData("SourceGen", "VisualBasic", "TX0318")]
    public async Task RejectsUnsupportedSettingsBeforeCompilation(string backend, string language, string diagnostic)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml settings ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, backend, language);
            var result = await BuildTaskTestHost.Run(project, "PrepareForBuild");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("error " + diagnostic, result.Text, StringComparison.Ordinal);

            // Editor queries can request the selection target without running PrepareForBuild.
            WriteProject(project, backend, language,
                new XElement("DesignTimeBuild", true), new XElement("SkipCompilerExecution", true));
            var design = await BuildTaskTestHost.Run(project, "_WxsgSelectNativeDesignTimeXaml");
            Assert.NotEqual(0, design.ExitCode);
            Assert.Contains("error " + diagnostic, design.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompilerSettingsApplyWithOrWithoutLegacyNames(bool legacy)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml names ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, legacy ? "Native" : null, "CSharp",
                new XElement(legacy ? "TypedXamlNativeTimeoutSeconds" : "TypedXamlCompilerTimeoutSeconds", 41),
                new XElement(legacy ? "TypedXamlNativeMappingTimeoutSeconds" : "TypedXamlMappingTimeoutSeconds", 7),
                new XElement(legacy ? "TypedXamlNativeReuseCompilerProcess" : "TypedXamlReuseCompilerProcess", true),
                new XElement(legacy ? "TypedXamlNativeReadyToRun" : "TypedXamlReadyToRun", false),
                new XElement(legacy ? "TypedXamlNativeSkipPeerAssemblies" : "TypedXamlSkipGenerators", "A.dll,B.dll"));
            var result = await BuildTaskTestHost.Run(project, "InspectSettings");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Options: 41|7|true|false|A.dll,B.dll", result.Text, StringComparison.Ordinal);
            Assert.Equal(legacy, result.Text.Contains("Replace TypedXamlNativeTimeoutSeconds with TypedXamlCompilerTimeoutSeconds.", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("TypedXamlNativeTimeoutSeconds", "TypedXamlCompilerTimeoutSeconds", "11", "12")]
    [InlineData("TypedXamlNativeMappingTimeoutSeconds", "TypedXamlMappingTimeoutSeconds", "5", "10")]
    [InlineData("TypedXamlNativeReuseCompilerProcess", "TypedXamlReuseCompilerProcess", "false", "true")]
    [InlineData("TypedXamlNativeReadyToRun", "TypedXamlReadyToRun", "true", "false")]
    [InlineData("TypedXamlNativeSkipPeerAssemblies", "TypedXamlSkipGenerators", "*", "A.dll")]
    public async Task ConflictingCompilerSettingsNameBothProperties(string previous, string current, string first, string second)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml conflicting settings ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, null, "CSharp", new XElement(previous, first), new XElement(current, second));
            var result = await BuildTaskTestHost.Run(project, "PrepareForBuild");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains($"error TX0302: Conflicting settings: {previous} and {current}.", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task LateLegacySettingsCanAgreeWithCurrentSettings()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml late settings ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, null, "CSharp", new XElement("TypedXamlCompilerTimeoutSeconds", 41));
            File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.targets"), """
                <Project>
                  <PropertyGroup>
                    <TypedXamlNativeTimeoutSeconds>41</TypedXamlNativeTimeoutSeconds>
                    <TypedXamlNativeSkipPeerAssemblies>*</TypedXamlNativeSkipPeerAssemblies>
                  </PropertyGroup>
                </Project>
                """);
            var result = await BuildTaskTestHost.Run(project, "InspectSettings");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Options: 41|30|false|true|*", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task EarlyTargetsImportExcludesStaleGeneratedCodeOnlyAfterUpgrade()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml upgrade ");
        try
        {
            var project = Path.Combine(directory.FullName, "Early.csproj");
            WriteProject(project, "Native", "CSharp");
            var generated = directory.CreateSubdirectory("generated");
            File.WriteAllText(Path.Combine(generated.FullName, "Example.cs"), "");
            var fresh = await BuildTaskTestHost.Run(project, "ListSources");
            Assert.Equal(0, fresh.ExitCode);
            Assert.Contains("Example.cs", fresh.Text, StringComparison.Ordinal);

            var previous = generated.CreateSubdirectory(Path.Combine("TypedXaml.Wpf.Generator",
                "TypedXaml.Wpf.Generator.WpfXamlSourceGenerator"));
            File.WriteAllText(Path.Combine(previous.FullName, "Window.wpf.g.cs"), "");
            File.WriteAllText(Path.Combine(directory.FullName, "Window.cs"), "");
            var upgraded = await BuildTaskTestHost.Run(project, "ListSources");
            Assert.Equal(0, upgraded.ExitCode);
            Assert.Contains("Window.cs", upgraded.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Window.wpf.g.cs", upgraded.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(true, "false", false)]
    [InlineData(false, "true", false)]
    [InlineData(true, "true", true)]
    public async Task WorkerTextBatchingRequiresExplicitDirectOptIn(bool direct, string batch, bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml worker text ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", direct),
                batch is null ? null : new XElement("TypedXamlBatchWorkerText", batch),
                new XElement("DefineConstants", "APP_FEATURE"));
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("APP_FEATURE", result.Text, StringComparison.Ordinal);
            Assert.Equal(enabled, result.Text.Contains("TYPEDXAML_WPF_BATCH_WORKER_TEXT", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkerTextBatchingRespectsLateOverrides(bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml late worker text ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", true),
                new XElement("TypedXamlBatchWorkerText", !enabled));
            File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.targets"),
                $"<Project><PropertyGroup><TypedXamlBatchWorkerText>{enabled}</TypedXamlBatchWorkerText></PropertyGroup></Project>");
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(enabled, result.Text.Contains("TYPEDXAML_WPF_BATCH_WORKER_TEXT", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(true, "false", false)]
    [InlineData(false, "true", false)]
    [InlineData(true, "true", true)]
    public async Task SharedDispatcherQueueRequiresExplicitDirectOptIn(bool direct, string queue, bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml shared queue ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", direct),
                queue is null ? null : new XElement("TypedXamlSharedDispatcherQueue", queue),
                new XElement("DefineConstants", "APP_FEATURE"));
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("APP_FEATURE", result.Text, StringComparison.Ordinal);
            Assert.Equal(enabled, result.Text.Contains("TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE", StringComparison.Ordinal));
            // The same code-behind must compile in both modes of dotnet typed-xaml verify.
            Assert.Equal(queue == "true", result.Text.Contains("TYPEDXAML_WPF_BINDING_BATCH_API", StringComparison.Ordinal));
            Assert.Equal(queue == "true", result.Text.Contains("TypedXaml.Wpf.BindingBatch.cs", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(true, "false", false)]
    [InlineData(false, "true", false)]
    [InlineData(true, "true", true)]
    public async Task DirectRenderingRequiresExplicitDirectAndCellOptIn(bool direct, string render, bool expected)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml render cells ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", direct),
                render is null ? null : new XElement("TypedXamlDirectRenderCells", render),
                new XElement("DefineConstants", "APP_FEATURE"));
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.Equal(expected, result.Text.Contains("TYPEDXAML_WPF_DIRECT_RENDER_CELLS", StringComparison.Ordinal));
            Assert.Contains("APP_FEATURE", result.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("TypedXaml.Wpf.BindingBatch.cs", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task DirectRenderingRespectsLateOverridesAndCommandLineDisable()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml late render cells ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp", new XElement("TypedXamlDirectBindings", true),
                new XElement("TypedXamlDirectRenderCells", false));
            File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.targets"),
                "<Project><PropertyGroup><TypedXamlDirectRenderCells>true</TypedXamlDirectRenderCells></PropertyGroup></Project>");
            var enabled = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.True(enabled.ExitCode == 0, enabled.Text);
            Assert.Contains("TYPEDXAML_WPF_DIRECT_RENDER_CELLS", enabled.Text, StringComparison.Ordinal);
            var disabled = await BuildTaskTestHost.Run(project, "InspectDefines", "-p:TypedXamlDirectRenderCells=false");
            Assert.True(disabled.ExitCode == 0, disabled.Text);
            Assert.DoesNotContain("TYPEDXAML_WPF_DIRECT_RENDER_CELLS", disabled.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, null, false, "APP_FEATURE", false)]
    [InlineData(false, "true", false, "APP_FEATURE", false)]
    [InlineData(true, "false", false, "APP_FEATURE", false)]
    [InlineData(true, "true", false, "APP_FEATURE", true)]
    [InlineData(true, "true", true, "APP_FEATURE", false)]
    [InlineData(true, "true", false, "APP_FEATURE;DEBUG;TYPED_XAML_EXPRESSION_HOT_RELOAD", false)]
    public async Task ActiveBranchesRequiresDirectOptInAndIsDisabledDuringHotReload(
        bool direct, string active, bool hotReload, string symbols, bool expected)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml active branches ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", direct),
                active is null ? null : new XElement("TypedXamlActiveBranches", active),
                new XElement("TypedXamlHotReload", hotReload),
                new XElement("DefineConstants", symbols));
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.Contains("APP_FEATURE", result.Text, StringComparison.Ordinal);
            Assert.Equal(expected, result.Text.Contains("TYPEDXAML_WPF_ACTIVE_BRANCHES", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ActiveBranchesRespectsLateOverridesAndPreservesCommandLineConstants()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml late branches ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp", new XElement("TypedXamlDirectBindings", true),
                new XElement("TypedXamlActiveBranches", false));
            File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.targets"),
                "<Project><PropertyGroup><TypedXamlActiveBranches>true</TypedXamlActiveBranches></PropertyGroup></Project>");
            var enabled = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.True(enabled.ExitCode == 0, enabled.Text);
            Assert.Contains("TYPEDXAML_WPF_ACTIVE_BRANCHES", enabled.Text, StringComparison.Ordinal);
            var disabled = await BuildTaskTestHost.Run(project, "InspectDefines", "-p:TypedXamlActiveBranches=false");
            Assert.True(disabled.ExitCode == 0, disabled.Text);
            Assert.DoesNotContain("TYPEDXAML_WPF_ACTIVE_BRANCHES", disabled.Text, StringComparison.Ordinal);
            var custom = await BuildTaskTestHost.Run(project, "InspectDefines", "-p:DefineConstants=USER_FEATURE");
            Assert.True(custom.ExitCode == 0, custom.Text);
            Assert.Contains("USER_FEATURE", custom.Text, StringComparison.Ordinal);
            Assert.Contains("TYPEDXAML_WPF_ACTIVE_BRANCHES", custom.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedDispatcherQueueRespectsLateOverrides(bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml late shared queue ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", true),
                new XElement("TypedXamlSharedDispatcherQueue", !enabled));
            File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.targets"),
                $"<Project><PropertyGroup><TypedXamlSharedDispatcherQueue>{enabled}</TypedXamlSharedDispatcherQueue></PropertyGroup></Project>");
            var result = await BuildTaskTestHost.Run(project, "InspectDefines");
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(enabled, result.Text.Contains("TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE", StringComparison.Ordinal));
            Assert.Equal(enabled, result.Text.Contains("TypedXaml.Wpf.BindingBatch.cs", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedDispatcherQueueCommandLineToggleOverridesProjectSetting(bool enabled)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml cli shared queue ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", true),
                new XElement("TypedXamlSharedDispatcherQueue", !enabled),
                new XElement("DefineConstants", "APP_FEATURE"));
            var result = await BuildTaskTestHost.Run(project, "InspectDefines",
                $"-p:TypedXamlSharedDispatcherQueue={enabled.ToString().ToLowerInvariant()}");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("APP_FEATURE", result.Text, StringComparison.Ordinal);
            Assert.Equal(enabled, result.Text.Contains("TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE", StringComparison.Ordinal));
            Assert.Equal(enabled, result.Text.Contains("TypedXaml.Wpf.BindingBatch.cs", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, "true", "false")]
    [InlineData(true, "", "true")]
    public async Task EjectTargetsDisablesHotReloadForEjectAndPreservesItForExpand(bool expand, string expectedStockEjection, string expectedHotReload)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml eject targets ");
        try
        {
            var project = Path.Combine(directory.FullName, "App.csproj");
            var ejectTargets = Path.Combine(AppContext.BaseDirectory, "targets", "Eject.targets");
            new XElement("Project",
                new XElement("PropertyGroup",
                    new XElement("UseWPF", true),
                    new XElement("TypedXamlEnabled", true),
                    new XElement("TypedXamlHotReload", true)),
                new XElement("Import", new XAttribute("Project", ejectTargets)),
                new XElement("Target", new XAttribute("Name", "InspectEject"),
                    new XElement("Message", new XAttribute("Importance", "high"),
                        new XAttribute("Text", "Eject=$(TypedXamlStockEjection)|HotReload=$(TypedXamlHotReload)"))))
                .Save(project);

            var args = expand
                ? new[] { $"-p:TypedXamlEjectProject={project}", "-p:_TypedXamlExpand=true" }
                : new[] { $"-p:TypedXamlEjectProject={project}" };
            var result = await BuildTaskTestHost.Run(project, "InspectEject", args);
            Assert.True(result.ExitCode == 0, result.Text);
            Assert.Contains($"Eject={expectedStockEjection}|HotReload={expectedHotReload}", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ReservedScenarioSymbolReportsBuildDiagnosticWithoutHost()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml verify define ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("DefineConstants", "DEBUG;TYPEDXAML_WPF_VERIFY;OTHER"));
            var result = await BuildTaskTestHost.Run(project, "PrepareForBuild");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("error TX0304", result.Text, StringComparison.Ordinal);
            Assert.Contains("TYPEDXAML_WPF_VERIFY", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentCannotSilentlyCompileMarkupOnlyBindings(bool direct)
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml markup define ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp",
                new XElement("TypedXamlDirectBindings", direct),
                new XElement("DefineConstants", "USER;__TYPEDXAML_WPF_MARKUP_PASS2;OTHER"));
            var result = await BuildTaskTestHost.Run(project, "_TypedXamlCheckMarkupSymbol");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("error TX0304", result.Text, StringComparison.Ordinal);
            Assert.Contains("__TYPEDXAML_WPF_MARKUP_PASS2", result.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Compiler_response_files_keep_user_defines_but_cannot_remove_runtime_bindings()
    {
        var directory = Directory.CreateTempSubdirectory("typed xaml compiler response ");
        try
        {
            var project = Path.Combine(directory.FullName, "Settings.csproj");
            WriteProject(project, "Native", "CSharp", new XElement("CompilerResponseFile", "flags.rsp"),
                new XElement("_WxsgPackagedTaskAssembly", Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Build.Tasks.dll")));
            File.WriteAllText(Path.Combine(directory.FullName, "Model.cs"), "#if !USER\n#error Missing user symbol\n#endif\nclass Model {}");
            File.WriteAllText(Path.Combine(directory.FullName, "flags.rsp"), "/define:USER\n@nested.rsp");
            var nested = Path.Combine(directory.FullName, "nested.rsp");
            File.WriteAllText(nested, "/define:EXTRA");
            var valid = await BuildTaskTestHost.Run(project, "Build", "-restore", "-p:RestoreSources=.",
                "-p:NuGetAudit=false", "-p:UseSharedCompilation=false");
            Assert.True(valid.ExitCode == 0, valid.Text);

            File.WriteAllText(nested, "/define:__TYPEDXAML_WPF_MARKUP_PASS2");
            var invalid = await BuildTaskTestHost.Run(project, "Rebuild", "-p:UseSharedCompilation=false");
            Assert.NotEqual(0, invalid.ExitCode);
            Assert.Contains("TX0304 Remove __TYPEDXAML_WPF_MARKUP_PASS2", invalid.Text, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void WriteProject(string project, string backend, string language, params XElement[] settings)
    {
        var targets = Path.Combine(AppContext.BaseDirectory, "targets", "TypedXaml.Wpf.Build.targets");
        new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework", "net10.0-windows"),
                new XElement("TypedXamlEnabled", true),
                backend is null ? null : new XElement("TypedXamlBackend", backend),
                new XElement("TypedXamlTargetLanguage", language),
                new XElement("TypedXamlEmitGeneratedFiles", true), settings),
            new XElement("Import", new XAttribute("Project", targets)),
            new XElement("Target", new XAttribute("Name", "InspectSettings"), new XAttribute("DependsOnTargets", "PrepareForBuild"),
                new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text",
                    "Options: $(TypedXamlCompilerTimeoutSeconds)|$(TypedXamlMappingTimeoutSeconds)|$(TypedXamlReuseCompilerProcess)|$(TypedXamlReadyToRun)|$(TypedXamlSkipGenerators)"))),
            new XElement("Target", new XAttribute("Name", "InspectDefines"), new XAttribute("DependsOnTargets", "PrepareForBuild"),
                new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text", "$(DefineConstants) | @(Compile)"))),
            new XElement("Target", new XAttribute("Name", "ListSources"),
                new XElement("Message", new XAttribute("Importance", "high"), new XAttribute("Text", "Sources: @(Compile)"))))
            .Save(project);
    }
}
