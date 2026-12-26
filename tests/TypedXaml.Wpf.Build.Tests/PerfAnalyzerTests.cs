#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class PerfAnalyzerTests
{
    private static readonly Lazy<string> ToolDllPath = new(ResolveToolDllPath);

    [Fact]
    public async Task Perf001_FlagsUnvirtualizedListAndGridControls()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf001-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "Perf001App");
            var xamlPath = Path.Combine(dir.FullName, "MainWindow.xaml");
            File.WriteAllText(xamlPath, """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <Window.Resources>
                        <ItemsPanelTemplate x:Key="NonVirtualWrap">
                            <WrapPanel />
                        </ItemsPanelTemplate>
                    </Window.Resources>
                    <StackPanel>
                        <ListBox ItemsSource="{Bind A}" ScrollViewer.CanContentScroll="False" />
                        <ListView ItemsSource="{Bind B}" ScrollViewer.CanContentScroll="False" />
                        <DataGrid ItemsSource="{Bind C}" ScrollViewer.CanContentScroll="False" />
                        <ItemsControl ItemsSource="{Bind D}" ScrollViewer.CanContentScroll="False" />
                        <ItemsControl ItemsSource="{Bind E}" />
                        <ListBox ItemsSource="{Bind F}">
                            <ListBox.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <StackPanel />
                                </ItemsPanelTemplate>
                            </ListBox.ItemsPanel>
                        </ListBox>
                        <DataGrid ItemsSource="{Bind G}">
                            <DataGrid.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <WrapPanel />
                                </ItemsPanelTemplate>
                            </DataGrid.ItemsPanel>
                        </DataGrid>
                        <ItemsControl ItemsSource="{Bind H}" ItemsPanel="{StaticResource NonVirtualWrap}" />
                    </StackPanel>
                </Window>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            Assert.Equal(8, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Equal(8, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF001").GetInt32());
            Assert.Equal(8, root.GetProperty("summary").GetProperty("bySeverity").GetProperty("High").GetInt32());

            var findings = root.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal(8, findings.Length);
            Assert.All(findings, f =>
            {
                Assert.Equal("PERF001", f.GetProperty("ruleId").GetString());
                Assert.Equal("High", f.GetProperty("severity").GetString());
                Assert.Equal(xamlPath, f.GetProperty("file").GetString(), StringComparer.OrdinalIgnoreCase);
                Assert.True(f.GetProperty("line").GetInt32() >= 9);
                Assert.True(f.GetProperty("column").GetInt32() >= 1);
                Assert.False(string.IsNullOrWhiteSpace(f.GetProperty("suggestion").GetString()));
            });

            // Verify exact line numbers for key findings.
            var lines = findings.Select(f => f.GetProperty("line").GetInt32()).ToArray();
            Assert.Equal([9, 10, 11, 12, 13, 17, 24, 28], lines);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Perf002_FlagsDataTriggerAndMultiDataTriggerInsideDataTemplateOnly()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf002-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "Perf002App");
            var xamlPath = Path.Combine(dir.FullName, "OrdersView.xaml");
            File.WriteAllText(xamlPath, """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <UserControl.Resources>
                        <Style x:Key="OutsideStyle" TargetType="TextBlock">
                            <Style.Triggers>
                                <DataTrigger Binding="{Binding IsGlobal}" Value="True">
                                    <Setter Property="Opacity" Value="0.5" />
                                </DataTrigger>
                            </Style.Triggers>
                        </Style>
                        <DataTemplate x:Key="RowTemplate">
                            <TextBlock Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <Trigger Property="IsMouseOver" Value="True">
                                                <Setter Property="Opacity" Value="0.8" />
                                            </Trigger>
                                            <MultiDataTrigger>
                                                <MultiDataTrigger.Conditions>
                                                    <Condition Binding="{Binding IsActive}" Value="True" />
                                                    <Condition Binding="{Binding IsOverdue}" Value="True" />
                                                </MultiDataTrigger.Conditions>
                                                <Setter Property="Foreground" Value="Red" />
                                            </MultiDataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                            <DataTemplate.Triggers>
                                <DataTrigger Binding="{Binding IsUrgent}" Value="True">
                                    <Setter Property="FontWeight" Value="Bold" />
                                </DataTrigger>
                            </DataTemplate.Triggers>
                        </DataTemplate>
                        <HierarchicalDataTemplate x:Key="TreeTemplate">
                            <TextBlock Text="{Bind Name}" />
                            <HierarchicalDataTemplate.Triggers>
                                <DataTrigger Binding="{Binding IsExpanded}" Value="True">
                                    <Setter Property="Opacity" Value="1" />
                                </DataTrigger>
                            </HierarchicalDataTemplate.Triggers>
                        </HierarchicalDataTemplate>
                    </UserControl.Resources>
                </UserControl>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            Assert.Equal(3, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF002").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("bySeverity").GetProperty("High").GetInt32());

            var findings = root.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal([19, 31, 39], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
            Assert.All(findings, f =>
            {
                Assert.Equal("PERF002", f.GetProperty("ruleId").GetString());
                Assert.Equal("High", f.GetProperty("severity").GetString());
                Assert.Contains("{= ...}", f.GetProperty("suggestion").GetString(), StringComparison.Ordinal);
            });
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Perf003_FlagsDynamicResourceInsideDataTemplateOnly()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf003-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "Perf003App");
            var xamlPath = Path.Combine(dir.FullName, "ThemeView.xaml");
            File.WriteAllText(xamlPath, """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:tx="urn:typed-xaml"
                             Background="{DynamicResource OutsideBrush}">
                    <UserControl.Resources>
                        <DataTemplate x:Key="CardTemplate">
                            <Border Background="{DynamicResource CardBackground}"
                                    BorderBrush="{StaticResource StaticBorderBrush}">
                                <StackPanel>
                                    <TextBlock Foreground="{tx:Resource AccentBrush}"
                                               Text="{Bind Title, FallbackValue={DynamicResource FallbackTitle}}" />
                                    <TextBlock>
                                        <TextBlock.Foreground>
                                            <DynamicResource ResourceKey="ElementSyntaxBrush" />
                                        </TextBlock.Foreground>
                                    </TextBlock>
                                </StackPanel>
                            </Border>
                        </DataTemplate>
                    </UserControl.Resources>
                </UserControl>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            Assert.Equal(3, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF003").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("bySeverity").GetProperty("Medium").GetInt32());

            var findings = root.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal([7, 11, 14], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
            Assert.All(findings, f =>
            {
                Assert.Equal("PERF003", f.GetProperty("ruleId").GetString());
                Assert.Equal("Medium", f.GetProperty("severity").GetString());
            });
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Perf004_FlagsMultiBindingAndConverterInsideDataTemplate()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf004-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "Perf004App");
            var xamlPath = Path.Combine(dir.FullName, "ConvertersView.xaml");
            File.WriteAllText(xamlPath, """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <StackPanel>
                        <TextBlock Text="{Binding Total, Converter={StaticResource OutsideConverter}}" />
                        <ListBox ItemsSource="{Bind Rows}">
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <StackPanel>
                                        <TextBlock Text="{Binding Price, Converter={StaticResource CurrencyConverter}}" />
                                        <TextBlock Visibility="{Bind IsHidden, Converter={StaticResource BoolToVis}}" />
                                        <TextBlock>
                                            <TextBlock.Text>
                                                <MultiBinding StringFormat="{}{0} {1}">
                                                    <Binding Path="FirstName" />
                                                    <Binding Path="LastName" />
                                                </MultiBinding>
                                            </TextBlock.Text>
                                        </TextBlock>
                                        <TextBlock>
                                            <TextBlock.Text>
                                                <Binding Path="Amount" Converter="{StaticResource AmountConverter}" />
                                            </TextBlock.Text>
                                        </TextBlock>
                                    </StackPanel>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </StackPanel>
                </UserControl>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            Assert.Equal(4, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Equal(4, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF004").GetInt32());
            Assert.Equal(0, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF005").GetInt32());
            Assert.Equal(4, root.GetProperty("summary").GetProperty("bySeverity").GetProperty("Medium").GetInt32());

            var findings = root.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal([9, 10, 13, 21], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
            Assert.All(findings, f =>
            {
                Assert.Equal("PERF004", f.GetProperty("ruleId").GetString());
                Assert.Equal("Medium", f.GetProperty("severity").GetString());
                Assert.Contains("{= ...}", f.GetProperty("suggestion").GetString(), StringComparison.Ordinal);
            });
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Perf005_FlagsUncompiledBindingInsideDataTemplateAndIgnoresCompiledSyntax()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf005-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "Perf005App");
            var xamlPath = Path.Combine(dir.FullName, "BindingsView.xaml");
            File.WriteAllText(xamlPath, """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:tx="urn:typed-xaml">
                    <StackPanel>
                        <TextBlock Text="{Binding OutsideTitle}" />
                        <ListBox ItemsSource="{Bind Items}">
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <StackPanel>
                                        <TextBlock Text="{Binding Name}" />
                                        <TextBlock Text="{Binding}" />
                                        <TextBlock>
                                            <TextBlock.Text>
                                                <Binding Path="Description" />
                                            </TextBlock.Text>
                                        </TextBlock>
                                        <TextBlock Text="{Bind CompiledName}" />
                                        <TextBlock Text="{tx:Bind CompiledSubtitle}" />
                                        <TextBlock Text="{}{Binding EscapedLiteral}" />
                                        <TextBlock Text='{= $"{FirstName} {LastName}"}' />
                                    </StackPanel>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </StackPanel>
                </UserControl>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            Assert.Equal(3, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("byRule").GetProperty("PERF005").GetInt32());
            Assert.Equal(3, root.GetProperty("summary").GetProperty("bySeverity").GetProperty("Info").GetInt32());

            var findings = root.GetProperty("findings").EnumerateArray().ToArray();
            Assert.Equal([10, 11, 14], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
            Assert.All(findings, f =>
            {
                Assert.Equal("PERF005", f.GetProperty("ruleId").GetString());
                Assert.Equal("Info", f.GetProperty("severity").GetString());
                Assert.Contains("{Bind ...}", f.GetProperty("suggestion").GetString(), StringComparison.Ordinal);
            });
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task CleanXaml_ProducesZeroFindingsInTextAndJson()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-clean-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "CleanApp");
            File.WriteAllText(Path.Combine(dir.FullName, "MainWindow.xaml"), """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml"
                        Background="{DynamicResource WindowBackground}">
                    <Window.Resources>
                        <ItemsPanelTemplate x:Key="VirtualPanel">
                            <VirtualizingStackPanel />
                        </ItemsPanelTemplate>
                    </Window.Resources>
                    <StackPanel>
                        <TextBlock Text="{Binding HeaderTitle}" />
                        <ListBox ItemsSource="{Bind Orders}">
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <Border Background="{StaticResource CardBrush}">
                                        <StackPanel>
                                            <TextBlock Text="{Bind Customer}" Foreground="{tx:Resource PrimaryText}" />
                                            <TextBlock Text='{= IsUrgent ? "URGENT" : $"#{OrderId}"}' />
                                            <Button Content="Open" Command="{Call Open(Item)}" />
                                        </StackPanel>
                                    </Border>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                        <ListView ItemsSource="{Bind Invoices}" />
                        <DataGrid ItemsSource="{Bind Loans}" Virtualize="True" />
                        <ItemsControl ItemsSource="{Bind Tags}" Virtualize="True" />
                        <ItemsControl ItemsSource="{Bind Notes}" tx:Items.Virtualize="True" />
                        <ItemsControl ItemsSource="{Bind Logs}" ItemsPanel="{StaticResource VirtualPanel}" />
                        <ItemsControl ItemsSource="{Bind Entries}">
                            <ItemsControl.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <VirtualizingStackPanel />
                                </ItemsPanelTemplate>
                            </ItemsControl.ItemsPanel>
                        </ItemsControl>
                        <ItemsControl>
                            <Button Content="Static Item 1" />
                            <Button Content="Static Item 2" />
                        </ItemsControl>
                    </StackPanel>
                </Window>
                """);

            var (textExit, textOut, textErr) = await RunToolAsync("analyze", project, "--perf");
            Assert.Equal(0, textExit);
            Assert.Equal("", textErr);
            Assert.Contains("No performance or allocation issues found.", textOut, StringComparison.Ordinal);
            Assert.Contains("Total findings: 0 (High: 0, Medium: 0, Info: 0)", textOut, StringComparison.Ordinal);

            var (jsonExit, jsonOut, jsonErr) = await RunToolAsync("analyze", "--perf", "--json", project);
            Assert.Equal(0, jsonExit);
            Assert.Equal("", jsonErr);

            using var doc = JsonDocument.Parse(jsonOut);
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("perf", root.GetProperty("mode").GetString());
            Assert.Equal(1, root.GetProperty("summary").GetProperty("projectsScanned").GetInt32());
            Assert.Equal(1, root.GetProperty("summary").GetProperty("xamlFilesScanned").GetInt32());
            Assert.Equal(0, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
            Assert.Empty(root.GetProperty("files").EnumerateArray());
            Assert.Empty(root.GetProperty("findings").EnumerateArray());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task SolutionAudit_ReportsPerFileAndProjectWideCountsInTextAndJson()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-sln-");
        try
        {
            var appADir = dir.CreateSubdirectory("AppA");
            var appBDir = dir.CreateSubdirectory("AppB");
            var libDir = dir.CreateSubdirectory("CoreLib");

            WriteWpfProject(appADir.FullName, "AppA");
            WriteWpfProject(appBDir.FullName, "AppB");
            File.WriteAllText(Path.Combine(libDir.FullName, "CoreLib.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            // Ensure bin/ and obj/ XAML files are ignored.
            var objDir = appADir.CreateSubdirectory("obj");
            File.WriteAllText(Path.Combine(objDir.FullName, "Generated.xaml"),
                "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><ItemsControl ItemsSource=\"{Bind X}\" /></Window>");

            var fileA = Path.Combine(appADir.FullName, "ListViewA.xaml");
            File.WriteAllText(fileA, """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <ItemsControl ItemsSource="{Bind Rows}">
                        <ItemsControl.ItemTemplate>
                            <DataTemplate>
                                <TextBlock Foreground="{DynamicResource RowBrush}" Text="{Binding Title}" />
                                <DataTemplate.Triggers>
                                    <DataTrigger Binding="{Binding IsSelected}" Value="True">
                                        <Setter Property="Opacity" Value="0.5" />
                                    </DataTrigger>
                                </DataTemplate.Triggers>
                            </DataTemplate>
                        </ItemsControl.ItemTemplate>
                    </ItemsControl>
                </Window>
                """);

            var fileB = Path.Combine(appBDir.FullName, "GridViewB.xaml");
            File.WriteAllText(fileB, """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <DataGrid ItemsSource="{Bind Items}">
                        <DataGrid.Columns>
                            <DataGridTemplateColumn>
                                <DataGridTemplateColumn.CellTemplate>
                                    <DataTemplate>
                                        <TextBlock Text="{Binding Total, Converter={StaticResource MoneyConv}}" />
                                    </DataTemplate>
                                </DataGridTemplateColumn.CellTemplate>
                            </DataGridTemplateColumn>
                        </DataGrid.Columns>
                    </DataGrid>
                </Window>
                """);

            var slnxPath = Path.Combine(dir.FullName, "Workspace.slnx");
            File.WriteAllText(slnxPath, """
                <Solution>
                  <Project Path="AppA/AppA.csproj" />
                  <Project Path="AppB/AppB.csproj" />
                  <Project Path="CoreLib/CoreLib.csproj" />
                </Solution>
                """);

            // Text report check
            var (textExit, textOut, textErr) = await RunToolAsync("analyze", "--perf", slnxPath);
            Assert.Equal(0, textExit);
            Assert.Equal("", textErr);
            Assert.Contains("Projects scanned: 2 | XAML files scanned: 2 | Total findings: 5", textOut, StringComparison.Ordinal);
            Assert.Contains($"{fileA}(2,6) [High] PERF001:", textOut, StringComparison.Ordinal);
            Assert.Contains($"{fileA}(7,22) [High] PERF002:", textOut, StringComparison.Ordinal);
            Assert.Contains($"{fileA}(5,28) [Medium] PERF003:", textOut, StringComparison.Ordinal);
            Assert.Contains($"{fileA}(5,68) [Info] PERF005:", textOut, StringComparison.Ordinal);
            Assert.Contains($"{fileB}(7,36) [Medium] PERF004:", textOut, StringComparison.Ordinal);
            Assert.Contains("Total findings: 5 (High: 2, Medium: 2, Info: 1)", textOut, StringComparison.Ordinal);
            Assert.Contains("PERF001 [High  ] Unvirtualized list/grid: 1", textOut, StringComparison.Ordinal);
            Assert.Contains("PERF002 [High  ] DataTrigger inside DataTemplate: 1", textOut, StringComparison.Ordinal);
            Assert.Contains("PERF003 [Medium] DynamicResource inside DataTemplate: 1", textOut, StringComparison.Ordinal);
            Assert.Contains("PERF004 [Medium] MultiBinding or IValueConverter inside DataTemplate: 1", textOut, StringComparison.Ordinal);
            Assert.Contains("PERF005 [Info  ] Uncompiled Binding inside DataTemplate: 1", textOut, StringComparison.Ordinal);

            // JSON report check
            var (jsonExit, jsonOut, jsonErr) = await RunToolAsync("analyze", slnxPath, "--perf", "--json");
            Assert.Equal(0, jsonExit);
            Assert.Equal("", jsonErr);

            using var doc = JsonDocument.Parse(jsonOut);
            var root = doc.RootElement;
            var summary = root.GetProperty("summary");
            Assert.Equal(2, summary.GetProperty("projectsScanned").GetInt32());
            Assert.Equal(2, summary.GetProperty("xamlFilesScanned").GetInt32());
            Assert.Equal(2, summary.GetProperty("filesWithFindings").GetInt32());
            Assert.Equal(5, summary.GetProperty("totalFindings").GetInt32());

            Assert.Equal(2, summary.GetProperty("bySeverity").GetProperty("High").GetInt32());
            Assert.Equal(2, summary.GetProperty("bySeverity").GetProperty("Medium").GetInt32());
            Assert.Equal(1, summary.GetProperty("bySeverity").GetProperty("Info").GetInt32());

            var byRule = summary.GetProperty("byRule");
            Assert.Equal(1, byRule.GetProperty("PERF001").GetInt32());
            Assert.Equal(1, byRule.GetProperty("PERF002").GetInt32());
            Assert.Equal(1, byRule.GetProperty("PERF003").GetInt32());
            Assert.Equal(1, byRule.GetProperty("PERF004").GetInt32());
            Assert.Equal(1, byRule.GetProperty("PERF005").GetInt32());

            var files = root.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(2, files.Length);
            Assert.Equal(4, files[0].GetProperty("totalFindings").GetInt32());
            Assert.Equal(1, files[1].GetProperty("totalFindings").GetInt32());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task CliUsageAndInvalidPerfArgumentsAreHandledCleanly()
    {
        var (helpExit, helpOut, _) = await RunToolAsync("--help");
        Assert.Equal(0, helpExit);
        Assert.Contains("--perf", helpOut, StringComparison.Ordinal);

        var (badExit, _, badErr) = await RunToolAsync("analyze", "--perf", "--unknown-flag");
        Assert.Equal(2, badExit);
        Assert.Contains("--perf", badErr, StringComparison.Ordinal);
    }

    private static string WriteWpfProject(string directory, string name)
    {
        var path = Path.Combine(directory, $"{name}.csproj");
        File.WriteAllText(path, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0-windows</TargetFramework>
                <UseWPF>true</UseWPF>
              </PropertyGroup>
            </Project>
            """);
        return path;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunToolAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["DOTNET_NOLOGO"] = "true";
        start.ArgumentList.Add(ToolDllPath.Value);
        foreach (var arg in arguments)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static string ResolveToolDllPath()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var toolProjectDir = Path.Combine(current.FullName, "src", "TypedXaml.Wpf.Tool");
            if (File.Exists(Path.Combine(toolProjectDir, "TypedXaml.Wpf.Tool.csproj")))
            {
#if DEBUG
                string[] configs = ["Debug", "Release"];
#else
                string[] configs = ["Release", "Debug"];
#endif
                foreach (var config in configs)
                {
                    var candidate = Path.Combine(toolProjectDir, "bin", config, "net8.0", "TypedXaml.Wpf.Tool.dll");
                    if (File.Exists(candidate))
                        return candidate;
                }
                throw new FileNotFoundException(
                    $"TypedXaml.Wpf.Tool.dll was not found under {Path.Combine(toolProjectDir, "bin")}. Build TypedXaml.Wpf.Tool first.");
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException($"Could not locate repository root from {AppContext.BaseDirectory}.");
    }
}
