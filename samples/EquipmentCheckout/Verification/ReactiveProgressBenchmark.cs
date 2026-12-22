#if CHECKOUT_VERIFY_REACTIVE
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TypedXaml.Wpf;

namespace EquipmentCheckout.Verification;

// Measure same-thread delivery separately from starting and retiring a reporter.
// The Checkout workflow covers background delivery on a real WPF dispatcher.
internal static class ReactiveProgressBenchmark
{
    internal static void Run()
    {
        if (SynchronizationContext.Current is not null)
            throw new InvalidOperationException("Run the model benchmark before starting WPF.");
        var typed = new ReceiptUpload();
        var toolkit = new ToolkitUpload();
        var generated = new Work("TypedXaml", typed, typed.UploadCommand.ExecuteAsync, typed.UploadCommand);
        var manual = new Work("Toolkit", toolkit, toolkit.UploadCommand.ExecuteAsync, toolkit);
        for (int round = 0; round <= 10; round++)
        {
            if (round % 2 == 0) generated.Measure(round);
            manual.Measure(round);
            if (round % 2 != 0) generated.Measure(round);
        }
    }

    // Independent models let us time ExecuteAsync alone. Warm both command
    // instances before measuring and keep gate creation and retirement outside.
    private sealed class Startup
    {
        private readonly IUpload[] models = new IUpload[100];
        private readonly Func<object?, Task>[] actions = new Func<object?, Task>[100];
        private readonly Task[] operations = new Task[100];

        internal Startup(bool toolkit, bool progress)
        {
            for (int i = 0; i < models.Length; i++)
            {
                if (toolkit)
                {
                    var model = new ToolkitUpload();
                    models[i] = model;
                    actions[i] = progress ? model.UploadCommand.ExecuteAsync : model.PlainCommand.ExecuteAsync;
                }
                else
                {
                    var model = new ReceiptUpload();
                    models[i] = model;
                    actions[i] = progress ? model.UploadCommand.ExecuteAsync : model.PlainCommand.ExecuteAsync;
                }
            }
        }

        internal (double Ms, long Bytes) Measure(int count)
        {
            long ticks = 0, bytes = 0;
            for (int n = 0; n < count; n += models.Length)
            {
                foreach (var model in models) model.Gate = new TaskCompletionSource();
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < actions.Length; i++) operations[i] = actions[i](null);
                ticks += Stopwatch.GetTimestamp() - start;
                bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                for (int i = 0; i < operations.Length; i++)
                {
                    if (operations[i].IsCompleted) throw new InvalidOperationException("Expected a pending command.");
                    models[i].Gate.SetResult();
                    if (!operations[i].IsCompletedSuccessfully) throw new InvalidOperationException("Command failed to retire.");
                }
            }
            return (ticks * 1000d / Stopwatch.Frequency, bytes);
        }
    }

    private sealed class Work
    {
        private readonly string name;
        private readonly IUpload model;
        private readonly Func<object?, Task> execute;
        private readonly Startup plain, progress;
        private int changes;

        internal Work(string name, IUpload model, Func<object?, Task> execute, INotifyPropertyChanged source)
        {
            plain = new Startup(model is ToolkitUpload, false);
            progress = new Startup(model is ToolkitUpload, true);
            this.name = name;
            this.model = model;
            this.execute = execute;
            source.PropertyChanged += (_, e) => { if (e.PropertyName == "Progress") changes++; };
        }

        internal void Measure(int round)
        {
            const int starts = 2000, reports = 100000;
            var (plainMs, plainBytes) = plain.Measure(starts);
            var (progressMs, progressBytes) = progress.Measure(starts);
            long start = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < starts; i++)
            {
                model.Gate = new TaskCompletionSource();
                var operation = execute(null);
                if (operation.IsCompleted) throw new InvalidOperationException(name + " did not suspend");
                model.Gate.SetResult();
                if (!operation.IsCompletedSuccessfully) throw new InvalidOperationException(name + " did not finish");
            }
            var startBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var startMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            model.Gate = new TaskCompletionSource();
            var pending = execute(null);
            var reporter = model.Reporter;
            changes = 0;
            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < reports; i++) reporter.Report(i % 100 + 1);
            var reportBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var reportMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            model.Gate.SetResult();
            if (!pending.IsCompletedSuccessfully || changes != reports || model.Progress != 100)
                throw new InvalidOperationException(name + " lost progress updates");
            if (round > 0)
                Console.WriteLine(JsonSerializer.Serialize(new { name, round, starts, plainMs, plainBytes, progressMs, progressBytes,
                    startMs, startBytes, reports, reportMs, reportBytes }));
        }
    }
}

internal interface IUpload
{
    TaskCompletionSource Gate { get; set; }
    IProgress<double> Reporter { get; }
    double Progress { get; }
}

internal sealed partial class ReceiptUpload : IUpload
{
    public TaskCompletionSource Gate { get; set; } = null!;
    public IProgress<double> Reporter { get; private set; } = null!;
    public double Progress => UploadCommand.Progress;

    [Command] private Task PlainAsync() => Gate.Task;

    [Command(Progress = true)]
    private Task UploadAsync(IProgress<double> progress)
    {
        Reporter = progress;
        return Gate.Task;
    }
}

// The fixed Toolkit reporter updates the model directly. It does not marshal
// worker callbacks or reject late reports from an earlier execution.
internal sealed partial class ToolkitUpload : ObservableObject, IUpload, IProgress<double>
{
    public TaskCompletionSource Gate { get; set; } = null!;
    public IProgress<double> Reporter => this;
    [ObservableProperty] public partial double Progress { get; set; }
    public void Report(double value) => Progress = value;

    [RelayCommand] private Task PlainAsync() => Gate.Task;

    [RelayCommand]
    private Task UploadAsync()
    {
        Progress = 0;
        return Gate.Task;
    }
}
#endif
