#if CHECKOUT_VERIFY_GRID38
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

#if CHECKOUT_VERIFY_GRID39
public partial class GridHeader39 : DataGrid
{
    public GridHeader39() => InitializeComponent();
}
#endif

internal static partial class GridStress
{
    private sealed partial class WorkflowRun
    {
        internal void TypeInHeader()
        {
            Require(CheckoutProbeDesktop.IsPrivate(), "Use the private Checkout desktop.");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var model = new WorkflowLoans(count, seed);
#if CHECKOUT_VERIFY_GRID39
            var grid = new GridHeader39();
            const int delay = 120;
#else
            var grid = new GridWorkflowHeaders();
            const int delay = 0;
#endif
            using var host = Host(grid, model);
            var input = HeadlessWindow.Descendants<TextBox>(Header(grid, 0)).Single();
            string[] prefixes = ["c", "ca", "cam", "came", "camer", "camera"];
            var waits = new Samples();
            var settle = new Samples();
            var burst = new Samples();
            int resets = 0;
            const int warmup = 3, interval = 70;
            for (int step = -warmup; step < steps; step++)
            {
                var frame = new DispatcherFrame();
                var dispatcher = grid.Dispatcher;
                var timeout = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromSeconds(5) };
                timeout.Tick += (_, _) => frame.Continue = false;
                var last = default(Sample);
                bool done = false;
                void OnChange(object? sender, NotifyCollectionChangedEventArgs args)
                {
                    if (args.Action != NotifyCollectionChangedAction.Reset) return;
                    if (step >= 0) resets++;
                    if (input.Text != prefixes[^1]) return;
                    dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                    {
                        done = true;
                        frame.Continue = false;
                    }));
                }

                // Schedule independently of UI progress. This measures dispatcher wait,
                // including queued input, without sending real keystrokes to the desktop.
                var items = (INotifyCollectionChanged)grid.Items;
                items.CollectionChanged += OnChange;
                timeout.Start();
                using var stop = new CancellationTokenSource();
                var begin = Sample.Start();
                var producer = Task.Run(async () =>
                {
                    for (int index = 0; index < prefixes.Length; index++)
                    {
                        var remaining = index * interval - Stopwatch.GetElapsedTime(begin.Timestamp).TotalMilliseconds;
                        if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining), stop.Token);
                        string prefix = prefixes[index];
                        var posted = Stopwatch.GetTimestamp();
                        _ = dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                        {
                            var delivered = Sample.Start();
                            if (step >= 0) waits.Add(new Sample(posted, delivered.Bytes), delivered);
                            if (prefix == prefixes[^1]) last = delivered;
                            input.SetCurrentValue(TextBox.TextProperty, prefix);
                        }));
                    }
                });
                try { Dispatcher.PushFrame(frame); }
                finally
                {
                    timeout.Stop();
                    items.CollectionChanged -= OnChange;
                    if (!done) stop.Cancel();
                }
                var end = Sample.Start();
                producer.GetAwaiter().GetResult();
                var expected = (count + 2) / 3;
                Require(done && last.Timestamp != 0 && grid.Items.Count == expected &&
                    ReferenceEquals(grid.Items[0], model.Rows[0]) &&
                    ReferenceEquals(grid.Items[expected - 1], model.Rows[(expected - 1) * 3]), "Wrong header results.");
                if (step >= 0)
                {
                    burst.Add(begin, end);
                    settle.Add(last, end);
                }
                CheckRealization(grid);
                input.SetCurrentValue(TextBox.TextProperty, "");
                HeadlessWindow.Pump();
                Require(grid.Items.Count == count, "Clearing text must reset immediately.");
            }
            Console.WriteLine("GRID " + JsonSerializer.Serialize(new
            {
                Grid = "HeaderTyping", Rows = count, Steps = steps, Seed = seed, Warmup = warmup, IntervalMs = interval,
                DelayMs = delay, Resets = resets, PeakRealized = peak, InputWait = waits.Summary(),
                FromLastInput = settle.Summary(), Burst = burst.Summary()
            }));
        }
    }
}
#endif
