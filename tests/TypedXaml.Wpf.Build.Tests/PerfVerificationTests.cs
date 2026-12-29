#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using static TypedXaml.Wpf.Build.Tests.ToolProcess;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class PerfVerificationTests
{
    private const string Source = "<DataTemplate><DataTemplate.Triggers><MultiDataTrigger><MultiDataTrigger.Conditions>" +
        "<Condition Binding='{Bind A}' Value='True'/><Condition Binding='{Bind B}' Value='False'/>" +
        "</MultiDataTrigger.Conditions></MultiDataTrigger></DataTemplate.Triggers></DataTemplate>";

    [Fact]
    public async Task Verification_is_read_only_and_requires_an_existing_scratch_directory()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-args-");
        try
        {
            var page = Path.Combine(dir.FullName, "View.xaml");
            File.WriteAllText(page, Source);
            foreach (var options in new[] { new[] { "--fix" }, ["--fix", "--apply"], ["--apply"],
                ["--verify"], ["--scratch", Path.Combine(dir.FullName, "missing")] })
            {
                var (exit, _, _) = await RunToolAsync(["analyze", page, "--perf", "--verify", .. options]);
                Assert.Equal(2, exit);
            }
            var (success, output, _) = await RunToolAsync("analyze", page, "--perf", "--verify", "--json");
            Assert.Equal(0, success);
            using var report = JsonDocument.Parse(output);
            var finding = Assert.Single(report.RootElement.GetProperty("findings").EnumerateArray());
            Assert.Equal("High", finding.GetProperty("severity").GetString());
            Assert.Contains(OperatingSystem.IsWindows() ? "project" : "Windows", finding.GetProperty("message").GetString());
            Assert.False(report.RootElement.TryGetProperty("fixes", out _));
            Assert.Equal(Source, File.ReadAllText(page));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Only_opted_in_projects_with_a_provable_trigger_are_built()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-disabled-");
        try
        {
            var project = WriteProject(dir.FullName, ["View.xaml"]);
            var page = Path.Combine(dir.FullName, "View.xaml");
            var builds = Path.Combine(dir.FullName, "builds.txt");
            File.WriteAllText(page, Source);
            var (exit, _, _) = await RunToolAsync("analyze", project, "--perf");
            Assert.Equal(0, exit);
            Assert.False(File.Exists(builds));

            foreach (var source in new[] { "<DataTemplate/>", Source.Replace("{Bind B}", "{Binding B}") })
            {
                File.WriteAllText(page, source);
                var (success, _, _) = await RunToolAsync("analyze", project, "--perf", "--verify");
                Assert.Equal(0, success);
                Assert.False(File.Exists(builds));
            }

            File.WriteAllText(page, Source);
            var xml = XDocument.Load(project);
            xml.Root!.Element("PropertyGroup")!.Add(
                new XElement("TargetFrameworks", "net8.0-windows;net9.0-windows"),
                new XElement("TypedXamlDirectBindings",
                    new XAttribute("Condition", "'$(TargetFramework)' == 'net9.0-windows' and '$(Configuration)' == 'Release'"), "false"));
            xml.Save(project);
            var (status, output, _) = await RunToolAsync("analyze", project, "--perf", "--verify");
            Assert.Equal(0, status);
            Assert.Contains("[High] PERF002", output);
            Assert.Contains("disabled [Release, net9.0-windows]", output);
            Assert.False(File.Exists(builds));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Verification_includes_solution_only_build_types_and_declines_unchecked_platforms()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-build-type-");
        try
        {
            var project = WriteProject(dir.FullName, ["View.xaml"]);
            File.WriteAllText(Path.Combine(dir.FullName, "View.xaml"), Source);
            var xml = XDocument.Load(project);
            xml.Root!.Element("PropertyGroup")!.Add(new XElement("TypedXamlDirectBindings",
                new XAttribute("Condition", "'$(Configuration)' == 'Shipping'"), "false"));
            xml.Save(project);
            var solution = Path.Combine(dir.FullName, "App.slnx");
            foreach (var (option, issue) in new[] { ("<BuildType Name='Shipping'/>", "disabled [Shipping"),
                ("<Platform Name='x64'/>", "platform coverage") })
            {
                File.WriteAllText(solution,
                    $"<Solution><Configurations>{option}</Configurations><Project Path='Trigger.csproj'/></Solution>");
                var (exit, output, _) = await RunToolAsync("analyze", solution, "--perf", "--verify");
                Assert.Equal(0, exit);
                Assert.Contains("[High] PERF002", output);
                Assert.Contains(issue, output);
                Assert.False(File.Exists(Path.Combine(dir.FullName, "builds.txt")));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Missing_stale_partial_and_ambiguous_decisions_stay_high_even_with_matching_neighbors()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-proof-");
        try
        {
            var files = new[] { "Absent.xaml", "Ambiguous.xaml", "Partial.xaml", "Stale.xaml", "WrongSpan.xaml" };
            var project = WriteProject(dir.FullName, files);
            foreach (var file in files) File.WriteAllText(Path.Combine(dir.FullName, file), Source);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Source)));
            object Decision(string path, int extra = 0) => new
            {
                Message = "Direct", Engine = "Direct", ReasonCode = "direct-data-trigger", Line = 1,
                Column = Source.IndexOf(path, StringComparison.Ordinal) + 1, EndLine = 1,
                EndColumn = Source.IndexOf(path, StringComparison.Ordinal) + path.Length + 1 + extra
            };
            var a = Decision("{Bind A}");
            var b = Decision("{Bind B}");
            object Page(string name, string fingerprint, params object[] decisions) => new
            {
                File = Path.Combine(dir.FullName, name), SourceHash = fingerprint, Edits = Array.Empty<object>(), Decisions = decisions
            };
            // Negative protocol fixture. The package test covers actual direct and fallback decisions.
            var report = JsonSerializer.Serialize(new
            {
                Version = 1, Project = project, Framework = "net8.0-windows",
                Pages = new[] { Page("Ambiguous.xaml", hash, a, b, b), Page("Partial.xaml", hash, a),
                    Page("Stale.xaml", "old", a, b), Page("WrongSpan.xaml", hash, a, Decision("{Bind B}", 1)) }
            });
            var xml = XDocument.Load(project);
            xml.Root!.Elements("Target").Single(t => (string?)t.Attribute("Name") == "Build").Add(
                new XElement("WriteLinesToFile", new XAttribute("File", "$(TYPEDXAML_REPAIR_REPORTS)/evidence.json"),
                    new XAttribute("Lines", report), new XAttribute("Overwrite", "true")));
            xml.Save(project);
            var (exit, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--verify", "--json",
                "--scratch", dir.FullName);
            Assert.True(exit == 0, stderr);
            using var doc = JsonDocument.Parse(stdout);
            Assert.Equal(files.Length, doc.RootElement.GetProperty("summary").GetProperty("bySeverity").GetProperty("High").GetInt32());
            var findings = doc.RootElement.GetProperty("findings").EnumerateArray().ToArray();
            Assert.True(findings[0].GetProperty("message").GetString()!.Contains("compiler evidence for this page", StringComparison.Ordinal),
                stderr + Environment.NewLine + findings[0]);
            Assert.Contains("stale", findings[3].GetProperty("message").GetString());
            foreach (var index in new[] { 1, 2, 4 })
                Assert.Contains("ambiguous compiler decision", findings[index].GetProperty("message").GetString());
            Assert.Equal(new[] { "Debug", "Release" }, File.ReadAllLines(Path.Combine(dir.FullName, "builds.txt")));
        }
        finally { dir.Delete(recursive: true); }
    }

    // No package restore or external SDK dependencies. This project only tests the reporting boundary.
    private static string WriteProject(string directory, string[] pages)
    {
        var project = Path.Combine(directory, "Trigger.csproj");
        var xml = XDocument.Parse("""
            <Project DefaultTargets="Build">
              <PropertyGroup>
                <Configuration Condition="'$(Configuration)' == ''">Debug</Configuration>
                <UseWPF>true</UseWPF>
                <TargetFramework>net8.0-windows</TargetFramework>
                <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
              </PropertyGroup>
              <ItemGroup/>
              <Target Name="Restore"/>
              <Target Name="Build">
                <WriteLinesToFile File="builds.txt" Lines="$(Configuration)"/>
              </Target>
            </Project>
            """);
        xml.Root!.Element("ItemGroup")!.Add(pages.Select(name => new XElement("Page", new XAttribute("Include", name))));
        xml.Save(project);
        return project;
    }
}
