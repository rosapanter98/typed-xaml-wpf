#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using static TypedXaml.Wpf.Build.Tests.ToolProcess;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class ExpressionWatchTests
{
    [Fact]
    public async Task Watch_requires_a_project_and_a_fresh_separate_absolute_session()
    {
        var root = Directory.CreateTempSubdirectory("typed-xaml-watch-options-");
        try
        {
            var source = root.CreateSubdirectory("Loans");
            var project = Path.Combine(source.FullName, "Loans.csproj");
            File.WriteAllText(project, "<Project/>");
            var existing = root.CreateSubdirectory("old session");
            var marker = Path.Combine(existing.FullName, "untouched");
            File.WriteAllText(marker, "mine");
            foreach (var args in new[]
            {
                new[] { "watch" }, ["watch", project, "--apply"], ["watch", source.FullName],
                ["watch", project, "--check", "--check"], ["watch", project, "--check", "--session", existing.FullName],
                ["watch", project, "--session"], ["watch", project, "--session", "relative"],
                ["watch", project, "--session", existing.FullName],
                ["watch", project, "--session", Path.Combine(root.FullName, "Loans", "sub", "..", "live")],
                ["watch", project, "--session", Path.Combine(root.FullName, "new;other")],
                ["watch", project, "--session", existing.FullName, "--session", source.FullName]
            })
            {
                var (exit, _, _) = await RunToolAsync(args);
                Assert.Equal(2, exit);
            }
            Assert.Equal("mine", File.ReadAllText(marker));
            Assert.Single(source.EnumerateFileSystemInfos());
            Assert.Single(existing.EnumerateFileSystemInfos());
            var (success, help, _) = await RunToolAsync("watch", "--help");
            Assert.Equal(0, success);
            Assert.Contains("watch <app.csproj>", help);
            Assert.Contains("--session <new-absolute-directory>", help);
            Assert.Contains("--check builds once", help);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("<OutputType>Library</OutputType>", "single-target")]
    [InlineData("<TargetFrameworkVersion>v9.0</TargetFrameworkVersion>", "single-target")]
    [InlineData("<TargetFrameworks>net10.0-windows;net9.0-windows</TargetFrameworks>", "single-target")]
    [InlineData("<UseWPF>false</UseWPF>", "single-target")]
    [InlineData("<CustomBeforeMicrosoftCommonTargets>Existing.targets</CustomBeforeMicrosoftCommonTargets>", "existing")]
    public async Task Watch_rejects_unsupported_hosts_before_building_or_writing(string setting, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed-xaml-watch-host-");
        try
        {
            var source = root.CreateSubdirectory("Loans");
            var project = Path.Combine(source.FullName, "Loans.csproj");
            var session = Path.Combine(root.FullName, "watch session");
            File.WriteAllText(project, $$"""
                <Project DefaultTargets="Build">
                  <PropertyGroup>
                    <UseWPF>true</UseWPF>
                    <TargetFrameworkIdentifier>.NETCoreApp</TargetFrameworkIdentifier>
                    <TargetFrameworkVersion>v10.0</TargetFrameworkVersion>
                    <OutputType>WinExe</OutputType>
                    {{setting}}
                  </PropertyGroup>
                  <Target Name="Build">
                    <WriteLinesToFile File="built.txt" Lines="Unexpected build"/>
                  </Target>
                </Project>
                """);
            var (exit, _, error) = await RunToolAsync("watch", project, "--session", session);
            Assert.Equal(1, exit);
            Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(session));
            Assert.Single(source.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("<OutputPath>$(MSBuildProjectDirectory)\\bin\\</OutputPath>", false)]
    [InlineData("<PdbFile>$(MSBuildProjectDirectory)\\App.pdb</PdbFile>", true)]
    [InlineData("<ErrorLog>analyzer.sarif</ErrorLog>", true)]
    [InlineData("<TargetRefPath>ref.dll</TargetRefPath>", true)]
    [InlineData("<ProjectAssetsCacheFile>cache.bin</ProjectAssetsCacheFile>", true)]
    public async Task Watch_blocks_escaping_outputs_and_startup_saves_before_launch(string? redirect, bool checkOnly)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed-xaml-watch-race-");
        try
        {
            var source = root.CreateSubdirectory("Loans");
            var project = Path.Combine(source.FullName, "Loans.csproj");
            var view = Path.Combine(source.FullName, "View.xaml");
            var session = Path.Combine(root.FullName, "watch");
            File.WriteAllText(view, "<TextBlock/>");
            File.WriteAllText(project, $$"""
                <Project DefaultTargets="Build">
                  <PropertyGroup>
                    <UseWPF>true</UseWPF>
                    <TargetFrameworkIdentifier>.NETCoreApp</TargetFrameworkIdentifier>
                    <TargetFrameworkVersion>v10.0</TargetFrameworkVersion>
                    <OutputType>Exe</OutputType>
                    <OutputPath>$(ArtifactsPath)\bin\</OutputPath>
                    {{redirect}}
                  </PropertyGroup>
                  <Import Project="$(CustomBeforeMicrosoftCommonTargets)" Condition="Exists('$(CustomBeforeMicrosoftCommonTargets)')"/>
                  <ItemGroup><Page Include="View.xaml"/></ItemGroup>
                  <Target Name="Restore"/>
                  <Target Name="_WxsgSelectNativeXaml"/>
                  <Target Name="Build" DependsOnTargets="_WxsgSelectNativeXaml">
                    <PropertyGroup><Evaluator>$(TypedXamlWatchRoot)\capture\Page.native-bindings.g.cs</Evaluator></PropertyGroup>
                    <WriteLinesToFile File="$(Evaluator)" Lines="#if !TYPED_XAML_EXTERNAL_EXPRESSIONS;__TypedXamlEvaluate_0;#endif" />
                    <WriteLinesToFile File="$(TypedXamlWatchRoot)\inputs.txt" Lines="$(Evaluator)" />
                    <WriteLinesToFile File="View.xaml" Lines="&lt;TextBox/&gt;" Overwrite="true"/>
                  </Target>
                </Project>
                """);
            var escape = redirect != null;
            var (exit, output, error) = checkOnly
                ? await RunToolAsync("watch", project, "--check")
                : await RunToolAsync("watch", project, "--session", session);
            Assert.Equal(1, exit);
            var expected = escape ? "requires isolated build outputs" : "source changed during startup";
            Assert.True((output + error).Contains(expected, StringComparison.Ordinal), output + error);
            Assert.Equal(escape ? "<TextBlock/>" : "<TextBox/>", File.ReadAllText(view).Trim());
            Assert.False(File.Exists(Path.Combine(session, "managed", "Expressions.cs")));
            Assert.False(Directory.Exists(Path.Combine(session, "live")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_build_without_a_contract_never_starts_the_app_or_reuses_an_old_snapshot()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed-xaml-watch-missing-");
        try
        {
            var source = root.CreateSubdirectory("Loans");
            var project = Path.Combine(source.FullName, "Loans.csproj");
            var session = Path.Combine(root.FullName, "session");
            File.WriteAllText(project, """
                <Project DefaultTargets="Build">
                  <PropertyGroup>
                    <UseWPF>true</UseWPF>
                    <TargetFrameworkIdentifier>.NETCoreApp</TargetFrameworkIdentifier>
                    <TargetFrameworkVersion>v10.0</TargetFrameworkVersion>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <Target Name="Restore"/>
                  <Target Name="Build"/>
                </Project>
                """);
            var (exit, _, error) = await RunToolAsync("watch", project, "--session", session);
            Assert.Equal(1, exit);
            Assert.Contains("The SDK did not capture the project inputs", error);
            var check = await RunToolAsync("watch", project, "--check");
            Assert.Equal(1, check.ExitCode);
            Assert.Contains("The SDK did not capture the project inputs", check.Stderr);
            Assert.False(File.Exists(Path.Combine(session, "managed", "Expressions.cs")));
            Assert.False(File.Exists(Path.Combine(session, "watching.lock")));
            Assert.False(Directory.Exists(Path.Combine(session, "live")));
        }
        finally { root.Delete(recursive: true); }
    }
}
