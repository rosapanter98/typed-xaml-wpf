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

    private sealed class Work
    {
        private readonly string name;
        private readonly IUpload model;
        private readonly Func<object?, Task> execute;
        private int changes;

        internal Work(string name, IUpload model, Func<object?, Task> execute, INotifyPropertyChanged source)
        {
            this.name = name;
            this.model = model;
            this.execute = execute;
            source.PropertyChanged += (_, e) => { if (e.PropertyName == "Progress") changes++; };
        }

        internal void Measure(int round)
        {
            const int starts = 2000, reports = 100000;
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
                Console.WriteLine(JsonSerializer.Serialize(new { name, round, starts, startMs, startBytes, reports, reportMs, reportBytes }));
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

    [RelayCommand]
    private Task UploadAsync()
    {
        Progress = 0;
        return Gate.Task;
    }
}
#endif
