using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TypedXaml.Wpf.Core.Emission;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string DispatchProfileSymbol = "TYPEDXAML_WPF_BINDING_PROFILER";
    private const string DispatchProfileView = """
        <StackPanel>
            <TextBlock x:Name="Label" Text="{Bind FirstName}" />
            <DataGrid x:Name="Grid" wx:RowType="local:ExprOrderRow" CanUserAddRows="False">
                <Column Bind="FirstName" />
            </DataGrid>
            <ItemsControl x:Name="Templates">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:ExprOrderRow}">
                        <TextBlock x:Name="Badge" />
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{Bind FirstName}" Value="Ready">
                                <Setter TargetName="Badge" Property="Opacity" Value="0.5" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
        </StackPanel>
        """;

    private static NativeFixture ProfileDispatch(params string[] symbols) => PrepareQueuedTargets(
        NativeTestSchema.Prepare(DispatchProfileView, dataType: "local:ExprOrderRow", extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true), true, symbols);

    private static (Action Reset, Func<object> Snapshot) DispatchCounters(Assembly assembly)
    {
        var dispatch = assembly.GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler+Dispatch", true)!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        return (dispatch.GetMethod("Reset", flags)!.CreateDelegate<Action>(),
            dispatch.GetMethod("Snapshot", flags)!.CreateDelegate<Func<object>>());
    }

    private static void AssertDispatch(object state, long arrivals, long posts, long deliveries, long merges = 0, long canceled = 0)
    {
        T Read<T>(string name) => (T)state.GetType().GetProperty(name)!.GetValue(state)!;
        Assert.Equal(arrivals, Read<long>("arrivals"));
        Assert.Equal(posts, Read<long>("posts"));
        Assert.Equal(merges, Read<long>("merged"));
        Assert.Equal(deliveries, Read<long>("deliveries"));
        Assert.Equal(canceled, Read<long>("canceled"));
        Assert.Equal(deliveries, Read<long[]>("waitBuckets").Sum());
    }

    [Fact]
    public void Dispatch_profile_is_absent_from_release_and_non_profiled_debug_support()
    {
        foreach (var mode in new[] { DispatchProfileSymbol, "DEBUG" })
        {
            var fixture = ProfileDispatch(mode, WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol);
            var code = fixture.Result.GeneratedSource + fixture.Compilation.SyntaxTrees.Last().ToString();
            Assert.DoesNotContain("BindingProfiler", code);
            Assert.DoesNotContain("PostWorker(", code);
            Assert.DoesNotContain("long arrival", code);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Dispatch_profile_counts_worker_routes_posts_merges_retries_and_obsolete_rows(bool shared, bool batch)
    {
        var fixture = shared ? ProfileDispatch("DEBUG", DispatchProfileSymbol, WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol)
            : batch ? ProfileDispatch("DEBUG", DispatchProfileSymbol, "TYPEDXAML_WPF_BATCH_WORKER_TEXT")
            : ProfileDispatch("DEBUG", DispatchProfileSymbol);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var (reset, snapshot) = DispatchCounters(asm);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ExprOrderVm", true)!)!;
            dynamic first = model.Rows[0], second = model.Rows[1];
            view.DataContext = first;
            var grid = (DataGrid)view.FindName("Grid");
            grid.ItemsSource = model.Rows;
            var template = ((ItemsControl)view.FindName("Templates")).ItemTemplate;
            var presenter = new ContentPresenter { Content = first, ContentTemplate = template };
            presenter.ApplyTemplate();
            var badge = (TextBlock)template.FindName("Badge", presenter);
            using var host = new HwndSource(new HwndSourceParameters("Dispatch") { WindowStyle = 0, Width = 480, Height = 240 })
                { RootVisual = view };
            var dispatcher = view.Dispatcher;
            void Pump() => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            var label = (TextBlock)view.FindName("Label");
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var cell = (TextBlock)grid.Columns[0].GetCellContent(row);
            void CheckTargets(string branch)
            {
                var display = NativeControlProfileTests.Explain(asm, cell, TextBlock.TextProperty);
                Assert.Equal("direct-grid", Assert.Single(display.GetProperty("bindings").EnumerateArray()).GetProperty("engine").GetString());
                var trigger = NativeControlProfileTests.Explain(asm, badge, TextBlock.OpacityProperty);
                var observation = Assert.Single(trigger.GetProperty("bindings").EnumerateArray());
                Assert.Equal("direct-trigger", observation.GetProperty("engine").GetString());
                Assert.Equal(branch, observation.GetProperty("branch").GetString());
            }
            int posted = 0, abort = 0;
            bool fail = false;
            void Posted(object? sender, DispatcherHookEventArgs args)
            {
                if (dispatcher.CheckAccess() || args.Operation.Priority != DispatcherPriority.Normal) return;
                Interlocked.Increment(ref posted);
                if (abort-- > 0) args.Operation.Abort();
                if (fail) throw new InvalidOperationException("Posting failed");
            }
            void Check(long arrivals, long posts, long deliveries, long merges = 0, long canceled = 0)
            {
                Pump();
                AssertDispatch(snapshot(), arrivals, posts, deliveries, merges, canceled);
                Assert.Equal(posts, (long)posted);
                reset();
                posted = 0;
            }
            static void Worker(Action action) => Task.Run(action).GetAwaiter().GetResult();
            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                first.FirstName = "Inline";
                Worker(() => { first.LastName = "Irrelevant"; });
                Check(0, 0, 0);
                Worker(() => { first.FirstName = "Pending"; first.FirstName = "Ready"; });
                Check(6, shared ? 1 : batch ? 3 : 4, shared || batch ? 3 : 4, shared || batch ? 3 : 2);
                Assert.Equal("Ready", label.Text);
                Assert.Equal("Ready", cell.Text);
                Assert.Equal(0.5, badge.Opacity);
                CheckTargets("true");

                abort = 1;
                Worker(() => { first.FirstName = "Retry"; });
                Check(3, shared ? 2 : 3, shared ? 3 : 2, canceled: shared ? 0 : 1);
                abort = 20;
                Worker(() => { first.FirstName = "Dropped"; });
                Check(3, shared ? 9 : 3, 0, canceled: 3);
                fail = true;
                Assert.Throws<InvalidOperationException>(() => Worker(() => { first.FirstName = "Failed"; }));
                Check(1, 1, 0, canceled: 1);

                abort = 0;
                fail = false;
                Worker(() => { first.FirstName = "Recovered"; });
                Check(3, shared ? 1 : 3, 3);
                Assert.Equal("Recovered", label.Text);
                Assert.Equal("Recovered", cell.Text);
                Assert.Equal(1, badge.Opacity);
                Worker(() => { first.FirstName = "Ready"; });
                view.DataContext = second;
                presenter.Content = second;
                cell.DataContext = second;
                Check(3, shared ? 1 : 3, 0, canceled: 3);
                Assert.Equal("Grace", label.Text);
                Assert.Equal("Grace", cell.Text);
                Assert.Equal(1, badge.Opacity);
                CheckTargets("false");

                Worker(() => { second.FirstName = "Ready"; });
                reset();
                posted = 0;
                Check(0, 0, 0);
                Assert.Equal("Ready", label.Text);
                Assert.Equal(0.5, badge.Opacity);

                // A posting hook can throw after WPF has enqueued the callback,
                // without aborting it. Ordinary and batched text still deliver.
                // A failed shared run retires its reservation instead.
                dynamic other = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ExprOrderVm", true)!)!;
                dynamic single = other.Rows[0];
                view.DataContext = single;
                Pump();
                var original = label.Text;
                fail = true;
                Assert.Throws<InvalidOperationException>(() => Worker(() => { single.FirstName = "Late"; }));
                Check(1, 1, shared ? 0 : 1, canceled: shared ? 1 : 0);
                Assert.Equal(shared ? original : "Late", label.Text);
                Assert.Throws<InvalidOperationException>(() => Worker(() => { single.FirstName = "After reset"; }));
                reset();
                posted = 0;
                Check(0, 0, 0);
                Assert.Equal(shared ? original : "After reset", label.Text);
                fail = false;
                Worker(() => { single.FirstName = "Fresh"; });
                Check(1, 1, 1);
                Assert.Equal("Fresh", label.Text);
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispatch_profile_counts_wildcard_supersession_and_raw_notifications_across_dispatcher_turns(bool shared)
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{Bind Name}" />""",
            dataType: "local:Signal", implicitExtensions: true, directBindings: true, extraSource: """
                using System.ComponentModel;
                namespace NativePrepareFixture;
                public sealed class Signal : INotifyPropertyChanged
                {
                    private sealed class Raw() : PropertyChangedEventArgs(nameof(Name));
                    public event PropertyChangedEventHandler? PropertyChanged;
                    public string Name { get; private set; } = "Initial";
                    public void Wildcard()
                    {
                        Name = "Wildcard";
                        PropertyChanged?.Invoke(this, new(nameof(Name)));
                        PropertyChanged?.Invoke(this, new(string.Empty));
                        PropertyChanged?.Invoke(this, new(nameof(Name)));
                    }
                    public void RawBurst()
                    {
                        Name = "Burst";
                        for (int i = 0; i < 300; i++) PropertyChanged?.Invoke(this, new Raw());
                    }
                }
                """);
        fixture = PrepareQueuedTargets(fixture, true, shared
            ? ["DEBUG", DispatchProfileSymbol, WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol]
            : ["DEBUG", DispatchProfileSymbol]);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var (reset, snapshot) = DispatchCounters(asm);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Signal", true)!)!;
            view.DataContext = model;
            var label = (TextBlock)view.Content;
            void Pump() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            Assert.Equal("Initial", label.Text);
            Task.Run(() => { model.Wildcard(); }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal("Wildcard", label.Text);
            AssertDispatch(snapshot(), 3, shared ? 1 : 3, shared ? 1 : 3, shared ? 2 : 0);
            reset();
            Task.Run(() => { model.RawBurst(); }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal("Burst", label.Text);
            AssertDispatch(snapshot(), 300, shared ? 2 : 300, 300);
        });
    }
}
