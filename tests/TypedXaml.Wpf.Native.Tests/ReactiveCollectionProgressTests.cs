using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public void Item_paths_route_only_relevant_changes_and_survive_duplicates_reset_and_swaps()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using System.Linq;
            using TypedXaml.Wpf;
            public partial class Row
            {
                [State] private bool selected;
                [State] private int cost;
                public override bool Equals(object? other) => other is Row;
                public override int GetHashCode() => 1;
                public void Refresh() => OnPropertyChanged("");
            }
            public sealed partial class Cart
            {
                [State(Batch = true)] private ObservableCollection<Row> rows = new();
                public Row First { get; } = new();
                public Row Second { get; } = new();
                public int Count => Rows.Count;
                [DependsOn("Rows[].Selected")] public int SelectedCount => Rows.Count(r => r.Selected);
                [DependsOn("Rows[].Selected"), DependsOn("Rows[].Cost")]
                public int Total => Rows.Where(r => r.Selected).Sum(r => r.Cost);
                [Command(CanExecute = nameof(CanSubmit))] private void Submit() { }
                private bool CanSubmit => SelectedCount > 0;
                public void Replace() => Rows = new() { Second };
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            dynamic cart = Activator.CreateInstance(assembly.GetType("Cart")!)!;
            dynamic first = cart.First, second = cart.Second;
            cart.Rows.Add(first);
            cart.Rows.Add(first);
            cart.Rows.Add(second);
            ICommand submit = cart.SubmitCommand;
            var changes = new List<string?>();
            ((INotifyPropertyChanged)cart).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            void Expect(params string[] expected)
            {
                Assert.Equal(expected, changes);
                changes.Clear();
            }
            int guards = 0;
            submit.CanExecuteChanged += (_, _) => guards++;
            first.Cost = 10;
            Expect("Total");
            Assert.Equal(0, guards);
            first.Selected = true;
            Expect("SelectedCount", "Total", "CanSubmit");
            Assert.True(submit.CanExecute(null));
            Assert.Equal(1, guards);
            Assert.Equal(20, (int)cart.Total);
            cart.Rows.RemoveAt(0);
            cart.Rows.Move(0, 1);
            changes.Clear();
            first.Refresh();
            Expect("SelectedCount", "Total", "CanSubmit");
            cart.Rows[1] = second;
            changes.Clear();
            first.Cost = 12;
            Expect();
            second.Cost = 8;
            Expect("Total");

            using ((IDisposable)cart.DeferRowsNotifications())
            {
                second.Selected = true;
                using ((IDisposable)cart.DeferRowsNotifications())
                {
                    second.Cost = 22;
                    second.Cost = 24;
                }
                Assert.Equal(48, (int)cart.Total);
                Expect();
            }
            Expect("SelectedCount", "Total", "CanSubmit");
            cart.Rows.Clear();
            changes.Clear();
            second.Refresh();
            Expect();
            cart.Rows.Add(first);
            changes.Clear();
            using ((IDisposable)cart.DeferRowsNotifications())
            {
                first.Cost = 42;
                cart.Replace();
                changes.Clear();
                first.Refresh();
            }
            Expect();
            second.Refresh();
            Expect("SelectedCount", "Total", "CanSubmit");
        });
    }

    [Fact]
    public void Holding_a_row_does_not_retain_the_form_that_watched_it()
    {
        var assembly = Build("""
            using System;
            using System.Collections.ObjectModel;
            using System.Runtime.CompilerServices;
            using TypedXaml.Wpf;
            public sealed partial class Entry { [State] private bool enabled; }
            public sealed partial class Screen
            {
                [State] private ObservableCollection<Entry> rows = new();
                [DependsOn("Rows[].Enabled")] public bool Active => Rows[0].Enabled;
                [MethodImpl(MethodImplOptions.NoInlining)]
                public static WeakReference Attach(Entry row)
                {
                    var screen = new Screen();
                    screen.Rows.Add(row);
                    return new WeakReference(screen);
                }
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            var row = Activator.CreateInstance(assembly.GetType("Entry")!)!;
            var screen = (WeakReference)assembly.GetType("Screen")!.GetMethod("Attach")!.Invoke(null, new[] { row })!;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(screen.IsAlive);
            row.GetType().GetProperty("Enabled")!.SetValue(row, true);
            GC.KeepAlive(row);
        });
    }

    [Fact]
    public void Batching_preserves_collection_events_and_flushes_once_on_exception()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [Observable(Batch = true)] public partial ObservableCollection<int> Rows { get; set; }
                public int Count => Rows.Count;
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var rows = new System.Collections.ObjectModel.ObservableCollection<int>();
        draft.Rows = rows;
        int changes = 0, edits = 0;
        ((INotifyPropertyChanged)draft).PropertyChanged += (_, e) => { if (e.PropertyName == "Count") changes++; };
        rows.CollectionChanged += (_, _) => edits++;
        IDisposable scope = draft.DeferRowsNotifications();
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using (scope)
            {
                for (int i = 0; i < 100; i++) rows.Add(i);
                Assert.Equal(0, changes);
                throw new InvalidOperationException();
            }
        }));
        scope.Dispose();
        using ((IDisposable)draft.DeferRowsNotifications()) { }
        Assert.Equal((100, 1), (edits, changes));
        rows.Clear();
        Assert.Equal((101, 2), (edits, changes));
    }

    [Fact]
    public async Task Progress_binds_payload_guard_and_ignores_cancelled_or_retired_reporters()
    {
        var assembly = Build("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public IProgress<double>? Reporter { get; private set; }
                public TaskCompletionSource Gate { get; } = new();
                private bool Allowed(int id) => id > 0;
                [Command(Progress = true, Cancelable = true, CanExecute = nameof(Allowed))]
                private Task SendAsync(int id, IProgress<double> progress, CancellationToken token)
                {
                    Reporter = progress;
                    return Gate.Task.WaitAsync(token);
                }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        dynamic send = editor.SendCommand;
        Assert.False((bool)send.CanExecute(-1));
        Assert.False((bool)send.CanExecute("bad"));
        Task first = send.ExecuteAsync(1);
        IProgress<double> old = editor.Reporter;
        old.Report(80);
        Assert.Equal(80d, (double)send.Progress);
        send.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(3)));
        Task second = send.ExecuteAsync(2);
        old.Report(90);
        Assert.Equal(0d, (double)send.Progress);
        IProgress<double> current = editor.Reporter;
        current.Report(60);
        editor.Gate.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(3));
        current.Report(70);
        Assert.Equal(60d, (double)send.Progress);
    }

    private static Type ProgressEditor() => Build("""
            using System;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public IProgress<double>? Reporter { get; private set; }
                [Command(Progress = true)]
                private Task SendAsync(IProgress<double> progress)
                {
                    Reporter = progress;
                    return Operation;
                }
                public Task Operation { get; set; } = Task.CompletedTask;
            }
            """, warningsAsErrors: true).GetType("Editor")!;

    [Fact]
    public void Queued_progress_cannot_overwrite_a_later_run_after_success()
    {
        var type = ProgressEditor();
        OnSta(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            dynamic editor = Activator.CreateInstance(type)!;
            dynamic send = editor.SendCommand;
            var first = new TaskCompletionSource();
            editor.Operation = first.Task;
            Task operation = send.ExecuteAsync();
            IProgress<double> old = editor.Reporter;
            var worker = new Thread(() => old.Report(80));
            worker.Start();
            worker.Join();
            first.SetResult();
            Assert.True(operation.IsCompletedSuccessfully);

            var second = new TaskCompletionSource();
            editor.Operation = second.Task;
            Task retry = send.ExecuteAsync();
            IProgress<double> current = editor.Reporter;
            current.Report(25);
            dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            old.Report(90);
            Assert.Equal(25d, (double)send.Progress);
            second.SetResult();
            Assert.True(retry.IsCompletedSuccessfully);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Escaped_progress_reporter_does_not_retain_completed_or_abandoned_editor(bool pending)
    {
        var editor = Run(ProgressEditor(), pending, out var reporter);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(editor.IsAlive);
        reporter.Report(90);
        GC.KeepAlive(reporter);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference Run(Type type, bool pending, out IProgress<double> reporter)
        {
            dynamic editor = Activator.CreateInstance(type)!;
            if (pending) editor.Operation = new TaskCompletionSource().Task;
            Task task = editor.SendCommand.ExecuteAsync();
            Assert.Equal(!pending, task.IsCompletedSuccessfully);
            reporter = editor.Reporter;
            return new WeakReference((object)editor);
        }
    }

    [Fact]
    public void Existing_progress_payloads_and_plain_collections_stay_opt_in()
    {
        var (compilation, result) = WpfComponentGeneratorTests.Compile("""
            using System;
            using System.Collections.ObjectModel;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Existing
            {
                [State] private ObservableCollection<int> rows = new();
                public int Total => Rows.Count;
                [Command] private Task SendAsync(IProgress<double> payload) => Task.CompletedTask;
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.Null(compilation.GetTypeByMetadataName("TypedXaml.Wpf.__TxItems"));
        Assert.Null(compilation.GetTypeByMetadataName("TypedXaml.Wpf.__TxBatch"));
        var model = compilation.GetTypeByMetadataName("Existing")!;
        Assert.Empty(model.GetMembers("DeferRowsNotifications"));
        Assert.Empty(Assert.Single(model.GetTypeMembers("ExistingAsyncCommand")).GetMembers("Progress"));
    }

    [Theory]
    [InlineData("[State(Batch=true)] private int quantity;")]
    [InlineData("[State(Batch=true)] private ObservableCollection<int> rows = new(); public int Count => Rows.Count; public void DeferRowsNotifications() {}")]
    [InlineData("[State] private ObservableCollection<int> rows = new(); [DependsOn(\"Rows[].Price\")] public int Total => Rows.Count;")]
    [InlineData("[Command(Progress=true)] Task Save(IProgress<int> progress) => Task.CompletedTask;")]
    [InlineData("[Command(Progress=true, AllowConcurrentExecutions=true)] Task Save(IProgress<double> progress) => Task.CompletedTask;")]
    [InlineData("[Command(Progress=true)] void Save() {}")]
    public void Invalid_collection_and_progress_contracts_report_TX2507(string members)
    {
        var (_, result) = WpfComponentGeneratorTests.Compile($$"""
            using System;
            using System.Collections.ObjectModel;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Draft { {{members}} }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507");
    }
}
