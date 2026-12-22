#if CHECKOUT_VERIFY_REACTIVE
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using TypedXaml.Wpf;

namespace EquipmentCheckout.Verification;

// Read the aggregate when notified, as a bound status label would. Each model
// gets its own identical rows. Exclude initialization and listener setup.
internal static class ReactiveItemsBenchmark
{
    internal static void Run()
    {
        var typed = new ReceiptSummary();
        var toolkit = new ToolkitSummary();
        var generated = new Work("TypedXaml", typed, typed.DeferLinesNotifications);
        var manual = new Work("Toolkit", toolkit, toolkit.Defer);
        for (int round = 0; round <= 10; round++)
        {
            if (round % 2 == 0) generated.Measure(round);
            manual.Measure(round);
            if (round % 2 != 0) generated.Measure(round);
        }
    }

    private sealed class Work
    {
        private readonly string name;
        private readonly IReceiptSummary model;
        private readonly Func<IDisposable> defer;
        private int reads, selected;

        internal Work(string name, IReceiptSummary model, Func<IDisposable> defer)
        {
            this.name = name;
            this.model = model;
            this.defer = defer;
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(model.SelectedCount)) return;
                selected = model.SelectedCount;
                reads++;
            };
        }

        internal void Measure(int round)
        {
            var lines = model.Lines;
            reads = 0;
            var start = Stopwatch.GetTimestamp();
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            foreach (var line in lines) line.Selected = true;
            var immediateBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var immediateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (reads != lines.Count || selected != lines.Count)
                throw new InvalidOperationException($"{name} lost live updates.");

            reads = 0;
            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            using (defer())
                foreach (var line in lines) line.Selected = false;
            var batchedBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var batchedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (reads != 1 || selected != 0)
                throw new InvalidOperationException($"{name} failed to coalesce selection changes.");
            if (round > 0)
                Console.WriteLine(JsonSerializer.Serialize(new { name, round, count = lines.Count,
                    immediateMs, immediateBytes, batchedMs, batchedBytes }));
        }
    }

    internal static ObservableCollection<ReceiptLine> CreateLines() =>
        new(Enumerable.Range(0, 1024).Select(_ => new ReceiptLine()));
}

internal interface IReceiptSummary : INotifyPropertyChanged
{
    ObservableCollection<ReceiptLine> Lines { get; }
    int SelectedCount { get; }
}

internal sealed partial class ReceiptSummary : IReceiptSummary
{
    [State(Batch = true)] private ObservableCollection<ReceiptLine> lines = ReactiveItemsBenchmark.CreateLines();
    [DependsOn("Lines[].Selected")] public int SelectedCount => Lines.Count(line => line.Selected);
}

// Explicit Toolkit comparison for the fixed rows in this workload. It does
// not implement the generated path's replacement or weak subscription logic.
internal sealed class ToolkitSummary : ObservableObject, IReceiptSummary
{
    private static readonly PropertyChangedEventArgs Changed = new(nameof(SelectedCount));
    private bool deferred;
    private bool dirty;
    public ObservableCollection<ReceiptLine> Lines { get; } = ReactiveItemsBenchmark.CreateLines();
    public int SelectedCount => Lines.Count(line => line.Selected);

    public ToolkitSummary()
    {
        foreach (var line in Lines) line.PropertyChanged += OnItemChanged;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReceiptLine.Selected)) return;
        if (deferred) dirty = true;
        else OnPropertyChanged(Changed);
    }

    public IDisposable Defer()
    {
        deferred = true;
        return new Scope(this);
    }

    private sealed class Scope(ToolkitSummary owner) : IDisposable
    {
        public void Dispose()
        {
            owner.deferred = false;
            if (!owner.dirty) return;
            owner.dirty = false;
            owner.OnPropertyChanged(Changed);
        }
    }
}
#endif
