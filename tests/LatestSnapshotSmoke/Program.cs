using System.ComponentModel;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace LatestSnapshotSmoke;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args is not ["--verify" or "--measure"])
                throw new ArgumentException("Supply --verify or --measure.");
            VerifyBurst();
            VerifyReentrancy();
            VerifyDispatcherCancellation();
            VerifyConcurrency();
            VerifyClose();
            VerifyWpf();
            new ScopedDisplay().VerifyNestedDispatch();
            if (args is ["--measure"]) SnapshotBenchmark.Run();
            else Console.WriteLine("LatestSnapshot verification passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    }

    internal static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    internal static void Drain() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void VerifyBurst()
    {
        Throws<ArgumentNullException>(() => new LatestSnapshot<Reading>(null!));
        var owner = Dispatcher.CurrentDispatcher;
        using var feed = new LatestSnapshot<Reading>(Reading.Create(0), owner);
        Throws<ArgumentNullException>(() => feed.Publish(null!));
        var changes = new List<string?>();
        PropertyChangedEventHandler observe = (_, e) =>
        {
            owner.VerifyAccess();
            changes.Add(e.PropertyName);
        };
        feed.PropertyChanged += observe;
        feed.PropertyChanged += observe;
        feed.PropertyChanged -= observe;
        Task.Run(() =>
        {
            Throws<InvalidOperationException>(() => _ = feed.Current);
            Throws<InvalidOperationException>(() => _ = feed.Revision);
            for (var i = 1; i <= 4096; i++) Check(feed.Publish(Reading.Create(i)) == i, "Unexpected revision.");
        }).GetAwaiter().GetResult();
        Check(feed.Current.Id == 0 && feed.Revision == 0 && changes.Count == 0, "A worker changed UI state.");
        Drain();
        Check(changes.SequenceEqual(["Current", "Revision"]) && feed.Revision == 4096 && feed.Current.Id == 4096 &&
            feed.GetStatistics() == new LatestSnapshotStatistics(4096, 1, 4095, 1, 0), "Burst did not coalesce.");
        feed.PropertyChanged -= observe;
        feed.Publish(feed.Current);
        Drain();
        Check(changes.Count == 2 && feed.Revision == 4097, "Removed listener or repeated reference was mishandled.");
    }

    private static void VerifyReentrancy()
    {
        using var feed = new LatestSnapshot<Reading>(Reading.Create(0));
        var seen = new List<int>();
        feed.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != "Current" || feed.Revision != 1) return;
            feed.Publish(Reading.Create(2));
            Task.Run(() => feed.Publish(Reading.Create(3))).GetAwaiter().GetResult();
            Drain(); // A dialog or nested loop must not advance a partially observed publication.
            Check(feed.Revision == 1 && feed.Current.Id == 1, "Nested dispatch tore a notification.");
        };
        feed.PropertyChanged += (_, _) => seen.Add(feed.Current.Id);
        feed.Publish(Reading.Create(1));
        Drain();
        // The nested pump can complete the outer idle marker before the
        // in-flight notification returns and schedules the next delivery.
        Drain();
        Check(seen.SequenceEqual([1, 1, 3, 3]) && feed.GetStatistics() == new LatestSnapshotStatistics(3, 2, 1, 2, 0),
            $"Unexpected reentrant sequence [{string.Join(',', seen)}], {feed.GetStatistics()}.");

        var events = new List<string?>();
        feed.PropertyChanged += Detach;
        feed.Publish(Reading.Create(4));
        Drain();
        Check(events.SequenceEqual(["Current"]), "A removed Current listener received a stale Revision event.");

        void Detach(object? sender, PropertyChangedEventArgs e)
        {
            events.Add(e.PropertyName);
            feed.PropertyChanged -= Detach;
        }
    }

    private static void VerifyDispatcherCancellation()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var feed = new LatestSnapshot<Reading>(Reading.Create(0));
        int posts = 0;
        dispatcher.Hooks.OperationPosted += Cancel;
        try
        {
            feed.Publish(Reading.Create(1));
            Drain();
            Check(posts == 2 && feed.Revision == 2 && feed.Current.Id == 2 &&
                feed.GetStatistics() == new LatestSnapshotStatistics(2, 1, 1, 2, 0),
                "Retry lost a newer snapshot posted by a dispatcher hook.");
            feed.Publish(Reading.Create(3));
            Drain();
            Check(posts == 5 && feed.GetStatistics() == new LatestSnapshotStatistics(3, 1, 1, 5, 1),
                "Continuous cancellation should be bounded and counted.");
            feed.Publish(Reading.Create(4));
            Drain();
            Check(feed.Revision == 4 && feed.Current.Id == 4, "A canceled delivery poisoned the next publication.");
            feed.Publish(Reading.Create(5));
            Drain();
            Check(posts == 7 && feed.Revision == 4 && feed.GetStatistics() == new LatestSnapshotStatistics(5, 2, 1, 7, 2),
                "Disposing from a dispatch hook left work queued.");
        }
        finally { dispatcher.Hooks.OperationPosted -= Cancel; }

        void Cancel(object? sender, DispatcherHookEventArgs args)
        {
            if (args.Operation.Priority != DispatcherPriority.Background) return;
            posts++;
            if (posts == 1) feed.Publish(Reading.Create(2));
            if (posts is 1 or 3 or 4 or 5) args.Operation.Abort();
            if (posts == 7) feed.Dispose();
        }
    }

    private static void VerifyConcurrency()
    {
        const int count = 12000;
        using var feed = new LatestSnapshot<Reading>(Reading.Create(0));
        var byRevision = new Reading[count + 1];
        var observed = new List<(long Revision, Reading Reading)>();
        feed.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Current") observed.Add((feed.Revision, feed.Current));
        };
        var producers = Task.Run(() => Parallel.For(1, count + 1, i =>
        {
            var next = Reading.Create(i);
            byRevision[feed.Publish(next)] = next;
        }));
        while (!producers.IsCompleted) Drain();
        producers.GetAwaiter().GetResult();
        Drain();
        var counts = feed.GetStatistics();
        Check(feed.Revision == count && ReferenceEquals(feed.Current, byRevision[count]) &&
            counts.Delivered == observed.Count && counts.Superseded + counts.Delivered == count &&
            counts.DispatcherPosts == counts.Delivered, "The last concurrent publication was lost.");
        long previous = 0;
        foreach (var (number, reading) in observed)
        {
            Check(number > previous && ReferenceEquals(reading, byRevision[number]), "A delivered revision was torn.");
            previous = number;
        }
    }

    private static void VerifyClose()
    {
        var feed = new LatestSnapshot<Reading>(Reading.Create(0));
        feed.PropertyChanged += (_, _) => throw new InvalidOperationException("A canceled update escaped disposal.");
        feed.Publish(Reading.Create(1));
        Task.Run(feed.Dispose).GetAwaiter().GetResult();
        feed.Dispose();
        Drain();
        Throws<ObjectDisposedException>(() => feed.Publish(Reading.Create(2)));
        Check(feed.Current.Id == 0 && feed.GetStatistics().Discarded == 1, "Pending snapshot survived disposal.");

        LatestSnapshot<Reading>? retired = null;
        var thread = new Thread(() =>
        {
            retired = new LatestSnapshot<Reading>(Reading.Create(0));
            retired.Publish(Reading.Create(1));
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Check(thread.Join(TimeSpan.FromSeconds(10)), "Dispatcher did not shut down.");
        Throws<ObjectDisposedException>(() => retired!.Publish(Reading.Create(2)));
        Check(retired!.GetStatistics().Discarded == 1, "Shutdown retained a queued snapshot.");
        retired.Dispose();
    }

    private static void VerifyWpf()
    {
        using var first = new LatestSnapshot<Reading>(Reading.Create(0));
        using var second = new LatestSnapshot<Reading>(Reading.Create(1));
        var display = new Display();
        using var host = display.Attach(first, stock: false);
        display.VerifyRendered(first.Current);
        first.Publish(Reading.Create(2));
        ((Dashboard)display.DataContext).Feed = second;
        Drain();
        display.VerifyRendered(second.Current);
        Task.Run(() =>
        {
            for (var id = 2; id <= 1001; id++) second.Publish(Reading.Create(id));
        }).GetAwaiter().GetResult();
        Drain();
        display.VerifyRendered(second.Current);
        Check(second.Current.Id == 1001 && first.Current.Id == 2, "Feed replacement leaked the wrong current snapshot.");
        display.DataContext = new object();
        Drain();
        Check(display.Surface.Content is null, "A mismatched context retained stale content.");
        display.DataContext = new Dashboard(first);
        Drain();
        display.VerifyRendered(first.Current);
    }
}
