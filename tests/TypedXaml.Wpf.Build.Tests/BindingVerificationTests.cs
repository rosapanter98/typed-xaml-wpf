#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Tool;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class BindingVerificationTests
{
    private const string Scenario = "Checkout.Checks.Run";
    private const string Nonce = "59183175b18b431596fe83200b6aa538";
    private static readonly string Digest = new('E', 64);

    private static JsonObject Result(bool direct) => new()
    {
        ["schemaVersion"] = 1, ["nonce"] = Nonce, ["scenario"] = Scenario,
        ["wpfSites"] = direct ? 0 : 1, ["directSites"] = direct ? 2 : 0, ["exercisedSites"] = direct ? 1 : 0,
        ["truncated"] = false, ["error"] = null,
        ["checks"] = new JsonArray(
            new JsonObject { ["name"] = "selection", ["kind"] = "true", ["passed"] = true, ["digest"] = Digest },
            new JsonObject { ["name"] = "display", ["kind"] = "observe", ["passed"] = true, ["digest"] = Digest })
    };

    private static string Compare(Action<JsonObject, JsonObject> change, int expected, bool json = true, int exit = 0)
    {
        var left = Result(false);
        var right = Result(true);
        change(left, right);
        var results = new VerifyResults(Scenario, Nonce);
        using var baseline = new MemoryStream(Encoding.UTF8.GetBytes(left.ToJsonString()));
        using var direct = new MemoryStream(Encoding.UTF8.GetBytes(right.ToJsonString()));
        results.Record("baseline", baseline, 0);
        results.Record("direct", direct, exit);
        using var writer = new StringWriter();
        Assert.Equal(expected, results.Write(writer, json));
        var text = writer.ToString();
        Assert.DoesNotContain(Nonce, text);
        Assert.DoesNotContain(Digest, text);
        Assert.DoesNotContain("DO-NOT-ECHO", text);
        if (json)
        {
            using var report = JsonDocument.Parse(text);
            Assert.Equal(expected == 0, report.RootElement.GetProperty("passed").GetBoolean());
        }
        return text;
    }

    [Fact]
    public void Matching_assertions_and_observations_report_only_counts()
    {
        var output = Compare((_, _) => { }, 0);
        Assert.DoesNotContain("selection", output);
        Assert.Contains("\"assertions\":1", output);
        Assert.Contains("\"exercisedSites\":1", output);
        Assert.Contains("\"failures\":[]", output);
    }

    [Fact]
    public void Suites_keep_their_results_separate_and_export_only_coverage_and_failure_context()
    {
        var first = new VerifyResults(Scenario, Nonce);
        var next = new VerifyResults("Checkout.Checks.Next", "another-private-nonce");
        first.Fail("direct", "timeout");
        foreach (var mode in new[] { "baseline", "direct" })
        {
            var result = Result(mode == "direct");
            result["scenario"] = next.Scenario;
            result["nonce"] = next.Nonce;
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(result.ToJsonString()));
            Assert.True(next.Record(mode, input, 0));
        }
        int exported = 0;
        Assert.Throws<InvalidDataException>(() => next.AttachCapture("baseline", "partial.json", 1, [], true, () => exported++));
        next.AttachCapture("baseline", "002-baseline.json", 1, [], false, () => exported++);
        Assert.Throws<InvalidDataException>(() => next.AttachCapture("direct", "bad.json", 0, [], false, () => exported++));
        next.AttachCapture("direct", "002-direct.json", 0, [
            new("Card.xaml", 3, 12, "TextBlock.Text", 4, 1, null, null, null, null),
            new("Card.xaml", 6, 14, "TextBlock.Text", 0, 0, null, null, null, null)
        ], false, () => exported++);
        Assert.Equal(2, exported);
        using var output = new StringWriter();
        Assert.Equal(1, VerifyResults.WriteSuite(output, true, [first, next], true));
        var text = output.ToString();
        Assert.DoesNotContain(Nonce, text);
        Assert.DoesNotContain(next.Nonce, text);
        Assert.DoesNotContain(Digest, text);
        Assert.DoesNotContain("selection", text);
        using var json = JsonDocument.Parse(text);
        var rows = json.RootElement.GetProperty("scenarios");
        Assert.False(rows[0].GetProperty("passed").GetBoolean());
        Assert.True(rows[1].GetProperty("passed").GetBoolean());
        Assert.Equal("002-direct.json", rows[1].GetProperty("captures").GetProperty("direct").GetString());
        var sites = rows[1].GetProperty("sites");
        Assert.Equal("measured", sites[0].GetProperty("status").GetString());
        Assert.Equal(1, sites[0].GetProperty("failures").GetInt32());
        Assert.Equal("untouched", sites[1].GetProperty("status").GetString());
    }

    [Fact]
    public void A_failed_export_never_advertises_a_capture_it_did_not_write()
    {
        var result = new VerifyResults(Scenario, Nonce);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Result(false).ToJsonString()));
        Assert.True(result.Record("baseline", input, 0));
        Assert.Throws<IOException>(() => result.AttachCapture("baseline", "occupied.json", 1, [], false,
            () => throw new IOException("DO-NOT-ECHO")));
        result.Fail("baseline", "capture-io-failed");
        using var output = new StringWriter();
        Assert.Equal(1, VerifyResults.WriteSuite(output, true, [result], true));
        var report = output.ToString();
        Assert.Contains("capture-io-failed", report);
        Assert.DoesNotContain("occupied.json", report);
        Assert.DoesNotContain("DO-NOT-ECHO", report);
    }

    [Fact]
    public async Task Duplicate_scenarios_and_unsafe_or_used_capture_directories_fail_before_build()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("verify suite ");
        try
        {
            var app = root.CreateSubdirectory("app");
            var scratch = root.CreateSubdirectory("scratch");
            var project = Path.Combine(app.FullName, "App.csproj");
            File.WriteAllText(project, "invalid");
            File.WriteAllText(Path.Combine(root.FullName, "result.txt"), "existing");
            foreach (var extra in new[]
            {
                new[] { "--scenario", "global::" + Scenario },
                new[] { "--capture", scratch.FullName },
                new[] { "--capture", Path.Combine(app.FullName, "profile") },
                new[] { "--capture", Path.Combine(root.FullName, "result.txt", "profile") },
                new[] { "--capture", "one", "--capture", "two" }
            })
            {
                var result = await ToolProcess.RunToolAsync(["verify", project, "--scenario", Scenario,
                    "--scratch", scratch.FullName, "--json", .. extra]);
                Assert.Equal(2, result.ExitCode);
                Assert.Contains("invalid-", result.Stdout);
                Assert.Empty(result.Stderr);
            }
            Assert.Empty(scratch.EnumerateFileSystemInfos());
            Assert.Single(app.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("verify", "conditional")]
    [InlineData("watch", "conditional")]
    [InlineData("verify", "stale")]
    [InlineData("watch", "stale")]
    [InlineData("verify", "local-lock-override")]
    [InlineData("verify", "missing")]
    [InlineData("watch", "missing")]
    public async Task Debug_commands_leave_project_reference_outputs_and_NuGet_lock_files_untouched(string command, string mode)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed xaml isolated graph ");
        try
        {
            var app = root.CreateSubdirectory("app");
            var library = root.CreateSubdirectory("library");
            var scratch = root.CreateSubdirectory("scratch");
            File.WriteAllText(Path.Combine(root.FullName, "NuGet.Config"),
                "<configuration><packageSources><clear/></packageSources></configuration>");
            File.WriteAllText(Path.Combine(library.FullName, "Library.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <DocumentationFile Condition="'$(UseLegacy)' == 'true'">$(MSBuildProjectDirectory)\public.xml</DocumentationFile>
                  </PropertyGroup>
                </Project>
                """);
            var project = Path.Combine(app.FullName, "App.csproj");
            var settings = mode == "conditional" ? """
                <ItemGroup>
                  <ProjectReference Include="..\library\Library.csproj" AdditionalProperties="UseLegacy=true" />
                </ItemGroup>
                """ : """
                <PropertyGroup>
                  <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
                  <RestoreForceEvaluate>true</RestoreForceEvaluate>
                  <RestoreLockedMode>false</RestoreLockedMode>
                </PropertyGroup>
                """;
            var local = mode == "local-lock-override" ? " TreatAsLocalProperty=\"RestoreLockedMode;RestoreForceEvaluate\"" : "";
            File.WriteAllText(project, $$"""
                <Project Sdk="Microsoft.NET.Sdk"{{local}}>
                  <PropertyGroup>
                    <TargetFramework>net10.0-windows</TargetFramework>
                    <UseWPF>true</UseWPF>
                    <OutputType>WinExe</OutputType>
                  </PropertyGroup>
                  {{settings}}
                </Project>
                """);
            var docs = Path.Combine(library.FullName, "public.xml");
            var packages = Path.Combine(app.FullName, "packages.lock.json");
            const string original = """{"version":1,"dependencies":{"net9.0":{}}}""";
            File.WriteAllText(docs, "authored");
            var hasLock = mode is "stale" or "local-lock-override";
            if (hasLock) File.WriteAllText(packages, original);
            var result = command == "watch"
                ? await ToolProcess.RunToolAsync("watch", project, "--check")
                : await ToolProcess.RunToolAsync("verify", project, "--scenario", Scenario, "--scratch", scratch.FullName, "--json");
            Assert.Equal(1, result.ExitCode);
            var reason = (command, mode) switch
            {
                ("watch", "conditional") => "requires isolated build outputs",
                ("watch", "missing") => "requires the requested NuGet lock file",
                ("watch", "stale") => "NU1004",
                ("verify", "conditional" or "local-lock-override") => "unsafe-output",
                ("verify", "missing") => "missing-lock-file",
                _ => "build-failed"
            };
            Assert.Contains(reason, result.Stdout + result.Stderr);
            Assert.Equal("authored", File.ReadAllText(docs));
            if (hasLock) Assert.Equal(original, File.ReadAllText(packages));
            else Assert.False(File.Exists(packages));
            Assert.Empty(app.EnumerateDirectories());
            Assert.Empty(library.EnumerateDirectories());
            Assert.Empty(scratch.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("nonce", "stale-run")]
    [InlineData("scenario", "Wrong.Method")]
    [InlineData("schemaVersion", 2)]
    [InlineData("directSites", -1)]
    [InlineData("wpfSites", 4095)]
    [InlineData("directSites", int.MaxValue)]
    [InlineData("exercisedSites", 3)]
    [InlineData("wpfSites", -1)]
    [InlineData("truncated", "false")]
    [InlineData("checks", null)]
    [InlineData("unrecognized", "DO-NOT-ECHO")]
    public void Malformed_or_stale_results_are_invalid(string field, object? value)
    {
        var output = Compare((_, right) => right[field] = JsonSerializer.SerializeToNode(value), 1);
        Assert.Contains("invalid-result", output);
    }

    [Theory]
    [InlineData("name", "selection")]
    [InlineData("name", "   ")]
    [InlineData("name", "control\nDO-NOT-ECHO")]
    [InlineData("name", "control\u2028DO-NOT-ECHO")]
    [InlineData("name", "control\u202eDO-NOT-ECHO")]
    [InlineData("name", "control\u2029DO-NOT-ECHO")]
    [InlineData("kind", "unverified")]
    [InlineData("digest", "DO-NOT-ECHO")]
    [InlineData("digest", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    public void Malformed_checks_and_duplicate_labels_are_invalid(string field, string value)
    {
        var output = Compare((_, right) => right["checks"]![1]![field] = value, 1);
        Assert.Contains("invalid-result", output);
    }

    [Fact]
    public void Unicode_labels_are_valid_and_retained_on_failed_assertions()
    {
        const string label = "Lånt ut til Øystein på Sørøya";
        var text = Compare((left, right) =>
        {
            left["checks"]![0]!["name"] = label;
            right["checks"]![0]!["name"] = label;
            right["checks"]![0]!["passed"] = false;
        }, 1, json: false);
        Assert.Contains("assertion-failed", text);
        Assert.Contains(label, text);
    }

    [Fact]
    public void Both_modes_must_prove_coverage_and_include_assertions()
    {
        Assert.Contains("missing-coverage", Compare((left, _) => left["directSites"] = 1, 1));
        Assert.Contains("missing-coverage", Compare((left, _) => left["wpfSites"] = 0, 1));
        Assert.Contains("missing-coverage", Compare((_, right) => right["exercisedSites"] = 0, 1));
        Assert.Contains("truncated", Compare((_, right) => right["truncated"] = true, 1));
        Assert.Contains("no-assertions", Compare((left, right) =>
        {
            left["checks"]![0]!["kind"] = "observe";
            right["checks"]![0]!["kind"] = "observe";
        }, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Compare_each_label_kind_order_and_digest_even_if_all_assertions_pass(bool json)
    {
        Assert.Contains("mismatch", Compare((_, right) => right["checks"]![1]!["digest"] = new string('A', 64), 1, json));
        Assert.Contains("mismatch", Compare((_, right) => right["checks"]![0]!["kind"] = "equal", 1, json));
        Assert.Contains("mismatch", Compare((_, right) => right["checks"]![1]!["name"] = "total", 1, json));
        Assert.Contains("mismatch", Compare((_, right) => right["checks"]!.AsArray().RemoveAt(1), 1, json));
        Assert.Contains("mismatch", Compare((_, right) => right["checks"] =
            new JsonArray(right["checks"]!.AsArray().Reverse().Select(node => node!.DeepClone()).ToArray()), 1, json));
        var failed = Compare((left, right) =>
        {
            left["checks"]![0]!["passed"] = false;
            right["checks"]![0]!["passed"] = false;
        }, 1, json);
        Assert.Contains("assertion-failed", failed);
        Assert.Contains("selection", failed);
        Assert.Contains("scenario-failed", Compare((_, right) => right["error"] = "DO-NOT-ECHO", 1, json, 1));
        Assert.Contains("scenario-failed", Compare((_, _) => { }, 1, json, 1));
    }

    [Theory]
    [InlineData("TypedXaml.Wpf.Diagnostics", "BindingScenarioHost", "int Main(string[] args) => 0;", true)]
    [InlineData("App", "BindingScenarioHost", "int Main(string[] args) => 0;", false)]
    [InlineData("TypedXaml.Wpf.Diagnostics", "App", "int Main(string[] args) => 0;", false)]
    [InlineData("TypedXaml.Wpf.Diagnostics", "BindingScenarioHost", "void Main(string[] args) { }", false)]
    [InlineData("TypedXaml.Wpf.Diagnostics", "BindingScenarioHost", "int Main() => 0;", false)]
    public void Check_the_actual_managed_entry_point_without_loading_the_assembly(
        string ns, string name, string method, bool valid)
    {
        var compilation = CSharpCompilation.Create("Checkout",
            [CSharpSyntaxTree.ParseText($"namespace {ns} {{ static class {name} {{ private static {method} }} }}")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        stream.Position = 0;
        Assert.Equal(valid, VerifyHost.IsScenarioHost(stream));
    }

    [Theory]
    [InlineData("--scenario", "--scenario")]
    [InlineData("--scenario", "Wrong")]
    [InlineData("--scenario", "Type.Method()")]
    [InlineData("--other", "unknown")]
    public async Task Invalid_options_fail_before_starting_the_SDK(string key, string argument)
    {
        var result = await ToolProcess.RunToolAsync("verify", "App.csproj", key, argument, "--json");
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains("\"passed\":false", result.Stdout);
    }

    [Theory]
    [InlineData("<TargetFrameworks>net8.0-windows;net10.0-windows</TargetFrameworks>", "specify-framework", false)]
    [InlineData("<TargetFrameworkVersion>v6.0</TargetFrameworkVersion>", "unsupported-project", false)]
    [InlineData("<UseWPF>false</UseWPF>", "unsupported-project", false)]
    [InlineData("<OutputType>Library</OutputType>", "unsupported-project", false)]
    [InlineData("<TargetPath>$(MSBuildProjectDirectory)\\App.dll</TargetPath>", "unsafe-output", false)]
    [InlineData("<IntermediateOutputPath>$(ArtifactsPath)\\..\\obj</IntermediateOutputPath>", "unsafe-output", false)]
    [InlineData("<MSBuildProjectExtensionsPath>obj</MSBuildProjectExtensionsPath>", "unsafe-output", false)]
    [InlineData("<DocumentationFile>$(MSBuildProjectDirectory)\\public.xml</DocumentationFile>", "unsafe-output", false)]
    [InlineData("<GeneratedGlobalUsingsFile>DefaultUsings.cs</GeneratedGlobalUsingsFile>", "unsafe-output", false)]
    [InlineData("<PdbFile>$(MSBuildProjectDirectory)\\App.pdb</PdbFile>", "unsafe-output", false)]
    [InlineData("<ErrorLog>analyzer.sarif</ErrorLog>", "unsafe-output", false)]
    [InlineData("<TargetRefPath>$(MSBuildProjectDirectory)\\Ref.dll</TargetRefPath>", "unsafe-output", false)]
    [InlineData("<ProjectAssetsCacheFile>cache.bin</ProjectAssetsCacheFile>", "unsafe-output", false)]
    [InlineData("<WithChild>docs</WithChild>", "unsafe-output", false)]
    [InlineData("<WithChild>true</WithChild>", "unsafe-output", false)]
    [InlineData("<WithChild>redirected</WithChild>", "unsafe-output", false)]
    [InlineData("<WithChild>remove</WithChild>", "unsafe-output", false)]
    [InlineData("<_TypedXamlVerificationMode />", "unsupported-host", true)]
    [InlineData("<_TypedXamlVerificationMode>Direct</_TypedXamlVerificationMode>", "unsupported-host", true)]
    [InlineData("<StartupObject>App</StartupObject>", "unsupported-host", true)]
    [InlineData("", "wrong-entry-point", true)]
    public async Task The_CLI_checks_isolation_before_building_and_the_host_before_launching(
        string setting, string failure, bool built)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed xaml verify ");
        try
        {
            var app = root.CreateSubdirectory("app");
            var scratch = root.CreateSubdirectory("scratch");
            var project = Path.Combine(app.FullName, "App.csproj");
            File.Copy(typeof(Uri).Assembly.Location, Path.Combine(app.FullName, "NotAHost.dll"));
            File.WriteAllText(Path.Combine(app.FullName, "Shared.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputPath>$(MSBuildProjectDirectory)\ordinary\</OutputPath>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(project, $$"""
                <Project>
                  <PropertyGroup>
                    <UsingMicrosoftNETSdk>true</UsingMicrosoftNETSdk><UseWPF>true</UseWPF>
                    <TargetFramework>net10.0-windows</TargetFramework>
                    <TargetFrameworkIdentifier>.NETCoreApp</TargetFrameworkIdentifier>
                    <TargetFrameworkVersion>v10.0</TargetFrameworkVersion><OutputType>WinExe</OutputType>
                    <TargetPath>$(ArtifactsPath)\app.dll</TargetPath>
                    <IntermediateOutputPath>$(ArtifactsPath)\obj</IntermediateOutputPath>
                    <MSBuildProjectExtensionsPath>$(ArtifactsPath)\obj</MSBuildProjectExtensionsPath>
                    <StartupObject>TypedXaml.Wpf.Diagnostics.BindingScenarioHost</StartupObject>
                    <_TypedXamlVerificationMode>Wpf</_TypedXamlVerificationMode>
                    {{setting}}
                  </PropertyGroup>
                  <ItemGroup Condition="'$(WithChild)' == 'true'">
                    <ProjectReference Include="Shared.csproj" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(WithChild)' == 'redirected'">
                    <ProjectReference Include="Other.csproj" AdditionalProperties="Foo=Bar;outputpath=..\ordinary" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(WithChild)' == 'docs'">
                    <ProjectReference Include="Other.csproj" AdditionalProperties="documentationfile=..\public.xml" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(WithChild)' == 'remove'">
                    <ProjectReference Include="Other.csproj" GlobalPropertiesToRemove="ArtifactsPath" />
                  </ItemGroup>
                  <Target Name="Restore" />
                  <Target Name="Build">
                    <Warning Text="DO-NOT-ECHO"/>
                    <Touch Files="built" AlwaysCreate="true" />
                    <Copy SourceFiles="NotAHost.dll" DestinationFiles="$(TargetPath)" />
                  </Target>
                </Project>
                """);
            var result = await ToolProcess.RunToolAsync("verify", project, "--scenario", Scenario, "--scratch", scratch.FullName, "--json");
            Assert.Equal(built, File.Exists(Path.Combine(app.FullName, "built")));
            Assert.NotEqual(0, result.ExitCode);
            Assert.DoesNotContain("DO-NOT-ECHO", result.Stdout + result.Stderr);
            Assert.Contains(failure, result.Stdout);
            Assert.Empty(scratch.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }
}
