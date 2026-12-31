using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Core.Emission;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectDataTriggerTests
{
    private const string ProfileSymbol = "TYPEDXAML_WPF_BINDING_PROFILER";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trigger_signals_distinguish_possible_skips_from_actual_skips(bool active)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(BranchTemplate), true,
            "DEBUG", ProfileSymbol, active ? ActiveSymbol : "DEFAULT_BRANCHES");
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = model.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            int reads = row.OverdueReads;
            row.NotifyOverdue(true);
            Assert.Equal(active ? reads : reads + 1, (int)row.OverdueReads);
            var rules = ReadRules(assembly);
            Assert.False(rules[0].TryGetProperty("branchSignals", out _));
            Assert.Equal(active, rules[1].GetProperty("activeBranches").GetBoolean());
            Assert.Equal(1, rules[1].GetProperty("branchSignals").GetInt32());
            Assert.Equal(1, rules[1].GetProperty("skippedSignals").GetInt32());
            Assert.Equal(active ? 0 : 1, Counts(rules[1]).Notifications);
            row.Status = model.Loans[2].Status;
            var badge = (TextBlock)template.FindName("Badge", presenter);
            Assert.Equal(Colors.Red, ((SolidColorBrush)badge.Foreground).Color);
        });
    }

    [Theory]
    [InlineData("DEBUG")]
    [InlineData(ProfileSymbol)]
    public void Trigger_profiling_requires_both_debug_and_opt_in(string symbol)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(TemplateBody), true, symbol);
        var code = fixture.Result.GeneratedSource + fixture.Compilation.SyntaxTrees.Last();
        Assert.DoesNotContain("BindingProfiler", code);
        Assert.DoesNotContain("profiledRow", code);
        Assert.DoesNotContain("compareMatch", code);
        Assert.DoesNotContain("direct-trigger", code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trigger_profile_counts_authored_rules_across_shared_reads_worker_bursts_and_recycling(bool shared)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(TemplateBody), true,
            "DEBUG", ProfileSymbol, shared ? WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol : "DEFAULT_QUEUE");
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            void Check(TriggerCounts single, TriggerCounts multi, Color color)
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(color, ((SolidColorBrush)label.Foreground).Color);
                var rules = ReadRules(asm);
                Assert.Equal(2, rules.Length);
                Assert.Equal(single, Counts(rules[0]));
                Assert.Equal(multi, Counts(rules[1]));
            }

            // An initial match requires a write but does not constitute a transition.
            Check(new(0, 1, 1, 0), new(0, 1, 0, 0), Colors.Red);
            var sites = ReadRules(asm);
            Assert.Equal("IsOverdue", sites[0].GetProperty("member").GetString());
            Assert.Equal("IsOverdue, IsArchived, Status", sites[1].GetProperty("member").GetString());
            Assert.Equal("DataTrigger.Foreground", sites[0].GetProperty("target").GetString());
            Assert.Equal("MultiDataTrigger.Foreground,Opacity", sites[1].GetProperty("target").GetString());
            for (var index = 0; index < sites.Length; index++)
            {
                var line = sites[index].GetProperty("line").GetInt32();
                var column = sites[index].GetProperty("column").GetInt32();
                Assert.StartsWith(index == 0 ? "DataTrigger " : "MultiDataTrigger>",
                    fixture.Input.Text.Split('\n')[line - 1][(column - 1)..], StringComparison.Ordinal);
            }

            dynamic urgent = Enum.Parse(asm.GetType("NativePrepareFixture.LoanStatus", true)!, "Urgent");
            row.Status = urgent;
            row.Title = "unrelated";
            Check(new(0, 1, 1, 0), new(1, 2, 1, 1), Colors.Purple);
            int reads = row.OverdueReads;
            Task.Run(() =>
            {
                row.IsOverdue = true;
                row.IsArchived = true;
                row.Status = urgent;
                row.Title = "still unrelated";
            }).GetAwaiter().GetResult();
            Check(new(1, 2, 1, 0), new(2, 3, 2, 2), Colors.Red);
            Assert.Equal(reads + 1, (int)row.OverdueReads);

            // A throwing getter is shared. Each affected rule fails once.
            row.ThrowOnOverdueRead = true;
            row.RaiseAll();
            Check(new(2, 3, 2, 1, 1), new(3, 4, 2, 2, 1), Colors.Black);
            Assert.Equal(reads + 2, (int)row.OverdueReads);
            row.ThrowOnOverdueRead = false;
            row.NotifyOverdue(true);
            Check(new(3, 4, 3, 2, 1), new(4, 5, 2, 2, 1), Colors.Red);

            presenter.Content = vm.Loans[0];
            presenter.ApplyTemplate();
            row.IsOverdue = false;
            Check(new(3, 5, 4, 2, 1), new(4, 6, 2, 2, 1), Colors.Black);
            vm.Loans[0].IsOverdue = true;
            Check(new(4, 6, 5, 3, 1), new(5, 7, 2, 2, 1), Colors.Red);
        });
    }

    [Fact]
    public void Trigger_profile_attributes_nested_notifications_to_the_inline_expression_and_redacts_literals()
    {
        var source = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Style.Triggers>
                                        <DataTrigger Binding="{= Customer?.Address?.Zip == 'PRIVATE-ZONE'}" Value="True">
                                            <Setter Property="FontWeight" Value="Bold" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        var fixture = DirectBindingTests.PrepareQueuedTargets(source, true, "DEBUG", ProfileSymbol);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InvoiceListVm", true)!)!;
            dynamic row = vm.Invoices[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            dynamic address = row.Customer.Address;
            address.Zip = "PRIVATE-ZONE";
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            row.Customer.Address = null;
            address.Zip = "ignored";
            Assert.Equal(FontWeights.Normal, label.FontWeight);
            var rule = Assert.Single(ReadRules(asm));
            Assert.Equal("expression", rule.GetProperty("member").GetString());
            Assert.DoesNotContain("PRIVATE-ZONE", rule.GetRawText());
            Assert.Equal(new TriggerCounts(2, 3, 2, 2), Counts(rule));
        });
    }

    [Fact]
    public void Trigger_only_view_tracks_each_comparison_of_a_single_source_even_after_a_queued_wildcard()
    {
        var source = PrepareDirect("""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock x:Name="StatusText" />
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{Bind IsOverdue}" Value="False">
                                <Setter TargetName="StatusText" Property="Foreground" Value="Green" />
                            </DataTrigger>
                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                <Setter TargetName="StatusText" Property="Foreground" Value="Red" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        var fixture = DirectBindingTests.PrepareQueuedTargets(source, true, "DEBUG", ProfileSymbol);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            Task.Run(() =>
            {
                row.RaiseAll();
                row.Title = "unrelated";
                row.IsOverdue = true;
            }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(2, (int)row.OverdueReads);
            var rules = ReadRules(asm, dispatcher =>
            {
                Assert.Equal(2, dispatcher.GetProperty("arrivals").GetInt32());
                Assert.Equal(1, dispatcher.GetProperty("merged").GetInt32());
            });
            Assert.Equal(2, rules.Length);
            Assert.Equal(new TriggerCounts(1, 2, 2, 1), Counts(rules[0]));
            Assert.Equal(new TriggerCounts(1, 2, 1, 1), Counts(rules[1]));
        });
    }

    private readonly record struct TriggerCounts(int Notifications, int Evaluations, int Writes, int Transitions, int Failures = 0);

    private static TriggerCounts Counts(JsonElement site) => new(site.GetProperty("notifications").GetInt32(),
        site.GetProperty("evaluations").GetInt32(), site.GetProperty("writes").GetInt32(),
        site.GetProperty("transitions").GetInt32(), site.GetProperty("failures").GetInt32());

    private static JsonElement[] ReadRules(Assembly asm, Action<JsonElement>? checkDispatcher = null)
    {
        var profiler = asm.GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler", true)!;
        var file = Path.GetTempFileName();
        try
        {
            profiler.GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [file]);
            using var report = JsonDocument.Parse(File.ReadAllText(file));
            checkDispatcher?.Invoke(report.RootElement.GetProperty("dispatcher"));
            return report.RootElement.GetProperty("bindings").EnumerateArray()
                .Where(site => site.GetProperty("engine").GetString() == "direct-trigger")
                .OrderBy(site => site.GetProperty("line").GetInt32()).Select(site => site.Clone()).ToArray();
        }
        finally { File.Delete(file); }
    }
}
