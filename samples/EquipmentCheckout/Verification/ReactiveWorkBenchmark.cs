#if CHECKOUT_VERIFY_REACTIVE
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TypedXaml.Wpf;

namespace EquipmentCheckout.Verification;

// Keep continuations on the measuring thread. The WPF workflow separately
// exercises the dispatcher, actual buttons, cancellation and the busy overlay.
internal static class ReactiveWorkBenchmark
{
    internal static void Run()
    {
        if (SynchronizationContext.Current is not null)
            throw new InvalidOperationException("Run the model benchmark before starting WPF.");
        var typed = new ReactiveBatch();
        var toolkit = new ToolkitBatch();
        var first = new BatchWork("TypedXaml", typed, typed.SubmitCommand, typed.SubmitCommand.ExecuteAsync,
            typed.StopCommand.ExecuteAsync, typed.StopCommand.Cancel, () => typed.StopCommand.CanBeCanceled);
        var second = new BatchWork("Toolkit", toolkit, toolkit.SubmitCommand, toolkit.SubmitCommand.ExecuteAsync,
            toolkit.StopCommand.ExecuteAsync, toolkit.StopCommand.Cancel, () => toolkit.StopCommand.CanBeCanceled);
        for (int round = 0; round <= 10; round++)
        {
            if (round % 2 == 0) first.Measure(round);
            second.Measure(round);
            if (round % 2 != 0) first.Measure(round);
        }
    }

    // Task.Delay dispatches its cancellation continuation to the pool, which
    // escapes thread-local allocation accounting. Complete this gate inline.
    internal static Task Pending(CancellationToken token)
    {
        var gate = new TaskCompletionSource();
        token.Register(() => gate.TrySetCanceled(token));
        return gate.Task;
    }

    private sealed class BatchWork
    {
        private readonly string name;
        private readonly IBatch model;
        private readonly ICommand submit;
        private readonly Func<object?, Task> execute, stop;
        private readonly Action cancel;
        private readonly Func<bool> canCancel;
        private readonly ObservableCollection<int> a = new(Enumerable.Range(0, 4096));
        private readonly ObservableCollection<int> b = new(Enumerable.Range(0, 2048));
        private int changes, guards;

        internal BatchWork(string name, IBatch model, ICommand submit, Func<object?, Task> execute,
            Func<object?, Task> stop, Action cancel, Func<bool> canCancel)
        {
            this.name = name;
            this.model = model;
            this.submit = submit;
            this.execute = execute;
            this.stop = stop;
            this.cancel = cancel;
            this.canCancel = canCancel;
            model.Rows = a;
            model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.Count)) changes++; };
            submit.CanExecuteChanged += (_, _) => guards++;
        }

        internal void Measure(int round)
        {
            const int count = 2000;
            long start = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                model.Gate = new TaskCompletionSource();
                var task = execute(null);
                if (task.IsCompleted || submit.CanExecute(null)) throw new InvalidOperationException(name + " did not suspend");
                model.Gate.SetResult();
                if (!task.IsCompletedSuccessfully || !submit.CanExecute(null)) throw new InvalidOperationException(name + " did not recover");
            }
            var pendingBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var pendingMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                var task = stop(null);
                if (!canCancel() || task.IsCompleted) throw new InvalidOperationException(name + " cancellation unavailable");
                cancel();
                if (!task.IsCanceled || canCancel()) throw new InvalidOperationException(name + " cancellation failed");
            }
            var cancelBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var cancelMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            const int edits = 10000;
            changes = guards = 0;
            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < edits / 2; i++)
            {
                a.Add(i);
                a.RemoveAt(a.Count - 1);
            }
            var editBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var editMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            CheckEdits();

            changes = guards = 0;
            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < edits; i++)
                model.Rows = i % 2 == 0 ? b : a;
            var swapBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var swapMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            b.Add(-1);
            b.RemoveAt(b.Count - 1);
            CheckEdits();
            if (round > 0)
                Console.WriteLine(JsonSerializer.Serialize(new { name, round, count, pendingMs, pendingBytes, cancelMs, cancelBytes,
                    edits, editMs, editBytes, swapMs, swapBytes }));

            void CheckEdits()
            {
                if (changes != edits || guards != edits || model.Count != 4096 || !submit.CanExecute(null))
                    throw new InvalidOperationException($"{name}: {changes} count changes and {guards} guard changes.");
            }
        }
    }
}

internal interface IBatch : INotifyPropertyChanged
{
    ObservableCollection<int> Rows { get; set; }
    int Count { get; }
    TaskCompletionSource Gate { get; set; }
}

internal sealed partial class ReactiveBatch : IBatch
{
    [State] public partial ObservableCollection<int> Rows { get; set; }
    public int Count => Rows.Count;
    public TaskCompletionSource Gate { get; set; } = null!;
    private bool HasRows => Count != 0;
    [Command(CanExecute = nameof(HasRows))] private Task SubmitAsync() => Gate.Task;
    [Command] private Task StopAsync(CancellationToken token) => ReactiveWorkBenchmark.Pending(token);
}

internal sealed partial class ToolkitBatch : ObservableObject, IBatch
{
    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private readonly NotifyCollectionChangedEventHandler handler;
    public ToolkitBatch() => handler = (_, _) => InvalidateRows();
    [ObservableProperty] public partial ObservableCollection<int> Rows { get; set; }
    public int Count => Rows.Count;
    public TaskCompletionSource Gate { get; set; } = null!;
    private bool HasRows => Count != 0;
    [RelayCommand(CanExecute = nameof(HasRows))] private Task SubmitAsync() => Gate.Task;
    [RelayCommand] private Task StopAsync(CancellationToken token) => ReactiveWorkBenchmark.Pending(token);

    partial void OnRowsChanged(ObservableCollection<int> oldValue, ObservableCollection<int> newValue)
    {
        if (oldValue is not null) oldValue.CollectionChanged -= handler;
        newValue.CollectionChanged += handler;
        InvalidateRows();
    }

    private void InvalidateRows()
    {
        OnPropertyChanged(CountChanged);
        SubmitCommand.NotifyCanExecuteChanged();
    }
}
#endif
