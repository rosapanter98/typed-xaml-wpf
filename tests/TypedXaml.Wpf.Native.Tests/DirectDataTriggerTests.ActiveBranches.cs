using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectDataTriggerTests
{
    private const string ActiveSymbol = WpfNativeBindingCompiler.ActiveBranchesSymbol;
    private const string BranchTemplate = """
        <ItemsControl x:Name="List">
            <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:LoanRow}">
                    <TextBlock x:Name="Badge">
                        <TextBlock.Style>
                            <Style TargetType="TextBlock">
                                <Setter Property="Foreground" Value="Black" />
                            </Style>
                        </TextBlock.Style>
                    </TextBlock>
                    <DataTemplate.Triggers>
                        <DataTrigger Binding="{Bind IsArchived}" Value="False">
                            <Setter TargetName="Badge" Property="Foreground" Value="Blue" />
                        </DataTrigger>
                        <MultiDataTrigger>
                            <MultiDataTrigger.Conditions>
                                <Condition Binding="{Bind IsArchived}" Value="False" />
                                <Condition Binding="{Bind Status}" Value="Urgent" />
                                <Condition Binding="{Bind IsOverdue}" Value="True" />
                            </MultiDataTrigger.Conditions>
                            <Setter TargetName="Badge" Property="Foreground" Value="Red" />
                        </MultiDataTrigger>
                    </DataTemplate.Triggers>
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Inactive_trigger_inputs_are_read_on_reentry_and_follow_recycled_rows(bool active, bool shared)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(BranchTemplate), shared,
            active ? ActiveSymbol : "DEFAULT_BRANCHES",
            shared ? WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol : "DEFAULT_QUEUE");
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = model.Loans[0];
            dynamic urgent = model.Loans[2].Status;
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            void Check(Color color)
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var badge = (TextBlock)template.FindName("Badge", presenter);
                Assert.Equal(color, ((SolidColorBrush)badge.Foreground).Color);
            }

            Check(Colors.Blue);
            int reads = row.OverdueReads;
            if (active) Assert.Equal(0, reads);
            row.NotifyOverdue(true);
            row.RaiseAll();
            Check(Colors.Blue);
            Assert.Equal(active ? reads : reads + 2, (int)row.OverdueReads);
            row.Status = urgent;
            Check(Colors.Red);
            reads = row.OverdueReads;
            row.Status = urgent;
            Assert.Equal(reads, (int)row.OverdueReads);

            row.IsArchived = true;
            row.NotifyOverdue(false);
            Check(Colors.Black);
            if (active) Assert.Equal(reads, (int)row.OverdueReads);
            row.IsArchived = false;
            Check(Colors.Blue);
            if (active) Assert.Equal(reads + 1, (int)row.OverdueReads);

            // A worker can deliver a blocked input before the gate in the same batch.
            row.IsArchived = true;
            reads = row.OverdueReads;
            Task.Run(() =>
            {
                row.NotifyOverdue(false);
                row.NotifyOverdue(true);
                row.IsArchived = false;
            }).GetAwaiter().GetResult();
            Check(Colors.Red);
            Assert.Equal(reads + 1, (int)row.OverdueReads);

            row.IsArchived = true;
            reads = row.OverdueReads;
            Task.WaitAll(Task.Run(() => { row.NotifyOverdue(false); }),
                Task.Run(() => { row.IsArchived = false; }));
            Check(Colors.Blue);
            Assert.Equal(reads + 1, (int)row.OverdueReads);

            // A failing getter unsets this rule without disturbing the earlier rule.
            row.ThrowOnOverdueRead = true;
            row.RaiseAll();
            Check(Colors.Blue);
            row.ThrowOnOverdueRead = false;
            row.NotifyOverdue(true);
            Check(Colors.Red);

            // Reentrant invalidation must replace the whole previous row's cache.
            dynamic next = model.Loans[1];
            next.IsArchived = true;
            next.Status = urgent;
            row.OnNextOverdueRead = (Action)(() => presenter.Content = next);
            row.NotifyOverdue(true);
            presenter.ApplyTemplate();
            Check(Colors.Black);
            if (active) Assert.Equal(0, (int)next.OverdueReads);
            Assert.Equal(0, (int)row.SubscriberCount);
            next.IsArchived = false;
            Check(Colors.Red);
        });
    }

    [Fact]
    public void Failed_prerequisites_block_later_conditions_and_obsolete_notifications_cannot_read_another_row()
    {
        var model = ModelSource.Replace("public bool ThrowOnOverdueRead", """
            public bool FailStatus { get; set; }
            public void Report(Action callback) => PropertyChanged?.Invoke(this, new ReentrantArgs(callback));
            private sealed class ReentrantArgs(Action callback) : PropertyChangedEventArgs(nameof(IsOverdue))
            {
                public override string? PropertyName { get { callback(); return base.PropertyName; } }
            }
            public bool ThrowOnOverdueRead
            """, StringComparison.Ordinal)
            .Replace("get => (LoanStatus)", "get => FailStatus ? throw new InvalidOperationException() : (LoanStatus)", StringComparison.Ordinal);
        var raw = NativeTestSchema.Prepare(BranchTemplate, dataType: "local:LoanListVm", extraSource: model,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        var fixture = DirectBindingTests.PrepareQueuedTargets(raw, false, ActiveSymbol);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1], next = vm.Loans[2];
            row.Status = next.Status;
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var badge = (TextBlock)template.FindName("Badge", presenter);
            int reads = row.OverdueReads;
            row.FailStatus = true;
            row.Status = next.Status;
            row.NotifyOverdue(true);
            Assert.Equal(Colors.Blue, ((SolidColorBrush)badge.Foreground).Color);
            Assert.Equal(reads, (int)row.OverdueReads);
            row.FailStatus = false;
            row.Status = next.Status;
            Assert.Equal(Colors.Red, ((SolidColorBrush)badge.Foreground).Color);
            Assert.Equal(reads + 1, (int)row.OverdueReads);

            int transferredReads = 0;
            row.Report((Action)(() =>
            {
                presenter.Content = next;
                presenter.ApplyTemplate();
                transferredReads = next.OverdueReads;
            }));
            Assert.True(transferredReads > 0);
            Assert.Equal(transferredReads, (int)next.OverdueReads);
        });
    }

    [Fact]
    public void Independent_trigger_on_a_guarded_input_keeps_one_shared_live_read()
    {
        var body = BranchTemplate.Replace("</DataTemplate.Triggers>", """
            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                <Setter TargetName="Badge" Property="Opacity" Value="0.5" />
            </DataTrigger>
            </DataTemplate.Triggers>
            """, StringComparison.Ordinal);
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(body), false, ActiveSymbol);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = model.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var badge = (TextBlock)template.FindName("Badge", presenter);
            int reads = row.OverdueReads;
            row.IsOverdue = true;
            Assert.Equal(0.5, badge.Opacity);
            Assert.Equal(Colors.Blue, ((SolidColorBrush)badge.Foreground).Color);
            row.Status = model.Loans[2].Status;
            Assert.Equal(Colors.Red, ((SolidColorBrush)badge.Foreground).Color);
            Assert.Equal(reads + 1, (int)row.OverdueReads);
        });
    }

    [Theory]
    [InlineData("Priority > 0", false)]
    [InlineData("Priority > 0 &amp;&amp; IsOverdue", true)]
    public void Mixed_rules_guard_only_the_inputs_not_needed_by_an_expression(string expression, bool shared)
    {
        var body = BranchTemplate.Replace("</DataTemplate.Triggers>", $$"""
            <DataTrigger Binding="{= {{expression}}}" Value="True">
                <Setter TargetName="Badge" Property="Opacity" Value="0.5" />
            </DataTrigger>
            </DataTemplate.Triggers>
            """, StringComparison.Ordinal);
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(body), false, ActiveSymbol);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = model.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var badge = (TextBlock)template.FindName("Badge", presenter);
            row.IsOverdue = false;
            row.Priority = 4;
            Assert.Equal(shared ? 1 : 0.5, badge.Opacity);
            int before = row.OverdueReads;
            row.NotifyOverdue(true);
            Assert.Equal(0.5, badge.Opacity);
            Assert.Equal(Colors.Blue, ((SolidColorBrush)badge.Foreground).Color);
            if (shared) Assert.True(row.OverdueReads > before);
            else Assert.Equal(0, (int)row.OverdueReads);
            row.Status = model.Loans[2].Status;
            Assert.Equal(Colors.Red, ((SolidColorBrush)badge.Foreground).Color);
            row.Priority = 0;
            Assert.Equal(1, badge.Opacity);
        });
    }

    [Fact]
    public void Inactive_trigger_notifications_do_not_count_as_evaluations_or_failed_getters()
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(BranchTemplate), true, "DEBUG", ProfileSymbol, ActiveSymbol);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = model.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var before = Counts(ReadRules(asm)[1]);
            row.ThrowOnOverdueRead = true;
            row.NotifyOverdue(true);
            Assert.Equal(before, Counts(ReadRules(asm)[1]));
            row.Status = model.Loans[2].Status;
            Assert.Equal(before with
            {
                Notifications = before.Notifications + 1,
                Evaluations = before.Evaluations + 1,
                Failures = before.Failures + 1
            }, Counts(ReadRules(asm)[1]));
        });
    }
}
