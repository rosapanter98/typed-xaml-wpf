using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using static TypedXaml.Wpf.Build.Tests.ToolProcess;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class ToolHelpTests
{
    [Theory]
    [InlineData("analyze", "--baseline")]
    [InlineData("doctor", "--json")]
    [InlineData("expand", "--project")]
    [InlineData("explain", "SaveExplanation")]
    [InlineData("fix", "--apply")]
    [InlineData("migrate", "--file")]
    [InlineData("opt-out", "--extensions")]
    [InlineData("eject", "--apply")]
    [InlineData("ai-rules", "--output")]
    [InlineData("watch", "--check")]
    [InlineData("verify", "--scenario")]
    [InlineData("profile", "--compare")]
    public async Task Help_after_an_operand_shows_only_the_requested_command(string command, string option)
    {
        var (exit, text, errors) = await RunToolAsync(command, "missing.csproj", "--help");
        Assert.Equal(0, exit);
        Assert.Empty(errors);
        Assert.StartsWith("dotnet typed-xaml " + command + " ", text);
        Assert.Contains(option, text);
        Assert.DoesNotContain(command == "eject" ? "--scenario" : "typed-xaml eject ", text);
    }

    [Fact]
    public async Task Help_never_becomes_an_AI_rules_filename()
    {
        var directory = Directory.CreateTempSubdirectory("typed-xaml-rules-");
        try
        {
            var (exit, text, errors) = await RunToolInAsync(directory.FullName, "ai-rules", "--output", "-h");
            Assert.Equal(0, exit);
            Assert.Empty(errors);
            Assert.Contains("ai-rules", text);
            Assert.Empty(directory.EnumerateFileSystemInfos());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("", "tx")]
    [InlineData("xmlns:tx=\"urn:other\" xmlns:typed=\"urn:typed-xaml\"", "typed")]
    public async Task Migration_explains_a_convertible_design_binding_on_an_unowned_Native_page(
        string namespaces, string prefix)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("typed-xaml-design-scope-");
        try
        {
            var app = root.CreateSubdirectory("App");
            var scratch = root.CreateSubdirectory("scratch");
            File.WriteAllText(Path.Combine(root.FullName, "NuGet.Config"),
                "<configuration><packageSources><clear/></packageSources></configuration>");
            var project = Path.Combine(app.FullName, "App.csproj");
            // Run the real analyzer with a Native scan receipt and no Native page ownership.
            // This models installing the package before marking a page for compilation.
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0-windows</TargetFramework>
                    <UseWPF>true</UseWPF>
                  </PropertyGroup>
                  <Target Name="NativeScan" AfterTargets="_TypedXamlPrepareMigrationScan">
                    <PropertyGroup><_TypedXamlMigrationBackend>Native</_TypedXamlMigrationBackend></PropertyGroup>
                  </Target>
                </Project>
                """);
            File.WriteAllText(Path.Combine(app.FullName, "Editor.xaml.cs"), """
                namespace Demo;
                public partial class Editor : System.Windows.Controls.UserControl { }
                public sealed class Model : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Name => "Loan";
                    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }
                }
                """);
            var markup = $$"""
                <UserControl x:Class="Demo.Editor" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:Demo"
                    {{namespaces}}
                    xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d"
                    d:DataContext="{d:DesignInstance Type=local:Model}">
                  <TextBlock Text="{Binding Name}" />
                </UserControl>
                """;
            var page = Path.Combine(app.FullName, "Editor.xaml");
            File.WriteAllText(page, markup);
            var result = await RunToolAsync("migrate", project, "--apply", "--scratch", scratch.FullName);
            Assert.True(result.ExitCode == 0, result.Stdout + result.Stderr);
            Assert.Contains("Convertible: 1", result.Stdout);
            Assert.Contains($"{prefix}:Scope.DataType=\"local:Model\" alongside d:DataContext", result.Stdout);
            Assert.Contains($"xmlns:{prefix}=\"urn:typed-xaml\"", result.Stdout);
            Assert.Contains("Converted 0 binding", result.Stdout);
            Assert.Equal(markup, File.ReadAllText(page));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Invalid_options_explain_the_correction_without_reading_input_files()
    {
        var profile = await RunToolAsync("profile", "missing.json", "--top", "0");
        Assert.Equal(2, profile.ExitCode);
        Assert.Empty(profile.Stdout);
        Assert.Contains("positive integer", profile.Stderr);
        Assert.DoesNotContain("typed-xaml analyze", profile.Stderr);

        var analyze = await RunToolAsync("analyze", "missing.csproj", "--resources", "--json");
        Assert.Equal(2, analyze.ExitCode);
        Assert.Contains("Remove --json", analyze.Stderr);

        var verify = await RunToolAsync("verify", "missing.csproj", "--scenario", "App.Checks.Run()");
        Assert.Equal(2, verify.ExitCode);
        Assert.Contains("without parentheses", verify.Stderr);
        var json = await RunToolAsync("verify", "missing.csproj", "--scenario", "App.Checks.Run()", "--json");
        Assert.Equal(2, json.ExitCode);
        Assert.Empty(json.Stderr);
        using var report = JsonDocument.Parse(json.Stdout);
        Assert.Equal("invalid-scenario", report.RootElement.GetProperty("failures")[0].GetProperty("code").GetString());
        Assert.DoesNotContain("without parentheses", json.Stdout);
    }
}
