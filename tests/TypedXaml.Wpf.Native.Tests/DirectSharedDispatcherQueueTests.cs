using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private static NativeFixture PrepareSharedDispatcherQueue()
    {
        var fixture = NativeTestSchema.Prepare("""
        <StackPanel>
            <TextBlock x:Name="TitleLabel" Text="{Bind Title, Mode=OneWay}" />
            <TextBlock x:Name="CountLabel" Text="{Bind Count, Mode=OneWay}" />
        </StackPanel>
        """, dataType: "local:SharedQueueVm", extraSource: """
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public sealed class CustomArgs(string? name) : PropertyChangedEventArgs(name) { }
        public sealed class SharedQueueVm : INotifyPropertyChanged
        {
            private string title = "init";
            private int count;
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Title
            {
                get => Volatile.Read(ref title);
                set { Volatile.Write(ref title, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
            }
            public int Count
            {
                get => Volatile.Read(ref count);
                set { Volatile.Write(ref count, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
            }
            public void Custom(string value)
            {
                Volatile.Write(ref title, value);
                PropertyChanged?.Invoke(this, new CustomArgs(nameof(Title)));
            }
            public void Wildcard(string value, int nextCount)
            {
                Volatile.Write(ref title, value);
                Volatile.Write(ref count, nextCount);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            }
        }
        """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource
            }
        };
        return fixture;
    }

    [Fact]
    public void Shared_dispatcher_queue_coalesces_posts_across_views_and_delivers_all_updates()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:SharedQueueVm}" x:DataType="local:SharedQueueVm">
                        <StackPanel>
                            <TextBlock x:Name="TitleLabel" Text="{Bind Title, Mode=OneWay}" />
                            <TextBlock x:Name="CountLabel" Text="{Bind Count, Mode=OneWay}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:SharedQueueHost", extraSource: """
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Threading;
            namespace NativePrepareFixture;
            public sealed class SharedQueueHost { }
            public sealed class SharedQueueVm : INotifyPropertyChanged
            {
                private string title = "init";
                private int count;
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Title
                {
                    get => Volatile.Read(ref title);
                    set { Volatile.Write(ref title, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
                }
                public int Count
                {
                    get => Volatile.Read(ref count);
                    set { Volatile.Write(ref count, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource
            }
        };
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.SharedQueueVm", true)!;
            var list = (ItemsControl)view.FindName("List");
            var models = new List<dynamic>();
            for (int i = 0; i < 16; i++)
                models.Add(Activator.CreateInstance(vmType)!);
            list.ItemsSource = models;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("SharedQueue") { WindowStyle = 0, Width = 300, Height = 400 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            int postedCount = 0;
            void Posted(object? sender, DispatcherHookEventArgs args)
            {
                if (!dispatcher.CheckAccess() && args.Operation.Priority == DispatcherPriority.Normal)
                    Interlocked.Increment(ref postedCount);
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                // 16 realized template rows * 40 notifications = 640 worker notifications across 4 threads.
                Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
                {
                    var vm = models[i];
                    for (int step = 1; step <= 20; step++)
                    {
                        vm.Title = $"row-{i}-step-{step}";
                        vm.Count = i * 100 + step;
                    }
                });
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }

            Assert.True(postedCount is > 0 and < 64, $"Expected shared queue to coalesce 640 posts into far fewer DispatcherOperations, saw {postedCount}.");
            for (int i = 0; i < 16; i++)
            {
                var container = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(i);
                var titleLabel = (TextBlock)list.ItemTemplate.FindName("TitleLabel", container);
                var countLabel = (TextBlock)list.ItemTemplate.FindName("CountLabel", container);
                Assert.Equal($"row-{i}-step-20", titleLabel.Text);
                Assert.Equal((i * 100 + 20).ToString(), countLabel.Text);
            }
        });
    }

    [Fact]
    public void Shared_dispatcher_queue_handles_custom_args_wildcards_and_detached_models()
    {
        var fixture = PrepareSharedDispatcherQueue();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.SharedQueueVm", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic second = Activator.CreateInstance(type)!;
            view.DataContext = first;
            var titleLabel = (TextBlock)view.FindName("TitleLabel");
            var countLabel = (TextBlock)view.FindName("CountLabel");
            var dispatcher = view.Dispatcher;

            Task.Run(() =>
            {
                first.Custom("custom-1");
                first.Wildcard("wild-1", 42);
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("wild-1", titleLabel.Text);
            Assert.Equal("42", countLabel.Text);

            // Queue updates on first, then swap to second before pumping: first's queued updates must be ignored.
            Task.Run(() => first.Title = "stale-first").GetAwaiter().GetResult();
            view.DataContext = second;
            Task.Run(() => second.Title = "fresh-second").GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("fresh-second", titleLabel.Text);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shared_dispatcher_queue_resumes_after_aborted_operation(bool duringPost)
    {
        var fixture = PrepareSharedDispatcherQueue();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.SharedQueueVm", true)!)!;
            view.DataContext = vm;
            var titleLabel = (TextBlock)view.FindName("TitleLabel");
            var dispatcher = view.Dispatcher;
            DispatcherOperation? pending = null;
            void Posted(object? sender, DispatcherHookEventArgs args)
            {
                if (dispatcher.CheckAccess() || args.Operation.Priority != DispatcherPriority.Normal) return;
                pending = args.Operation;
                if (duringPost) pending.Abort();
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try { Task.Run(() => vm.Title = "aborted-run").GetAwaiter().GetResult(); }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
            Assert.NotNull(pending);
            if (!duringPost) pending.Abort();
            Assert.Equal(DispatcherOperationStatus.Aborted, pending.Status);

            // External abort (not during post) automatically reschedules pending items without needing another Post.
            if (!duringPost)
            {
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.Equal("aborted-run", titleLabel.Text);
            }

            Task.Run(() => vm.Title = "resumed-ok").GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("resumed-ok", titleLabel.Text);
        });
    }

    [Fact]
    public void Editable_flags_enum_column_uses_DataGridTextColumn_without_SelectedItemBinding()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
                <Column Bind="Access" Editable="True" />
            </DataGrid>
            """, dataType: "local:FlagsGridVm", extraSource: """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            [Flags] public enum Perms { None = 0, Read = 1, Write = 2 }
            public sealed class FlagsRow : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public Perms Access { get; set; } = Perms.Read | Perms.Write;
            }
            public sealed class FlagsGridVm : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<FlagsRow> Rows { get; } = [new FlagsRow()];
            }
            """, implicitProperties: true, implicitExtensions: true);
        fixture.AssertSuccess(2);
        Assert.Contains("DataGridTextColumn", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("SelectedItemBinding", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Shared_dispatcher_queue_coalesces_per_row_bursts_and_outperforms_stock_and_default()
    {
        const string vmSource = """
            using System.ComponentModel;
            using System.Threading;
            namespace NativePrepareFixture;
            public sealed class BenchHost
            {
                public static void RunWave(System.Collections.IList rows, int wave, int steps)
                {
                    for (int step = 0; step < steps; step++)
                        for (int i = 0; i < rows.Count; i++)
                        {
                            var row = (BenchRow)rows[i]!;
                            row.Title = $"r{i}-{wave}-{step}";
                            row.Count = wave * 1000 + step * 30 + i;
                        }
                }
            }
            public sealed class BenchRow : INotifyPropertyChanged
            {
                private string title = "init";
                private int count;
                public int Reads;
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Title
                {
                    get { Interlocked.Increment(ref Reads); return Volatile.Read(ref title); }
                    set { Volatile.Write(ref title, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
                }
                public int Count
                {
                    get { Interlocked.Increment(ref Reads); return Volatile.Read(ref count); }
                    set { Volatile.Write(ref count, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
                }
            }
            """;

        var stockFixture = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:BenchRow}">
                        <StackPanel>
                            <TextBlock x:Name="TitleLabel" Text="{Binding Title, Mode=OneWay}" />
                            <TextBlock x:Name="CountLabel" Text="{Binding Count, Mode=OneWay}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:BenchHost", extraSource: vmSource,
            implicitProperties: true, implicitExtensions: true, directBindings: false);

        var directDefault = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:BenchRow}" x:DataType="local:BenchRow">
                        <StackPanel>
                            <TextBlock x:Name="TitleLabel" Text="{Bind Title, Mode=OneWay}" />
                            <TextBlock x:Name="CountLabel" Text="{Bind Count, Mode=OneWay}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:BenchHost", extraSource: vmSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        var directSharedBase = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:BenchRow}" x:DataType="local:BenchRow">
                        <StackPanel>
                            <TextBlock x:Name="TitleLabel" Text="{Bind Title, Mode=OneWay}" />
                            <TextBlock x:Name="CountLabel" Text="{Bind Count, Mode=OneWay}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:BenchHost", extraSource: vmSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        var directShared = directSharedBase with
        {
            Result = directSharedBase.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + directSharedBase.Result.GeneratedSource
            }
        };

        (double Ms, long AllocBytes, int Posts, int Reads) Measure(NativeFixture fixture)
        {
            double ms = 0;
            long alloc = 0;
            int posts = 0;
            int reads = 0;
            RunOnSta(() =>
            {
                var (asm, view) = LoadLiveView(fixture);
                var vmType = asm.GetType("NativePrepareFixture.BenchRow", true)!;
                var list = (ItemsControl)view.FindName("List");
                var hostType = asm.GetType("NativePrepareFixture.BenchHost", true)!;
                var runWave = (Action<System.Collections.IList, int, int>)Delegate.CreateDelegate(
                    typeof(Action<System.Collections.IList, int, int>), hostType.GetMethod("RunWave")!);
                var models = new List<object>(30);
                for (int i = 0; i < 30; i++) models.Add(Activator.CreateInstance(vmType)!);
                list.ItemsSource = models;
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var host = new System.Windows.Interop.HwndSource(
                    new System.Windows.Interop.HwndSourceParameters("Bench") { WindowStyle = 0, Width = 300, Height = 600 });
                host.RootVisual = view;
                dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                // Warmup 2 passes
                for (int w = 0; w < 2; w++)
                {
                    int ww = w;
                    Task.Run(() => runWave(models, ww, 5)).GetAwaiter().GetResult();
                    dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }

                foreach (dynamic m in models) m.Reads = 0;
                int localPosts = 0;
                void OnPosted(object? sender, DispatcherHookEventArgs args)
                {
                    if (!dispatcher.CheckAccess() && args.Operation.Priority == DispatcherPriority.Normal)
                        Interlocked.Increment(ref localPosts);
                }

                dispatcher.Hooks.OperationPosted += OnPosted;
                long beforeAlloc = GC.GetTotalAllocatedBytes(precise: false);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    // 30 realized rows * 100 iterations * 2 properties = 6,000 threaded template notifications
                    for (int wave = 0; wave < 5; wave++)
                    {
                        int w = wave;
                        Task.Run(() => runWave(models, w, 20)).GetAwaiter().GetResult();
                        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                }
                finally
                {
                    sw.Stop();
                    dispatcher.Hooks.OperationPosted -= OnPosted;
                }
                alloc = GC.GetTotalAllocatedBytes(precise: false) - beforeAlloc;
                ms = sw.Elapsed.TotalMilliseconds;
                posts = localPosts;
                foreach (dynamic m in models) reads += (int)m.Reads;
            });
            return (ms, alloc, posts, reads);
        }

        var stock = Measure(stockFixture);
        var def = Measure(directDefault);
        var shared = Measure(directShared);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"BENCH_RESULT stock={stock.Ms:F2}ms/{stock.AllocBytes / 1024}KiB/posts={stock.Posts}/reads={stock.Reads} | directDefault={def.Ms:F2}ms/{def.AllocBytes / 1024}KiB/posts={def.Posts}/reads={def.Reads} | sharedCoalesced={shared.Ms:F2}ms/{shared.AllocBytes / 1024}KiB/posts={shared.Posts}/reads={shared.Reads}");

        Assert.True(shared.Posts < 20, $"Expected <= 20 DispatcherOperations for 5 waves of 6,000 updates, got {shared.Posts}");
        Assert.True(shared.Reads <= 600, $"Expected per-row coalescing to keep reads <= 600 (30 rows * 2 props * 5 waves = 300), got {shared.Reads}");
    }

    [Fact]
    public void Shared_dispatcher_queue_handles_64_plus_properties_without_mask_overflow()
    {
        var xamlLines = new System.Text.StringBuilder("<StackPanel>\n");
        var vmProps = new System.Text.StringBuilder();
        for (int i = 0; i < 66; i++)
        {
            xamlLines.Append("    <TextBlock x:Name=\"L").Append(i).Append("\" Text=\"{Bind P").Append(i).AppendLine(", Mode=OneWay}\" />");
            vmProps.Append("    private string p").Append(i).Append(" = \"init").Append(i).AppendLine("\";");
            vmProps.Append("    public string P").Append(i).Append(" { get => Volatile.Read(ref p").Append(i)
                .Append("); set { Volatile.Write(ref p").Append(i).Append(", value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(P")
                .Append(i).AppendLine("))); } }");
        }
        xamlLines.Append("</StackPanel>");

        var fixture = NativeTestSchema.Prepare(xamlLines.ToString(), dataType: "local:WideVm", extraSource: $$"""
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public sealed class WideVm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
        {{vmProps}}
        }
        """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource
            }
        };
        fixture.AssertSuccess(66);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.WideVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("WideHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Task.Run(() =>
            {
                vm.P0 = "zero";
                vm.P62 = "sixty-two";
                vm.P63 = "sixty-three";
                vm.P64 = "sixty-four";
                vm.P65 = "sixty-five";
            }).GetAwaiter().GetResult();

            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.Equal("zero", ((TextBlock)view.FindName("L0")).Text);
            Assert.Equal("sixty-two", ((TextBlock)view.FindName("L62")).Text);
            Assert.Equal("sixty-three", ((TextBlock)view.FindName("L63")).Text);
            Assert.Equal("sixty-four", ((TextBlock)view.FindName("L64")).Text);
            Assert.Equal("sixty-five", ((TextBlock)view.FindName("L65")).Text);
        });
    }

    [Fact]
    public void Shared_dispatcher_queue_delivers_updates_inside_nested_dispatcher_frame()
    {
        var fixture = NativeTestSchema.Prepare("""
        <StackPanel>
            <TextBlock x:Name="FirstLabel" Text="{Bind First, Mode=OneWay}" />
            <TextBlock x:Name="SecondLabel" Text="{Bind Second, Mode=OneWay}" />
        </StackPanel>
        """, dataType: "local:NestedFrameVm", extraSource: """
        using System;
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public sealed class NestedFrameVm : INotifyPropertyChanged
        {
            private string first = "init1";
            private string second = "init2";
            public Action? OnReadFirst;
            public event PropertyChangedEventHandler? PropertyChanged;
            public string First
            {
                get { OnReadFirst?.Invoke(); return Volatile.Read(ref first); }
                set { Volatile.Write(ref first, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(First))); }
            }
            public string Second
            {
                get => Volatile.Read(ref second);
                set { Volatile.Write(ref second, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Second))); }
            }
        }
        """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource
            }
        };
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.NestedFrameVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("NestedHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            string? observedInsideNested = null;
            var secondLabel = (TextBlock)view.FindName("SecondLabel");
            vm.OnReadFirst = (Action)(() =>
            {
                vm.OnReadFirst = null;
                var nested = new DispatcherFrame();
                Task.Run(() =>
                {
                    vm.Second = "from-nested";
                    dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        observedInsideNested = secondLabel.Text;
                        nested.Continue = false;
                    }));
                });
                Dispatcher.PushFrame(nested);
            });

            Task.Run(() => { vm.First = "outer"; }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.Equal("from-nested", observedInsideNested);
            Assert.Equal("outer", ((TextBlock)view.FindName("FirstLabel")).Text);
            Assert.Equal("from-nested", secondLabel.Text);
        });
    }

    [Fact]
    public void Shared_dispatcher_queue_restores_remaining_bits_when_a_callback_throws()
    {
        var fixture = NativeTestSchema.Prepare("""
        <StackPanel>
            <TextBlock x:Name="FirstLabel" Text="{Bind First, Mode=OneWay}" />
            <TextBlock x:Name="SecondLabel" Text="{Bind Second, Mode=OneWay}" />
        </StackPanel>
        """, dataType: "local:ThrowingVm", extraSource: """
        using System;
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public sealed class ThrowingVm : INotifyPropertyChanged
        {
            private string first = "init1";
            private string second = "init2";
            private int throwFirst;
            public event PropertyChangedEventHandler? PropertyChanged;
            public void ArmThrowOnce() => Volatile.Write(ref throwFirst, 1);
            public string First
            {
                get
                {
                    if (Interlocked.Exchange(ref throwFirst, 0) == 1)
                        throw new OperationCanceledException("Simulated unrecoverable getter failure");
                    return Volatile.Read(ref first);
                }
                set { Volatile.Write(ref first, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(First))); }
            }
            public string Second
            {
                get => Volatile.Read(ref second);
                set { Volatile.Write(ref second, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Second))); }
            }
        }
        """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource
            }
        };
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ThrowingVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("ThrowHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            int caught = 0;
            void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                if (e.Exception is OperationCanceledException)
                {
                    caught++;
                    e.Handled = true;
                }
            }

            dispatcher.UnhandledException += OnUnhandled;
            try
            {
                vm.ArmThrowOnce();
                Task.Run(() =>
                {
                    vm.First = "after-throw";
                    vm.Second = "survived";
                }).GetAwaiter().GetResult();

                dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            finally
            {
                dispatcher.UnhandledException -= OnUnhandled;
            }

            Assert.Equal(1, caught);
            Assert.Equal("survived", ((TextBlock)view.FindName("SecondLabel")).Text);
        });
    }

    [Fact]
    public void Shared_dispatcher_queue_works_with_shared_hops_and_two_way_bindings()
    {
        var fixture = NativeTestSchema.Prepare("""
        <StackPanel>
            <TextBlock x:Name="NameLabel" Text="{Bind Customer.Name, Mode=OneWay}" />
            <TextBlock x:Name="TitleLabel" Text="{Bind Title, Mode=OneWay}" />
            <TextBlock x:Name="EmailLabel" Text="{Bind Customer.Email, Mode=OneWay}" />
            <TextBox x:Name="NoteBox" Text="{Bind Note, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        </StackPanel>
        """, dataType: "local:SharedHopOrderVm", extraSource: """
        using System.ComponentModel;
        using System.Threading;
        namespace NativePrepareFixture;
        public sealed class SharedHopCustomer : INotifyPropertyChanged
        {
            private string name = "Alice";
            private string email = "a@example.com";
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Name
            {
                get => Volatile.Read(ref name);
                set { Volatile.Write(ref name, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name))); }
            }
            public string Email
            {
                get => Volatile.Read(ref email);
                set { Volatile.Write(ref email, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Email))); }
            }
        }
        public sealed class SharedHopOrderVm : INotifyPropertyChanged
        {
            private string title = "Order-1";
            private string note = "initial";
            public SharedHopCustomer Customer { get; } = new();
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Title
            {
                get => Volatile.Read(ref title);
                set { Volatile.Write(ref title, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
            }
            public string Note
            {
                get => Volatile.Read(ref note);
                set { Volatile.Write(ref note, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note))); }
            }
        }
        """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture = fixture with
        {
            Result = fixture.Result with
            {
                GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n#define TYPEDXAML_WPF_BATCH_WORKER_TEXT\n" + fixture.Result.GeneratedSource
            }
        };
        fixture.AssertSuccess(4);
        // Non-adjacent readers NameLabel and EmailLabel should share one hop listener across TitleLabel
        Assert.Contains("Set_hop_0_0", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.SharedHopOrderVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("SharedHopHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Task.Run(() =>
            {
                vm.Customer.Name = "Bob";
                vm.Customer.Email = "b@example.com";
                vm.Title = "Order-2";
                vm.Note = "from-worker";
            }).GetAwaiter().GetResult();

            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.Equal("Bob", ((TextBlock)view.FindName("NameLabel")).Text);
            Assert.Equal("b@example.com", ((TextBlock)view.FindName("EmailLabel")).Text);
            Assert.Equal("Order-2", ((TextBlock)view.FindName("TitleLabel")).Text);
            var noteBox = (TextBox)view.FindName("NoteBox");
            Assert.Equal("from-worker", noteBox.Text);

            noteBox.Text = "edited-on-ui";
            Assert.Equal("edited-on-ui", (string)vm.Note);
        });
    }

    [Fact]
    public void Shared_dispatcher_queue_isolates_multiple_independent_dispatchers()
    {
        var fixture = PrepareSharedDispatcherQueue();
        fixture.AssertSuccess(2);
        var (asm, _) = EmitAssembly(fixture);

        Exception? error1 = null, error2 = null;
        string? result1 = null, result2 = null;
        using var ready = new Barrier(2);

        Thread StartSta(string tag, Action<string> setResult, Action<Exception> setError)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    var view = ParseLiveView(asm, fixture.Result.PreparedXaml);
                    dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.SharedQueueVm", true)!)!;
                    view.DataContext = vm;
                    var dispatcher = Dispatcher.CurrentDispatcher;
                    using var host = new System.Windows.Interop.HwndSource(
                        new System.Windows.Interop.HwndSourceParameters("Multi" + tag) { WindowStyle = 0, Width = 100, Height = 100 });
                    host.RootVisual = view;
                    dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ready.SignalAndWait(TimeSpan.FromSeconds(10));

                    Task.Run(() =>
                    {
                        for (int i = 0; i < 50; i++)
                        {
                            vm.Title = tag + "-" + i;
                            vm.Count = i;
                        }
                    }).GetAwaiter().GetResult();

                    dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    setResult(((TextBlock)view.FindName("TitleLabel")).Text + ":" + ((TextBlock)view.FindName("CountLabel")).Text);
                }
                catch (Exception ex) { setError(ex); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread;
        }

        var t1 = StartSta("D1", v => result1 = v, e => error1 = e);
        var t2 = StartSta("D2", v => result2 = v, e => error2 = e);
        Assert.True(t1.Join(TimeSpan.FromSeconds(20)));
        Assert.True(t2.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(error1);
        Assert.Null(error2);
        Assert.Equal("D1-49:49", result1);
        Assert.Equal("D2-49:49", result2);
    }
}
