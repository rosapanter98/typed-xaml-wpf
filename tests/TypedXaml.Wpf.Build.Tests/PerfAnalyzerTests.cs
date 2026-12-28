#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class PerfAnalyzerTests
{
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
    public async Task Perf001_ReportsRowVirtualizationAndPropertyElementsButIgnoresColumnOnlySettings()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <DataGrid EnableRowVirtualization="False" />
                <DataGrid><DataGrid.EnableRowVirtualization>False</DataGrid.EnableRowVirtualization></DataGrid>
                <DataGrid EnableColumnVirtualization="False" />
                <DataGrid EnableRowVirtualization="{Binding EnableRows}" />
                <ListView><VirtualizingStackPanel.IsVirtualizing>False</VirtualizingStackPanel.IsVirtualizing></ListView>
                <ListBox><VirtualizingPanel.IsVirtualizing>False</VirtualizingPanel.IsVirtualizing></ListBox>
                <ListView><ListBox.ItemsPanel><ItemsPanelTemplate><WrapPanel /></ItemsPanelTemplate></ListBox.ItemsPanel></ListView>
                <ItemsControl ItemsSource="{Binding Rows}" />
                <DataGrid EnableRowVirtualization="True">
                    <DataGrid.Style><Style TargetType="DataGrid">
                        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="False" />
                    </Style></DataGrid.Style>
                </DataGrid>
                <DataGrid EnableRowVirtualization="False" VirtualizingPanel.IsVirtualizing="True" />
            </Grid>
            """);

        Assert.Equal([2, 3, 6, 7, 8, 9, 15], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Equal("PERF001", f.GetProperty("ruleId").GetString()));
        Assert.Contains("EnableRowVirtualization", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Virtualize=", findings[5].GetProperty("suggestion").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_ResolvesConstantStyleFlagsAndRespectsLocalAndConditionalOverrides()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <Style TargetType="DataGrid"><Setter Property="EnableRowVirtualization" Value="False" /></Style>
                    <Style x:Key="Off" TargetType="ListBox">
                        <Setter Property="VirtualizingStackPanel.IsVirtualizing" Value="False" />
                    </Style>
                    <Style x:Key="Enabled" TargetType="ListBox" BasedOn="{StaticResource Off}">
                        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="True" />
                    </Style>
                    <Style x:Key="Conditional" TargetType="ListBox" BasedOn="{StaticResource Off}">
                        <Style.Triggers><Trigger Property="IsEnabled" Value="True">
                            <Setter Property="VirtualizingPanel.IsVirtualizing" Value="True" />
                        </Trigger></Style.Triggers>
                    </Style>
                    <Style TargetType="ListView"><Setter Property="ScrollViewer.CanContentScroll" Value="False" /></Style>
                </Grid.Resources>
                <DataGrid />
                <DataGrid EnableRowVirtualization="True" />
                <DataGrid Virtualize="True" />
                <ListBox Style="{StaticResource Off}" />
                <ListBox Style="{StaticResource Off}" VirtualizingPanel.IsVirtualizing="{Binding Allow}" />
                <ListBox Style="{StaticResource Enabled}" />
                <ListBox Style="{StaticResource Conditional}" />
                <ListView />
                <ListView ScrollViewer.CanContentScroll="True" />
            </Grid>
            """);

        Assert.Equal([18, 21, 25], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Contains("style", f.GetProperty("message").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perf001_ResolvesImplicitStyleTargetTypePropertyElement()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <Style>
                        <Style.TargetType>
                            <x:Type TypeName="ListBox" />
                        </Style.TargetType>
                        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="False" />
                    </Style>
                    <Style>
                        <Style.TargetType>ListView</Style.TargetType>
                        <Setter Property="ScrollViewer.CanContentScroll" Value="False" />
                    </Style>
                </Grid.Resources>
                <ListBox />
                <ListView />
            </Grid>
            """);

        Assert.Equal([15, 16], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f =>
        {
            Assert.Equal("PERF001", f.GetProperty("ruleId").GetString());
            Assert.Contains("style", f.GetProperty("message").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Perf001_CustomNamespaceStylePropertyElementDoesNotSuppressImplicitStyle()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:vendor="urn:custom">
                <Grid.Resources>
                    <Style TargetType="ListBox">
                        <Setter Property="VirtualizingPanel.IsVirtualizing" Value="False" />
                    </Style>
                </Grid.Resources>
                <ListBox>
                    <vendor:ListBox.Style><x:Null /></vendor:ListBox.Style>
                </ListBox>
                <ListBox>
                    <ListBox.Style><x:Null /></ListBox.Style>
                </ListBox>
            </Grid>
            """);

        var finding = Assert.Single(findings);
        Assert.Equal("PERF001", finding.GetProperty("ruleId").GetString());
        Assert.Equal(9, finding.GetProperty("line").GetInt32());
        Assert.Contains("style", finding.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_CustomNamespaceDataTemplateDoesNotSuppressDynamicItemsPanel()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:vendor="urn:custom">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Wrap"><WrapPanel /></ItemsPanelTemplate>
                    <vendor:DataTemplate x:Key="Card">
                        <ListBox ItemsPanel="{DynamicResource Wrap}" />
                    </vendor:DataTemplate>
                </Grid.Resources>
            </Grid>
            """);

        var finding = Assert.Single(findings);
        Assert.Equal("PERF001", finding.GetProperty("ruleId").GetString());
        Assert.Equal(7, finding.GetProperty("line").GetInt32());
        Assert.Contains("<WrapPanel>", finding.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PerfRules_UseXmlNamespacesForControlsPanelsAndNestedBindings()
    {
        var findings = await AnalyzeXamlAsync("""
            <p:Grid xmlns="urn:custom" xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:vendor="urn:custom">
                <p:Grid.Resources>
                    <p:ItemsPanelTemplate x:Key="Rows"><p:WrapPanel /></p:ItemsPanelTemplate>
                    <p:ItemsPanelTemplate x:Key="Other"><vendor:WrapPanel /></p:ItemsPanelTemplate>
                    <vendor:DataTemplate x:Key="OtherTemplate"><p:TextBlock Text="{p:Binding Ignored}" /></vendor:DataTemplate>
                </p:Grid.Resources>
                <vendor:ItemsControl ItemsSource="{p:Binding Rows}" />
                <p:ListBox ItemsPanel="{StaticResource Rows}" />
                <p:ListBox ItemsPanel="{p:StaticResource Other}" />
                <p:ListBox ItemsPanel="{p:StaticResource Rows}" />
                <p:ListBox><p:ListBox.ItemTemplate>
                    <p:DataTemplate>
                        <p:StackPanel>
                            <vendor:DataTrigger />
                            <vendor:DynamicResource />
                            <vendor:PriorityBinding />
                            <vendor:Binding />
                            <vendor:TextBlock Text="{vendor:Binding Name}" Tag="{vendor:DynamicResource Id}" />
                            <p:TextBlock Text="{vendor:Wrap Value={p:Binding Name}}" />
                            <p:TextBlock Text="{p:Binding Amount, Converter={p:StaticResource Money}}" />
                            <p:TextBlock Text="{p:DynamicResource Name}" />
                        </p:StackPanel>
                    </p:DataTemplate>
                </p:ListBox.ItemTemplate></p:ListBox>
            </p:Grid>
            """);

        Assert.Equal(["PERF001", "PERF005", "PERF004", "PERF003"],
            findings.Select(f => f.GetProperty("ruleId").GetString()!).ToArray());
        Assert.Equal([11, 20, 21, 22], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
    }

    [Fact]
    public async Task Perf004_NullConvertersArePlainBindingsAndFrameworkPrefixesCanBeRebound()
    {
        var findings = await AnalyzeXamlAsync("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:t="urn:typed-xaml">
                <StackPanel>
                    <TextBlock Text="{Binding Name, Converter={x:Null}}" />
                    <TextBlock><TextBlock.Text><Binding Path="Name"><Binding.Converter><x:Null /></Binding.Converter></Binding></TextBlock.Text></TextBlock>
                    <TextBlock Text="{t:Bind Name, Converter={StaticResource Money}}" />
                    <TextBlock xmlns:t="urn:other" Text="{t:Bind Name, Converter={StaticResource Money}}" />
                    <TextBlock xmlns:x="urn:other" Text="{Binding Name, Converter={x:Null}}" />
                </StackPanel>
            </DataTemplate>
            """);

        Assert.Equal(["PERF005", "PERF005", "PERF004", "PERF004"],
            findings.Select(f => f.GetProperty("ruleId").GetString()!).ToArray());
        Assert.Equal([4, 5, 6, 8], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
    }

    [Fact]
    public async Task Perf001_StaticItemsSourceSettersCountUnlessTheEffectiveSourceIsNull()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <Style x:Key="Rows" TargetType="ItemsControl">
                        <Setter Property="ItemsSource" Value="{Binding Rows}" />
                    </Style>
                </Grid.Resources>
                <ItemsControl Style="{StaticResource Rows}" />
                <ItemsControl Style="{StaticResource Rows}" ItemsSource="{x:Null}" />
                <ItemsControl><ItemsControl.ItemsSource><x:Null /></ItemsControl.ItemsSource></ItemsControl>
                <ItemsControl><ItemsControl.ItemsSource><Binding Path="Rows" /></ItemsControl.ItemsSource></ItemsControl>
            </Grid>
            """);

        Assert.Equal([7, 10], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Equal("PERF001", f.GetProperty("ruleId").GetString()));
    }

    [Fact]
    public async Task Perf005_HierarchicalTemplateItemsSourceUsesTheSameRulesForAttributeAndElementForms()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <TreeView ItemsSource="{Binding Roots}"><TreeView.ItemTemplate>
                    <HierarchicalDataTemplate ItemsSource="{Binding Children}"><TextBlock /></HierarchicalDataTemplate>
                </TreeView.ItemTemplate></TreeView>
                <TreeView ItemsSource="{Binding Roots}"><TreeView.ItemTemplate>
                    <HierarchicalDataTemplate>
                        <HierarchicalDataTemplate.ItemsSource><Binding Path="Children" /></HierarchicalDataTemplate.ItemsSource>
                        <TextBlock />
                    </HierarchicalDataTemplate>
                </TreeView.ItemTemplate></TreeView>
            </Grid>
            """);

        Assert.Equal([3, 7], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Equal("PERF005", f.GetProperty("ruleId").GetString()));
    }

    [Fact]
    public async Task Perf001_ResolvesNearestItemsPanelWithoutLeakingSiblingOrTemplateResources()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Outer"><WrapPanel /></ItemsPanelTemplate>
                    <ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>
                    <DataTemplate x:Key="Row">
                        <DataTemplate.Resources>
                            <ItemsPanelTemplate x:Key="Rows"><StackPanel /></ItemsPanelTemplate>
                        </DataTemplate.Resources>
                        <ListBox ItemsPanel="{StaticResource Rows}" />
                    </DataTemplate>
                </Grid.Resources>
                <StackPanel>
                    <StackPanel.Resources>
                        <ItemsPanelTemplate x:Key="Outer"><VirtualizingStackPanel /></ItemsPanelTemplate>
                        <ItemsPanelTemplate x:Key="Private"><WrapPanel /></ItemsPanelTemplate>
                    </StackPanel.Resources>
                    <ItemsControl ItemsSource="{Binding Rows}" ItemsPanel="{DynamicResource Outer}" />
                    <ListView ItemsPanel="{StaticResource Private}" />
                </StackPanel>
                <ItemsControl ItemsSource="{Binding Rows}" ItemsPanel="{DynamicResource Private}" />
                <ListBox ItemsPanel="{StaticResource Rows}" />
                <DataGrid ItemsPanel="{StaticResource ResourceKey=Outer}" />
                <ListView xmlns:tx="urn:typed-xaml" ItemsPanel="{tx:Resource Key='Outer'}" />
            </Grid>
            """);

        Assert.All(findings, f => Assert.Equal("PERF001", f.GetProperty("ruleId").GetString()));
        Assert.Equal([10, 19, 23, 24], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.Contains("<StackPanel>", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_StaticLookupUsesPriorResourcesWhileDynamicLookupSeesLocalOverrides()
    {
        const string local = """<ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>""";
        var findings = await AnalyzeXamlAsync($$"""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources><ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate></Grid.Resources>
                <ListBox ItemsPanel="{StaticResource Rows}">
                    <ListBox.Resources>{{local}}</ListBox.Resources>
                </ListBox>
                <ListBox ItemsPanel="{DynamicResource Rows}">
                    <ListBox.Resources>{{local}}</ListBox.Resources>
                </ListBox>
                <ListBox>
                    <ListBox.ItemsPanel><StaticResource ResourceKey="Rows" /></ListBox.ItemsPanel>
                    <ListBox.Resources>{{local}}</ListBox.Resources>
                </ListBox>
                <ListBox>
                    <ListBox.Resources>{{local}}</ListBox.Resources>
                    <ListBox.ItemsPanel><StaticResource ResourceKey="Rows" /></ListBox.ItemsPanel>
                </ListBox>
                <ListBox ItemsPanel="{StaticResource Rows}">
                    <ListBox.Resources><ResourceDictionary Source="Theme.xaml" /></ListBox.Resources>
                </ListBox>
            </Grid>
            """);

        Assert.Equal([4, 11, 18], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Contains("<WrapPanel>", f.GetProperty("message").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perf001_RespectsPrimaryAndMergedDictionaryPrecedenceAndUnknownSources()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary>
                                <ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>
                                <ItemsPanelTemplate x:Key="Cards"><WrapPanel /></ItemsPanelTemplate>
                                <ItemsPanelTemplate x:Key="External"><WrapPanel /></ItemsPanelTemplate>
                            </ResourceDictionary>
                            <ResourceDictionary Source="Theme.xaml" />
                            <ResourceDictionary>
                                <ItemsPanelTemplate x:Key="Rows"><StackPanel /></ItemsPanelTemplate>
                                <ItemsPanelTemplate x:Key="Cards"><WrapPanel /></ItemsPanelTemplate>
                            </ResourceDictionary>
                        </ResourceDictionary.MergedDictionaries>
                        <ItemsPanelTemplate x:Key="Cards"><VirtualizingStackPanel /></ItemsPanelTemplate>
                    </ResourceDictionary>
                </Grid.Resources>
                <ItemsControl ItemsSource="{Binding Rows}" ItemsPanel="{StaticResource Cards}" />
                <ListView ItemsPanel="{StaticResource Rows}" />
                <ItemsControl ItemsSource="{Binding Rows}" ItemsPanel="{StaticResource External}" />
                <ListBox>
                    <ListBox.ItemsPanel>
                        <StaticResource ResourceKey="Rows" />
                    </ListBox.ItemsPanel>
                </ListBox>
            </Grid>
            """);

        Assert.Equal([21, 25], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Contains("<StackPanel>", f.GetProperty("message").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perf001_StaticReferencesInsideDictionariesSeeOnlyEarlierEntriesAndMerges()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources><ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate></Grid.Resources>
                <StackPanel>
                    <StackPanel.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.MergedDictionaries>
                                <ResourceDictionary>
                                    <ListBox x:Key="Before" ItemsPanel="{StaticResource Rows}" />
                                    <ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>
                                </ResourceDictionary>
                                <ResourceDictionary>
                                    <ListBox x:Key="Middle" ItemsPanel="{StaticResource Rows}" />
                                </ResourceDictionary>
                                <ResourceDictionary>
                                    <ItemsPanelTemplate x:Key="Rows"><StackPanel /></ItemsPanelTemplate>
                                </ResourceDictionary>
                            </ResourceDictionary.MergedDictionaries>
                            <ListBox x:Key="After" ItemsPanel="{StaticResource Rows}" />
                            <ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>
                        </ResourceDictionary>
                    </StackPanel.Resources>
                    <ListBox ItemsPanel="{StaticResource Rows}" />
                </StackPanel>
            </Grid>
            """);

        Assert.Equal([9, 19], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.Contains("<WrapPanel>", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("<StackPanel>", findings[1].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_DynamicResourcesCheckControlAndStyleBeforeParentAndAllowTemplateOverrides()
    {
        const string local = """<ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate>""";
        var findings = await AnalyzeXamlAsync($$"""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate>
                    <Style TargetType="ListBox"><Style.Resources>{{local}}</Style.Resources></Style>
                    <Style TargetType="ListView" x:Key="Named"><Style.Resources>{{local}}</Style.Resources></Style>
                    <DataTemplate x:Key="Card"><DataGrid ItemsPanel="{DynamicResource Rows}" /></DataTemplate>
                </Grid.Resources>
                <ListBox ItemsPanel="{DynamicResource Rows}" />
                <ListView Style="{StaticResource Named}" ItemsPanel="{DynamicResource Rows}" />
                <DataGrid ItemsPanel="{DynamicResource Rows}">
                    <DataGrid.Style><Style TargetType="DataGrid"><Style.Resources>{{local}}</Style.Resources></Style></DataGrid.Style>
                </DataGrid>
                <ContentControl ContentTemplate="{StaticResource Card}" Content="Example">
                    <ContentControl.Resources>{{local}}</ContentControl.Resources>
                </ContentControl>
                <ListBox ItemsPanel="{StaticResource Rows}" />
                <ListBox ItemsPanel="{DynamicResource Rows}">
                    <ListBox.Resources><ItemsPanelTemplate x:Key="Rows"><StackPanel /></ItemsPanelTemplate></ListBox.Resources>
                </ListBox>
            </Grid>
            """);

        Assert.Equal("PERF003", findings[0].GetProperty("ruleId").GetString());
        var panels = findings.Where(f => f.GetProperty("ruleId").GetString() == "PERF001").ToArray();
        Assert.Equal([17, 18], panels.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.Contains("<WrapPanel>", panels[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("<StackPanel>", panels[1].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_DynamicReferencesFollowBaseAndAncestorStyleResources()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate>
                    <Style TargetType="ListBox" x:Key="Base">
                        <Style.Resources><ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate></Style.Resources>
                    </Style>
                    <Style TargetType="ListBox" x:Key="Derived" BasedOn="{StaticResource Base}" />
                    <Style TargetType="ListBox" x:Key="Override" BasedOn="{StaticResource Derived}">
                        <Style.Resources><ItemsPanelTemplate x:Key="Rows"><StackPanel /></ItemsPanelTemplate></Style.Resources>
                    </Style>
                </Grid.Resources>
                <ListBox Style="{StaticResource Derived}" ItemsPanel="{DynamicResource Rows}" />
                <ListBox Style="{StaticResource Override}" ItemsPanel="{DynamicResource Rows}" />
                <StackPanel>
                    <StackPanel.Style>
                        <Style TargetType="StackPanel">
                            <Style.Resources><ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate></Style.Resources>
                        </Style>
                    </StackPanel.Style>
                    <ListBox ItemsPanel="{DynamicResource Rows}" />
                    <ListBox ItemsPanel="{StaticResource Rows}" />
                </StackPanel>
            </Grid>
            """);

        Assert.Equal([14, 22], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.Contains("<StackPanel>", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("<WrapPanel>", findings[1].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_UsesUnconditionalPanelSettersAndPreservesLocalPrecedence()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Wrap"><WrapPanel /></ItemsPanelTemplate>
                    <ItemsPanelTemplate x:Key="Virtual"><VirtualizingStackPanel /></ItemsPanelTemplate>
                    <Style TargetType="ItemsControl"><Setter Property="ItemsPanel" Value="{StaticResource Virtual}" /></Style>
                    <Style TargetType="ListBox"><Setter Property="ItemsPanel" Value="{StaticResource Wrap}" /></Style>
                    <Style x:Key="Base" TargetType="ListBox"><Setter Property="ItemsPanel" Value="{StaticResource Wrap}" /></Style>
                    <Style x:Key="Named" TargetType="ListBox" BasedOn="{StaticResource Base}" />
                    <Style x:Key="Override" TargetType="ListBox" BasedOn="{StaticResource Named}">
                        <Setter Property="ItemsPanel" Value="{StaticResource Virtual}" />
                    </Style>
                </Grid.Resources>
                <ItemsControl ItemsSource="{Binding Rows}" />
                <ListBox />
                <ListBox Style="{StaticResource Named}" />
                <ListBox Style="{StaticResource Override}" />
                <ListBox ItemsPanel="{StaticResource Virtual}" />
                <ItemsControl Style="{x:Null}" ItemsSource="{Binding Rows}" />
                <ListView>
                    <ListView.Style>
                        <Style TargetType="ListView">
                            <Style.Setters>
                                <Setter xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Property=" ui:ItemsControl.ItemsPanel ">
                                    <Setter.Value><ItemsPanelTemplate><StackPanel /></ItemsPanelTemplate></Setter.Value>
                                </Setter>
                            </Style.Setters>
                        </Style>
                    </ListView.Style>
                </ListView>
            </Grid>
            """);

        Assert.Equal([15, 16, 19, 20], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.Contains("style", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("<WrapPanel>", findings[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("defaults", findings[2].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("<StackPanel>", findings[3].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf001_StaticSettersCaptureDeclarationResourcesAndDynamicSettersUseTheControl()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate>
                    <Style x:Key="Static" TargetType="ListBox">
                        <Setter><Setter.Property>ItemsPanel</Setter.Property><Setter.Value><StaticResource ResourceKey="Rows" /></Setter.Value></Setter>
                        <Style.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5" /></Trigger></Style.Triggers>
                    </Style>
                    <Style x:Key="Dynamic" TargetType="ListBox"><Setter Property="ItemsPanel" Value="{DynamicResource Rows}" /></Style>
                    <Style x:Key="Base" TargetType="ListBox">
                        <Style.Resources><ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate></Style.Resources>
                    </Style>
                    <Style x:Key="FromBase" TargetType="ListBox" BasedOn="{StaticResource Base}">
                        <Setter Property="ItemsPanel" Value="{StaticResource Rows}" />
                    </Style>
                </Grid.Resources>
                <StackPanel>
                    <StackPanel.Resources><ItemsPanelTemplate x:Key="Rows"><VirtualizingStackPanel /></ItemsPanelTemplate></StackPanel.Resources>
                    <ListBox Style="{StaticResource Static}" />
                    <ListBox Style="{StaticResource Dynamic}" />
                </StackPanel>
                <ListBox Style="{StaticResource Dynamic}" />
                <ListBox Style="{StaticResource FromBase}" />
            </Grid>
            """);

        Assert.Equal([19, 22], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f => Assert.Contains("<WrapPanel>", f.GetProperty("message").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perf001_LeavesConditionalAmbiguousAndExternalPanelSettersUnclassified()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="Rows"><WrapPanel /></ItemsPanelTemplate>
                    <Style x:Key="Conditional" TargetType="ItemsControl">
                        <Style.Triggers>
                            <DataTrigger Binding="{Binding Wrap}" Value="True">
                                <Setter Property="ItemsPanel" Value="{StaticResource Rows}" />
                            </DataTrigger>
                        </Style.Triggers>
                    </Style>
                    <Style TargetType="ItemsControl" BasedOn="{StaticResource Conditional}">
                        <Setter Property="ItemsPanel" Value="{StaticResource Rows}" />
                    </Style>
                    <Style x:Key="Duplicate" TargetType="ListBox">
                        <Setter Property="ItemsPanel" Value="{StaticResource Rows}" />
                        <Setter Property="ItemsPanel" Value="{StaticResource Rows}" />
                    </Style>
                    <Style x:Key="ExternalPanel" TargetType="ItemsControl">
                        <Setter Property="ItemsPanel" Value="{DynamicResource AppPanel}" />
                    </Style>
                </Grid.Resources>
                <ItemsControl ItemsSource="{Binding Rows}" />
                <ItemsControl Style="{StaticResource Conditional}" ItemsSource="{Binding Rows}" />
                <ItemsControl Style="{DynamicResource AppStyle}" ItemsSource="{Binding Rows}" />
                <ItemsControl Style="{StaticResource ExternalPanel}" ItemsSource="{Binding Rows}" />
                <ListBox Style="{StaticResource Duplicate}" />
            </Grid>
            """);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task Perf001_ResolvesAliasesEscapedAndTypeKeysAndIgnoresDesignerAttributes()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:preview="http://schemas.microsoft.com/expression/blend/2008"
                  xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="preview">
                <Grid.Resources>
                    <ItemsPanelTemplate x:Key="{}Rows"><WrapPanel /></ItemsPanelTemplate>
                    <StaticResource x:Key="Alias" ResourceKey="Rows" />
                    <ItemsPanelTemplate x:Key="A,B"><StackPanel /></ItemsPanelTemplate>
                    <ItemsPanelTemplate xmlns:ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                        x:Key="{x:Type ui:TextBlock}"><WrapPanel /></ItemsPanelTemplate>
                    <ItemsPanelTemplate x:Key="Virtual"><VirtualizingStackPanel /></ItemsPanelTemplate>
                </Grid.Resources>
                <ListBox ItemsPanel="{StaticResource Alias}" />
                <ListBox ItemsPanel="{StaticResource A\,B}" />
                <ListBox ItemsPanel="{StaticResource {x:Type TextBlock}}" />
                <ListBox preview:ItemsPanel="{StaticResource Rows}" ItemsPanel="{StaticResource Virtual}" />
                <ItemsControl preview:ItemsSource="{Binding Rows}" />
            </Grid>
            """);

        Assert.Equal([13, 14, 15], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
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
    public async Task Perf004_FlagsPriorityBindingOncePerCompositeOnlyInsideTemplates()
    {
        var findings = await AnalyzeXamlAsync("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <DataTemplate x:Key="Row">
                        <StackPanel>
                            <TextBlock>
                                <TextBlock.Text>
                                    <PriorityBinding>
                                        <Binding Path="Live" IsAsync="True" />
                                        <Binding Path="Cached" />
                                    </PriorityBinding>
                                </TextBlock.Text>
                            </TextBlock>
                            <TextBlock>
                                <TextBlock.Text>
                                    <PriorityBinding>
                                        <PriorityBinding.Bindings>
                                            <Binding Path="Cached" />
                                        </PriorityBinding.Bindings>
                                    </PriorityBinding>
                                </TextBlock.Text>
                            </TextBlock>
                            <TextBlock Text="{PriorityBinding FallbackValue=Loading}" />
                            <TextBlock Text="{PriorityBindingExtension}" />
                            <TextBlock Text="{PriorityBinding {Binding Live}, {Binding Cached}}" />
                        </StackPanel>
                    </DataTemplate>
                </Grid.Resources>
                <TextBlock Text="{PriorityBinding}" />
            </Grid>
            """);

        Assert.Equal([8, 16, 23, 24, 25], findings.Select(f => f.GetProperty("line").GetInt32()).ToArray());
        Assert.All(findings, f =>
        {
            Assert.Equal("PERF004", f.GetProperty("ruleId").GetString());
            Assert.Contains("PriorityBinding", f.GetProperty("message").GetString(), StringComparison.Ordinal);
        });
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
    public async Task SolutionAudit_HonorsInheritedWpfDefaultsAndExplicitPageSelection()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-pages-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Directory.Build.props"),
                """<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>""");
            var solution = Path.Combine(dir.FullName, "Pages.slnx");
            File.WriteAllText(solution, """
                <Solution>
                    <Project Path="Default/Default.csproj" />
                    <Project Path="Library/Library.csproj" />
                    <Project Path="Explicit/Explicit.csproj" />
                </Solution>
                """);
            AddProject("Default", """<ItemGroup><Page Remove="Ignored.xaml" /></ItemGroup>""");
            AddProject("Library", "<PropertyGroup><UseWPF>false</UseWPF></PropertyGroup>");
            AddProject("Explicit", """
                <PropertyGroup><EnableDefaultPageItems>false</EnableDefaultPageItems></PropertyGroup>
                <ItemGroup><Page Include="Explicit.xaml" /></ItemGroup>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", solution, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);
            using var doc = JsonDocument.Parse(stdout);
            var summary = doc.RootElement.GetProperty("summary");
            Assert.Equal(2, summary.GetProperty("projectsScanned").GetInt32());
            Assert.Equal(2, summary.GetProperty("xamlFilesScanned").GetInt32());
            Assert.Equal(["Default.xaml", "Explicit.xaml"], doc.RootElement.GetProperty("findings")
                .EnumerateArray().Select(f => Path.GetFileName(f.GetProperty("file").GetString()!)).ToArray());

            void AddProject(string name, string settings)
            {
                var folder = dir.CreateSubdirectory(name).FullName;
                File.WriteAllText(Path.Combine(folder, name + ".csproj"),
                    $"""<Project Sdk="Microsoft.NET.Sdk">{settings}</Project>""");
                foreach (var file in new[] { name + ".xaml", "Ignored.xaml" })
                    File.WriteAllText(Path.Combine(folder, file), """<ItemsControl ItemsSource="{Binding Rows}" />""");
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task SolutionAudit_RespectsInheritedPageDefaultsExclusionsAndApplicationItems()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-excludes-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "Directory.Build.props"), """
                <Project><PropertyGroup>
                    <UseWPF>true</UseWPF>
                    <EnableDefaultPageItems>false</EnableDefaultPageItems>
                </PropertyGroup></Project>
                """);
            var solution = Path.Combine(dir.FullName, "Pages.slnx");
            File.WriteAllText(solution, """
                <Solution>
                    <Project Path="Explicit/Explicit.csproj" />
                    <Project Path="Default/Default.csproj" />
                    <Project Path="Removed/Removed.csproj" />
                </Solution>
                """);
            AddProject("Explicit", """
                <ItemGroup>
                    <Page Include=".\Views\*.xaml" Exclude="Views\Ignore*.xaml;Views\Image.xaml" />
                    <Page Include="Views\Image.xaml" />
                </ItemGroup>
                """);
            AddProject("Default", """
                <PropertyGroup>
                    <EnableDefaultPageItems>true</EnableDefaultPageItems>
                    <DefaultItemExcludes>$(DefaultItemExcludes);Views\Ignore*.xaml</DefaultItemExcludes>
                </PropertyGroup>
                <ItemGroup>
                    <Page Remove=".\Views\Skip*.xaml" />
                    <Page Remove="Views\Orders.xaml" Condition="false" />
                    <Resource Include="Views\Image.xaml" />
                    <Content Include="Views\Help.xaml" />
                </ItemGroup>
                <Target Name="Unused"><ItemGroup><Page Remove="Views\Orders.xaml" /></ItemGroup></Target>
                """);
            AddProject("Removed", """
                <PropertyGroup><EnableDefaultPageItems>true</EnableDefaultPageItems></PropertyGroup>
                <ItemGroup><Page Remove="**\*.xaml" /></ItemGroup>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", solution, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);
            using var doc = JsonDocument.Parse(stdout);
            Assert.Equal(["Default/App.xaml", "Default/Other.xaml", "Default/Views/Orders.xaml", "Explicit/App.xaml",
                "Explicit/Views/Help.xaml", "Explicit/Views/Image.xaml", "Explicit/Views/Orders.xaml",
                "Explicit/Views/Skip.xaml", "Removed/App.xaml"],
                doc.RootElement.GetProperty("findings").EnumerateArray()
                    .Select(f => Path.GetRelativePath(dir.FullName, f.GetProperty("file").GetString()!).Replace('\\', '/')).ToArray());

            void AddProject(string name, string settings)
            {
                var folder = dir.CreateSubdirectory(name);
                File.WriteAllText(Path.Combine(folder.FullName, name + ".csproj"),
                    $"""<Project Sdk="Microsoft.NET.Sdk">{settings}</Project>""");
                var views = folder.CreateSubdirectory("Views");
                foreach (var file in new[] { "Image", "Help", "Orders", "Ignore", "Skip" })
                    File.WriteAllText(Path.Combine(views.FullName, file + ".xaml"), """<ItemsControl ItemsSource="{Binding Rows}" />""");
                File.WriteAllText(Path.Combine(folder.FullName, "App.xaml"),
                    """<Application><Application.Resources><ItemsControl ItemsSource="{Binding Rows}" /></Application.Resources></Application>""");
                File.WriteAllText(Path.Combine(folder.FullName, "Other.xaml"),
                    """<ItemsControl ItemsSource="{Binding Rows}" />""");
            }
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

            // A non-WPF SDK project can contain unrelated XAML. It has no default Page glob.
            File.WriteAllText(Path.Combine(libDir.FullName, "Ignored.xaml"),
                """<ItemsControl ItemsSource="{Binding Rows}" />""");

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
            Assert.Contains("PERF004 [Medium] MultiBinding, PriorityBinding or IValueConverter inside DataTemplate: 1", textOut, StringComparison.Ordinal);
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

    [Fact]
    public async Task PerfFix_PreviewLeavesFilesUntouchedAndReportsProposedFixes()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-fix-preview-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "PerfFixPreviewApp");
            var xamlPath = Path.Combine(dir.FullName, "MainWindow.xaml");
            var originalContent = """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml"
                        xmlns:vm="clr-namespace:Demo">
                    <StackPanel>
                        <ListBox ScrollViewer.CanContentScroll="False" ItemsSource="{Bind Items}" />
                        <ListBox ItemsSource="{Bind Orders}">
                            <ListBox.ItemTemplate>
                                <DataTemplate x:DataType="vm:OrderVm">
                                    <TextBlock Text="{Binding Customer}" />
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </StackPanel>
                </Window>
                """;
            File.WriteAllText(xamlPath, originalContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            var originalBytes = File.ReadAllBytes(xamlPath);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", project, "--perf", "--fix");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            // Preview must NEVER modify files on disk.
            Assert.Equal(originalBytes, File.ReadAllBytes(xamlPath));

            Assert.Contains("Proposed fixes (preview):", stdout, StringComparison.Ordinal);
            Assert.Contains($"{xamlPath}(6,18) PERF001:", stdout, StringComparison.Ordinal);
            Assert.Contains("ScrollViewer.CanContentScroll=\"False\" -> ScrollViewer.CanContentScroll=\"True\"", stdout, StringComparison.Ordinal);
            Assert.Contains($"{xamlPath}(10,32) PERF005: {{Binding Customer}} -> {{tx:Bind Customer}}", stdout, StringComparison.Ordinal);
            Assert.Contains("Run with --apply to write 2 fix(es).", stdout, StringComparison.Ordinal);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_AppliesLocalFlagsAndTypedBindingsWhilePreservingFileFormatting()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-fix-apply-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "PerfFixApplyApp");

            // File 1: UTF-8 WITH BOM, CRLF line endings, explicit xmlns:tx="urn:typed-xaml"
            var withPrefixPath = Path.Combine(dir.FullName, "WithPrefix.xaml");
            var withPrefixSource = string.Join("\r\n",
                """<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" """,
                """        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" """,
                """        xmlns:tx="urn:typed-xaml" """,
                """        xmlns:vm="clr-namespace:Demo">""",
                """    <!-- preserve formatting -->""",
                """    <StackPanel>""",
                """        <ListBox ItemsSource="{Bind Rows}" VirtualizingPanel.IsVirtualizing="False">""",
                """            <ListBox.ItemTemplate>""",
                """                <DataTemplate x:DataType="vm:RowVm">""",
                """                    <StackPanel>""",
                """                        <TextBlock Text="{Binding Name}" />""",
                """                        <TextBlock Text="{Binding Price, StringFormat=C}" />""",
                """                    </StackPanel>""",
                """                </DataTemplate>""",
                """            </ListBox.ItemTemplate>""",
                """        </ListBox>""",
                """        <TreeView ItemsSource="{Bind Roots}">""",
                """            <TreeView.ItemTemplate>""",
                """                <HierarchicalDataTemplate tx:Scope.DataType="vm:NodeVm" ItemsSource="{Binding Children}">""",
                """                    <TextBlock Text="{Binding Label}" />""",
                """                </HierarchicalDataTemplate>""",
                """            </TreeView.ItemTemplate>""",
                """        </TreeView>""",
                """    </StackPanel>""",
                """</Window>""");
            File.WriteAllText(withPrefixPath, withPrefixSource, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            // File 2: UTF-8 WITHOUT BOM, LF line endings, no urn:typed-xaml prefix
            var implicitPath = Path.Combine(dir.FullName, "ImplicitView.xaml");
            var implicitSource = string.Join("\n",
                """<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" """,
                """             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" """,
                """             xmlns:vm="clr-namespace:Demo">""",
                """    <StackPanel>""",
                """        <DataGrid ItemsSource="{Bind Tags}" EnableRowVirtualization="False" />""",
                """        <ListBox ItemsSource="{Bind Cards}">""",
                """            <ListBox.ItemTemplate>""",
                """                <DataTemplate DataType="{x:Type vm:TagVm}">""",
                """                    <TextBlock Text="{Binding Text}" />""",
                """                </DataTemplate>""",
                """            </ListBox.ItemTemplate>""",
                """        </ListBox>""",
                """    </StackPanel>""",
                """</UserControl>""");
            File.WriteAllText(implicitPath, implicitSource, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var (applyExit, applyOut, applyErr) = await RunToolAsync("analyze", project, "--perf", "--fix", "--apply");
            Assert.Equal(0, applyExit);
            Assert.Equal("", applyErr);
            Assert.Contains("Applied fixes:", applyOut, StringComparison.Ordinal);
            Assert.Contains("Applied 7 fix(es) in 2 file(s).", applyOut, StringComparison.Ordinal);

            // Verify BOM, line endings, comments, and edits on WithPrefix.xaml
            var withPrefixBytes = File.ReadAllBytes(withPrefixPath);
            Assert.True(withPrefixBytes.Length >= 3 && withPrefixBytes[0] == 0xEF && withPrefixBytes[1] == 0xBB && withPrefixBytes[2] == 0xBF);
            var withPrefixUpdated = Encoding.UTF8.GetString(withPrefixBytes, 3, withPrefixBytes.Length - 3);
            Assert.Contains("\r\n", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("<!-- preserve formatting -->", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("""<ListBox ItemsSource="{Bind Rows}" VirtualizingPanel.IsVirtualizing="True">""", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{tx:Bind Name}" />""", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{tx:Bind Price, StringFormat=C}" />""", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("""<HierarchicalDataTemplate tx:Scope.DataType="vm:NodeVm" ItemsSource="{tx:Bind Children}">""", withPrefixUpdated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{tx:Bind Label}" />""", withPrefixUpdated, StringComparison.Ordinal);

            // Verify no BOM, LF line endings, and edits on ImplicitView.xaml
            var implicitBytes = File.ReadAllBytes(implicitPath);
            Assert.False(implicitBytes.Length >= 3 && implicitBytes[0] == 0xEF && implicitBytes[1] == 0xBB && implicitBytes[2] == 0xBF);
            var implicitUpdated = Encoding.UTF8.GetString(implicitBytes);
            Assert.DoesNotContain("\r\n", implicitUpdated, StringComparison.Ordinal);
            Assert.Contains("""<DataGrid ItemsSource="{Bind Tags}" EnableRowVirtualization="True" />""", implicitUpdated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Bind Text}" />""", implicitUpdated, StringComparison.Ordinal);

            var (recheckExit, recheckOut, recheckErr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, recheckExit);
            Assert.Equal("", recheckErr);

            using var doc = JsonDocument.Parse(recheckOut);
            var summary = doc.RootElement.GetProperty("summary");
            Assert.Equal(0, summary.GetProperty("totalFindings").GetInt32());
            Assert.Equal(0, summary.GetProperty("byRule").GetProperty("PERF001").GetInt32());
            Assert.Equal(0, summary.GetProperty("byRule").GetProperty("PERF005").GetInt32());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_DoesNotAutoModifyUnsafeBindingsUntypedTemplatesOrExplicitItemsPanel()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-fix-unsafe-");
        try
        {
            var xamlPath = Path.Combine(dir.FullName, "UnsafeCases.xaml");
            File.WriteAllText(xamlPath, """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml"
                        xmlns:vm="clr-namespace:Demo">
                    <Window.Resources>
                        <ItemsPanelTemplate x:Key="Wrap"><WrapPanel /></ItemsPanelTemplate>
                        <DataTemplate x:Key="Typed" x:DataType="vm:ItemVm">
                            <StackPanel>
                                <TextBlock Text="{Binding Title, RelativeSource={RelativeSource AncestorType=Window}}" />
                                <TextBlock Text="{Binding Text, ElementName=SearchBox}" />
                                <TextBlock Text="{Binding GlobalName, Source={StaticResource AppInfo}}" />
                                <TextBlock Text="{Binding Amount, Converter={StaticResource Money}}" />
                                <TextBlock Text="{Binding Name, Converter={x:Null}}" />
                                <TextBlock Text="{Binding XPath=@Id}" />
                                <TextBlock Text="{Binding ., BindsDirectlyToSource=True}" />
                                <TextBlock Text="{Binding SafeProp}" />
                            </StackPanel>
                        </DataTemplate>
                        <DataTemplate x:Key="Untyped">
                            <TextBlock Text="{Binding UntypedProp}" />
                        </DataTemplate>
                        <DataTemplate x:Key="Nested" x:DataType="vm:OuterVm">
                            <ItemsControl ItemsSource="{Binding SubRows}">
                                <ItemsControl.ItemTemplate>
                                    <DataTemplate>
                                        <TextBlock Text="{Binding InnerUntyped}" />
                                    </DataTemplate>
                                </ItemsControl.ItemTemplate>
                            </ItemsControl>
                        </DataTemplate>
                    </Window.Resources>
                    <StackPanel>
                        <ItemsControl ItemsSource="{Bind ManualPanel}" ItemsPanel="{StaticResource Wrap}" />
                        <ItemsControl ItemsSource="{Bind Disabled}" Virtualize="False" />
                    </StackPanel>
                </Window>
                """);

            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", xamlPath, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);

            using var doc = JsonDocument.Parse(stdout);
            var fixes = doc.RootElement.GetProperty("fixes").EnumerateArray().ToArray();
            Assert.Equal(2, fixes.Length);
            Assert.Equal(["PERF005", "PERF005"], fixes.Select(f => f.GetProperty("ruleId").GetString()!).ToArray());
            Assert.All(fixes, f => Assert.True(f.GetProperty("applied").GetBoolean()));

            var updated = File.ReadAllText(xamlPath);
            // The binding is independent of the ItemsControl, which has no virtualization preset.
            Assert.Contains("""<TextBlock Text="{tx:Bind SafeProp}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<ItemsControl ItemsSource="{tx:Bind SubRows}">""", updated, StringComparison.Ordinal);

            // Unsafe bindings and untyped templates MUST remain untouched
            Assert.Contains("""<TextBlock Text="{Binding Title, RelativeSource={RelativeSource AncestorType=Window}}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding Text, ElementName=SearchBox}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding GlobalName, Source={StaticResource AppInfo}}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding Amount, Converter={StaticResource Money}}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding Name, Converter={x:Null}}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding XPath=@Id}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding ., BindsDirectlyToSource=True}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding UntypedProp}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<TextBlock Text="{Binding InnerUntyped}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<ItemsControl ItemsSource="{Bind ManualPanel}" ItemsPanel="{StaticResource Wrap}" />""", updated, StringComparison.Ordinal);
            Assert.Contains("""<ItemsControl ItemsSource="{Bind Disabled}" Virtualize="False" />""", updated, StringComparison.Ordinal);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_JsonOutputIncludesFixesArrayAndPreservesBackwardCompatibleSchema()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-fix-json-");
        try
        {
            var project = WriteWpfProject(dir.FullName, "PerfFixJsonApp");
            var xamlPath = Path.Combine(dir.FullName, "View.xaml");
            var original = """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml"
                        xmlns:vm="clr-namespace:Demo">
                    <ListView VirtualizingStackPanel.IsVirtualizing="False" ItemsSource="{Bind Rows}">
                        <ListView.ItemTemplate>
                            <DataTemplate x:DataType="vm:RowVm">
                                <TextBlock Text="{Binding Title}" />
                            </DataTemplate>
                        </ListView.ItemTemplate>
                    </ListView>
                </Window>
                """;
            File.WriteAllText(xamlPath, original);

            // Without --fix, JSON keeps exact backward-compatible schema without "fixes"
            var (baseExit, baseOut, baseErr) = await RunToolAsync("analyze", project, "--perf", "--json");
            Assert.Equal(0, baseExit);
            Assert.Equal("", baseErr);
            using (var baseDoc = JsonDocument.Parse(baseOut))
            {
                Assert.False(baseDoc.RootElement.TryGetProperty("fixes", out _));
            }

            // With --perf --fix --json (preview): valid JSON with fixes array, applied == false, file untouched
            var (previewExit, previewOut, previewErr) = await RunToolAsync("analyze", project, "--perf", "--fix", "--json");
            Assert.Equal(0, previewExit);
            Assert.Equal("", previewErr);
            Assert.Equal(original, File.ReadAllText(xamlPath));

            using (var previewDoc = JsonDocument.Parse(previewOut))
            {
                var root = previewDoc.RootElement;
                Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
                Assert.Equal("perf", root.GetProperty("mode").GetString());
                Assert.Equal(2, root.GetProperty("summary").GetProperty("totalFindings").GetInt32());
                Assert.Single(root.GetProperty("files").EnumerateArray());
                Assert.Equal(2, root.GetProperty("findings").GetArrayLength());

                var fixes = root.GetProperty("fixes").EnumerateArray().ToArray();
                Assert.Equal(2, fixes.Length);

                Assert.Equal("PERF001", fixes[0].GetProperty("ruleId").GetString());
                Assert.Equal(xamlPath, fixes[0].GetProperty("filePath").GetString(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(5, fixes[0].GetProperty("line").GetInt32());
                Assert.True(fixes[0].GetProperty("column").GetInt32() >= 1);
                Assert.Equal("VirtualizingStackPanel.IsVirtualizing=\"False\"", fixes[0].GetProperty("before").GetString());
                Assert.Contains("VirtualizingStackPanel.IsVirtualizing=\"True\"", fixes[0].GetProperty("after").GetString(), StringComparison.Ordinal);
                Assert.False(fixes[0].GetProperty("applied").GetBoolean());

                Assert.Equal("PERF005", fixes[1].GetProperty("ruleId").GetString());
                Assert.Equal(xamlPath, fixes[1].GetProperty("filePath").GetString(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(8, fixes[1].GetProperty("line").GetInt32());
                Assert.True(fixes[1].GetProperty("column").GetInt32() >= 1);
                Assert.Equal("{Binding Title}", fixes[1].GetProperty("before").GetString());
                Assert.Equal("{tx:Bind Title}", fixes[1].GetProperty("after").GetString());
                Assert.False(fixes[1].GetProperty("applied").GetBoolean());
            }

            // With --perf --fix --apply --json: applied == true and file updated
            var (applyExit, applyOut, applyErr) = await RunToolAsync("analyze", project, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, applyExit);
            Assert.Equal("", applyErr);

            using (var applyDoc = JsonDocument.Parse(applyOut))
            {
                var fixes = applyDoc.RootElement.GetProperty("fixes").EnumerateArray().ToArray();
                Assert.Equal(2, fixes.Length);
                Assert.All(fixes, f => Assert.True(f.GetProperty("applied").GetBoolean()));
            }
            Assert.Contains("VirtualizingStackPanel.IsVirtualizing=\"True\"", File.ReadAllText(xamlPath), StringComparison.Ordinal);
            Assert.Contains("{tx:Bind Title}", File.ReadAllText(xamlPath), StringComparison.Ordinal);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_LeavesPanelChoiceConflictingFlagsAndSharedSettingsForReview()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-panels-");
        try
        {
            var file = Path.Combine(dir.FullName, "View.xaml");
            const string original = """
                <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:tx="urn:typed-xaml">
                    <ItemsControl ItemsSource="{Binding Rows}" />
                    <ItemsControl ScrollViewer.CanContentScroll="False" />
                    <ListBox ItemsPanel="{StaticResource Wrap}" VirtualizingPanel.IsVirtualizing="False" />
                    <ListView ScrollViewer.CanContentScroll="False" tx:Items.Virtualize="False" />
                    <ListBox ScrollViewer.CanContentScroll="False" VirtualizingPanel.IsVirtualizing="True" />
                    <DataGrid EnableRowVirtualization="False" VirtualizingPanel.IsVirtualizing="{Binding Enabled}" />
                    <ListBox><ListBox.Style><Style TargetType="ListBox">
                        <Setter Property="ScrollViewer.CanContentScroll" Value="False" />
                    </Style></ListBox.Style></ListBox>
                    <DataGrid EnableColumnVirtualization="False" />
                </StackPanel>
                """;
            File.WriteAllText(file, original);
            var (code, output, error) = await RunToolAsync("analyze", file, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, code);
            Assert.Equal("", error);
            using var report = JsonDocument.Parse(output);
            Assert.NotEmpty(report.RootElement.GetProperty("findings").EnumerateArray());
            Assert.Empty(report.RootElement.GetProperty("fixes").EnumerateArray());
            Assert.Equal(original, File.ReadAllText(file));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_RequiresTypedUseAndKeepsWpfBindingContracts()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-scopes-");
        try
        {
            var file = Path.Combine(dir.FullName, "View.xaml");
            const string original = """
                <Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:local="clr-namespace:Demo" xmlns:t="urn:typed-xaml">
                    <Window.Resources>
                        <DataTemplate DataType="{x:Type local:StockRow}">
                            <TextBlock Text="{Binding StockName}" />
                        </DataTemplate>
                        <DataTemplate DataType="item">
                            <TextBlock Text="{Binding XmlName}" />
                        </DataTemplate>
                        <DataTemplate x:Key="Typed" t:Scope.DataType="local:Row">
                            <StackPanel>
                                <TextBlock Text="{Binding}" />
                                <TextBlock Text="{Binding .}" />
                                <TextBlock Text="{Binding /Name}" />
                                <TextBlock Text="{Binding Children[0].Name}" />
                                <TextBlock Text="{Binding Name, Mode=TwoWay}" />
                                <TextBlock Text="{Binding Price, IsAsync=True}" />
                                <TextBlock Text="{Binding Name, TargetNullValue=unknown}" />
                                <TextBox Text="{Binding Name}" />
                                <ListBox SelectedItem="{Binding Choice}" />
                                <TextBlock><TextBlock.Style><Style TargetType="TextBlock">
                                    <Setter Property="Text" Value="{Binding SetterText}" />
                                </Style></TextBlock.Style></TextBlock>
                                <StackPanel DataContext="{Binding Child}">
                                    <TextBlock Text="{Binding ChildText}" />
                                </StackPanel>
                                <TextBlock Text="{Binding Path=Customer.Name, Mode=OneWay}" />
                            </StackPanel>
                        </DataTemplate>
                    </Window.Resources>
                </Window>
                """;
            File.WriteAllText(file, original);
            var (code, output, error) = await RunToolAsync("analyze", file, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, code);
            Assert.Equal("", error);
            using var report = JsonDocument.Parse(output);
            Assert.Single(report.RootElement.GetProperty("fixes").EnumerateArray());
            Assert.Equal(original.Replace("{Binding Path=Customer.Name", "{t:Bind Path=Customer.Name"), File.ReadAllText(file));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_NoImplicitExtensionOrDefaultModeAssumptions()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-options-");
        try
        {
            var implicitPath = Path.Combine(dir.FullName, "ExplicitOnly.xaml");
            var defaultsPath = Path.Combine(dir.FullName, "DefaultMode.xaml");
            const string noAlias = """
                <ListBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:vm="clr-namespace:Demo">
                    <ListBox.ItemTemplate>
                        <DataTemplate x:DataType="vm:Row"><TextBlock Text="{Binding Name}" /></DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                """;
            const string defaults = """
                <ListBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:tx="urn:typed-xaml" xmlns:vm="clr-namespace:Demo"
                         tx:Scope.DefaultBindMode="OneTime">
                    <ListBox.ItemTemplate>
                        <DataTemplate tx:Scope.DataType="vm:Row"><TextBlock Text="{Binding Name}" /></DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                """;
            File.WriteAllText(implicitPath, noAlias);
            File.WriteAllText(defaultsPath, defaults);
            var (code, output, error) = await RunToolAsync("analyze", dir.FullName, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, code);
            Assert.Equal("", error);
            using var report = JsonDocument.Parse(output);
            Assert.Equal(2, report.RootElement.GetProperty("findings").GetArrayLength());
            Assert.Empty(report.RootElement.GetProperty("fixes").EnumerateArray());
            Assert.Equal(noAlias, File.ReadAllText(implicitPath));
            Assert.Equal(defaults, File.ReadAllText(defaultsPath));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_ReportsExternalPagesWithoutEditingAndAbortsOnMalformedInput()
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-linked-");
        try
        {
            var app = dir.CreateSubdirectory("App");
            var project = Path.Combine(app.FullName, "App.csproj");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>
                    <ItemGroup><Page Include="../Shared.xaml" Link="Shared.xaml" /></ItemGroup>
                </Project>
                """);
            var shared = Path.Combine(dir.FullName, "Shared.xaml");
            var local = Path.Combine(app.FullName, "A.xaml");
            const string original = "<ListBox ScrollViewer.CanContentScroll='False' />";
            File.WriteAllText(shared, original);
            File.WriteAllText(local, original);
            var malformed = Path.Combine(app.FullName, "B.xaml");
            File.WriteAllText(malformed, "<Window");
            var (failed, _, message) = await RunToolAsync("analyze", project, "--perf", "--fix", "--apply");
            Assert.Equal(1, failed);
            Assert.Contains(malformed, message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, File.ReadAllText(local));
            Assert.Equal(original, File.ReadAllText(shared));
            File.WriteAllText(malformed, "<Window />");
            var (code, output, error) = await RunToolAsync("analyze", project, "--perf", "--fix", "--apply", "--json");
            Assert.Equal(0, code);
            Assert.Equal("", error);
            using var report = JsonDocument.Parse(output);
            Assert.Equal(2, report.RootElement.GetProperty("findings").GetArrayLength());
            Assert.Single(report.RootElement.GetProperty("fixes").EnumerateArray());
            Assert.Equal(original, File.ReadAllText(shared));
            Assert.Equal("<ListBox ScrollViewer.CanContentScroll='True' />", File.ReadAllText(local));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_FailedSecondWriteRollsBackFirstFileAndRetainsExactSourceBytes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-rollback-");
        try
        {
            var first = Path.Combine(dir.FullName, "A.xaml");
            var second = Path.Combine(dir.FullName, "B.xaml");
            File.WriteAllText(first, "<DataGrid EnableRowVirtualization='False' />\r\n", Encoding.Unicode);
            File.WriteAllText(second, "<ListBox ScrollViewer.CanContentScroll='False' />\n");
            var originalFirst = File.ReadAllBytes(first);
            var originalSecond = File.ReadAllBytes(second);
            using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var (exit, _, error) = await RunToolAsync("analyze", dir.FullName, "--perf", "--fix", "--apply");
                Assert.Equal(1, exit);
                Assert.Contains(second, error, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal(originalFirst, File.ReadAllBytes(first));
            Assert.Equal(originalSecond, File.ReadAllBytes(second));
            Assert.Empty(dir.EnumerateFiles(".typed-xaml-*"));
            var (success, _, _) = await RunToolAsync("analyze", dir.FullName, "--perf", "--fix", "--apply");
            Assert.Equal(0, success);
            Assert.Equal("<DataGrid EnableRowVirtualization='True' />\r\n", File.ReadAllText(first));
            Assert.True(File.ReadAllBytes(first).AsSpan().StartsWith(Encoding.Unicode.GetPreamble()));
            Assert.Equal("<ListBox ScrollViewer.CanContentScroll='True' />\n", File.ReadAllText(second));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task PerfFix_RejectsApplyWithoutFixAndDocumentsFixInHelp()
    {
        var (badExit, _, badErr) = await RunToolAsync("analyze", "--perf", "--apply");
        Assert.Equal(2, badExit);
        Assert.Contains("--fix", badErr, StringComparison.Ordinal);

        var (helpExit, helpOut, _) = await RunToolAsync("--help");
        Assert.Equal(0, helpExit);
        Assert.Contains("--perf [--fix [--apply]] [--json]", helpOut, StringComparison.Ordinal);

        var (perfHelpExit, perfHelpOut, _) = await RunToolAsync("analyze", "--perf", "--help");
        Assert.Equal(0, perfHelpExit);
        Assert.Contains("--fix", perfHelpOut, StringComparison.Ordinal);
        Assert.Contains("--apply", perfHelpOut, StringComparison.Ordinal);
    }

    private static async Task<JsonElement[]> AnalyzeXamlAsync(string xaml)
    {
        var dir = Directory.CreateTempSubdirectory("typed-xaml-perf-");
        try
        {
            var file = Path.Combine(dir.FullName, "View.xaml");
            File.WriteAllText(file, xaml);
            var (exitCode, stdout, stderr) = await RunToolAsync("analyze", file, "--perf", "--json");
            Assert.Equal(0, exitCode);
            Assert.Equal("", stderr);
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.GetProperty("findings").EnumerateArray().Select(f => f.Clone()).ToArray();
        }
        finally { dir.Delete(recursive: true); }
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
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Tool.dll"));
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
}
