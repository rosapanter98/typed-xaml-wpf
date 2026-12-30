using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace LatestSnapshotSmoke;

// The producer waits for the last applied frame of each burst. Each case
// receives identical immutable inputs. Latency covers the two text properties
// and the trigger on the UI thread, not physical scan-out to a monitor.
internal static class SnapshotBenchmark
{
    private enum Mode { StockEveryUpdate, StockLatest, DirectLatest }

    private sealed record Result(int Applied, long Posts, long Superseded, double Milliseconds, double P95AgeUs);

    internal static void Run()
    {
        Console.WriteLine("burst,round,mode,published,applied,posts,superseded,elapsed_ms,p95_applied_age_us");
        var modes = Enum.GetValues<Mode>();
        foreach (var burst in new[] { 1, 127 })
        {
            var count = burst == 1 ? 512 : burst * 64;
            var frames = Enumerable.Range(0, count + 1).Select(Reading.Create).ToArray();
            // One untimed warm-up and six balanced rounds per case.
            for (var round = -1; round < 6; round++)
            for (var position = 0; position < modes.Length; position++)
            {
                var index = round < 0 ? position : (round / 2 + (round % 2 == 0 ? position : 2 - position)) % 3;
                var mode = modes[index];
                var result = Measure(frames, burst, mode);
                if (round >= 0)
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{burst},{round + 1},{mode},{count},{result.Applied},{result.Posts},{result.Superseded},{result.Milliseconds:F3},{result.P95AgeUs:F3}"));
            }
        }
    }

    private static Result Measure(Reading[] frames, int burst, Mode mode)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var perUpdate = new DispatcherFeed(dispatcher, frames[0]);
        using var latest = new LatestSnapshot<Reading>(frames[0], dispatcher);
        var every = mode == Mode.StockEveryUpdate;
        INotifyPropertyChanged source = every ? perUpdate : latest;
        var display = new Display();
        using var host = display.Attach(source, stock: mode != Mode.DirectLatest);
        display.VerifyRendered(frames[0]);

        using var applied = new AutoResetEvent(false);
        var arrivals = new long[frames.Length];
        var ages = new long[frames.Length - 1];
        var deliveries = 0;
        var previous = 0;
        long end = 0, start = 0;
        source.PropertyChanged += Inspect;
        var loop = new DispatcherFrame();
        var producer = Task.Run(() =>
        {
            try
            {
                start = Stopwatch.GetTimestamp();
                for (var i = 1; i < frames.Length; i++)
                {
                    arrivals[i] = Stopwatch.GetTimestamp();
                    if (every) perUpdate.Publish(frames[i]);
                    else latest.Publish(frames[i]);
                    if (i % burst == 0 && !applied.WaitOne(TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("The last frame in a burst was not applied.");
                }
            }
            finally
            {
                dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => loop.Continue = false));
            }
        });
        Dispatcher.PushFrame(loop);
        producer.GetAwaiter().GetResult();
        source.PropertyChanged -= Inspect;
        display.VerifyRendered(frames[^1]);
        var stats = latest.GetStatistics();
        Program.Check(previous == frames.Length - 1 &&
            (every ? deliveries == previous : latest.Revision == previous && stats.Published == previous &&
             stats.Delivered == deliveries && stats.DispatcherPosts == deliveries &&
             deliveries + stats.Superseded == previous && stats.Discarded == 0),
            "The delivery totals do not describe the displayed snapshots.");
        Array.Sort(ages, 0, deliveries);
        return new(deliveries, every ? previous : stats.DispatcherPosts, stats.Superseded,
            Stopwatch.GetElapsedTime(start, end).TotalMilliseconds,
            ages[(int)Math.Ceiling(deliveries * .95) - 1] * 1_000_000d / Stopwatch.Frequency);

        void Inspect(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "Current") return;
            var current = every ? perUpdate.Current : latest.Current;
            Program.Check(current.Id > previous && display.Matches(current), "Mixed, stale or incomplete frame.");
            end = Stopwatch.GetTimestamp();
            ages[deliveries++] = end - arrivals[current.Id];
            previous = current.Id;
            if (previous % burst == 0) applied.Set();
        }
    }

    private sealed class DispatcherFeed(Dispatcher dispatcher, Reading initial) : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs Changed = new(nameof(Current));
        public event PropertyChangedEventHandler? PropertyChanged;
        public Reading Current { get; private set; } = initial;

        internal void Publish(Reading next) =>
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Current = next;
                PropertyChanged?.Invoke(this, Changed);
            }));
    }
}
