using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

public partial class SharedPathProbe : UserControl
{
    public SharedPathProbe() => InitializeComponent();

    // A snapshot feed may publish just its final revision. An editor or audit log
    // may need every notification, so only the producer makes that choice.
    internal static void MeasureWorker()
    {
        LayoutProbe.MeasureFeed();
        var contact = new LoanContact("Initial");
        var loan = new SharedLoan { Contact = contact };
        var view = new SharedPathProbe { DataContext = loan };
        using var host = new HeadlessWindow(view, 320, 200);
        var dispatcher = view.Dispatcher;
        var direct = view.Name1.GetBindingExpression(TextBlock.TextProperty) is null;
        Console.WriteLine($"Shared paths direct={direct}");
        var values = Enumerable.Range(0, 256).Select(i => $"Contact {i}").ToArray();
        for (int pass = 0; pass <= 5; pass++)
        {
            foreach (var snapshot in new[] { false, true })
            {
                contact.Refresh("Initial");
                HeadlessWindow.Pump();
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                var workerBytes = Task.Run(() =>
                {
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < values.Length; i++)
                    {
                        loan.Advance();
                        contact.Advance();
                        if (!snapshot || i == values.Length - 1)
                            contact.Name = values[i];
                    }
                    return GC.GetAllocatedBytesForCurrentThread() - allocated;
                }).GetAwaiter().GetResult();
                dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                var elapsed = Stopwatch.GetElapsedTime(start);
                var uiBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (view.Name1.Text != values[^1] || view.Name2.Text != values[^1] || view.City.Text != contact.City)
                    throw new InvalidOperationException("Missed a worker update to the shared contact.");
                if (pass > 0)
                    Console.WriteLine(FormattableString.Invariant($"Feed snapshot={snapshot} pass={pass} ms={elapsed.TotalMilliseconds:F3} worker={workerBytes} ui={uiBytes}"));
            }
        }
    }

    internal static void Measure()
    {
        var view = new SharedPathProbe();
        var model = new SharedLoan();
        var a = new LoanContact("Alice");
        var b = new LoanContact("Bob");
        view.DataContext = model;
        model.Contact = a;
        Pump();
        Check(a);
        using var host = new HwndSource(new HwndSourceParameters("Checkout listener probe")
            { WindowStyle = 0, Width = 300, Height = 200 });
        host.RootVisual = view;
        Pump();
        if (!view.IsLoaded) throw new InvalidOperationException("Probe not loaded");
        MeasureSwaps("Shared path", value => model.Contact = value, a, b, Check);
        var c = new LoanContact("Claire");
        var d = new LoanContact("Dave");
        model.Alternate = c;
        Pump();
        MeasureSwaps("Wide path with editor", value => model.Alternate = value, c, d, CheckWide);
        view.Editor.Text = "Edited";
        if (c.Name != "Edited") throw new InvalidOperationException("Editor did not write back");
        CheckWide(c);
        // Queue a worker notification, retire its registration, verify it does not overwrite d, then reuse c.
        Task.Run(() => c.Refresh("Queued")).GetAwaiter().GetResult();
        model.Alternate = d;
        Pump();
        CheckWide(d);
        model.Alternate = c;
        Pump();
        CheckWide(c);
        model.Alternate = null;
        Pump();
        if (view.Wide.Children.OfType<TextBlock>().Any(label => label.Text.Length != 0))
            throw new InvalidOperationException("Wide path did not clear");
        a.Refresh("Ada");
        Check(a);
        model.Contact = null;
        Pump();
        if (view.Name1.Text != "" || view.Name2.Text != "" || view.City.Text != "") throw new InvalidOperationException("Null did not clear");
        model.Contact = b;
        a.Refresh("stale");
        Check(b);
        // A target callback can replace the intermediate during a notification.
        bool swapped = false;
        view.Name1.IsEnabledChanged += (_, _) => { swapped = true; model.Contact = a; };
        b.Disable();
        if (!swapped) throw new InvalidOperationException("Reentrant replacement did not run");
        Check(a);
        host.RootVisual = null;
        Pump();
#if CHECKOUT_DIRECT
        if (a.Listeners != 0 || b.Listeners != 0 || c.Listeners != 0 || d.Listeners != 0) throw new InvalidOperationException("Listener retained on unload");
#endif

        void Check(LoanContact expected)
        {
            if (view.Name1.Text != expected.Name || view.Name2.Text != expected.Name ||
                view.City.Text != expected.City || view.Name1.IsEnabled != expected.Active)
                throw new InvalidOperationException("Stale shared path");
        }

        void CheckWide(LoanContact expected)
        {
            if (view.Editor.Text != expected.Name || view.Wide.Children.OfType<TextBlock>().Any(label => label.Text != expected.Name))
                throw new InvalidOperationException("Stale wide path");
        }

        static void MeasureSwaps(string label, Action<LoanContact> swap, LoanContact first, LoanContact second, Action<LoanContact> check)
        {
            int listeners = first.Listeners;
            Console.WriteLine($"{label} listeners: {listeners}");
            for (var pass = 0; pass < 6; pass++)
            {
                var timer = new Stopwatch();
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                timer.Start();
                for (int i = 0; i < 10000; i++)
                    swap((i & 1) == 0 ? second : first);
                timer.Stop();
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                check(first);
#if CHECKOUT_DIRECT
                if (second.Listeners != 0 || first.Listeners != listeners) throw new InvalidOperationException("Unexpected listener lifetime");
#endif
                Console.WriteLine($"Swap 10000: {timer.Elapsed.TotalMilliseconds:F2} ms, {bytes} B");
            }
        }

        static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
    }
}

public sealed class SharedLoan : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs RevisionChanged = new(nameof(Revision));
    public int Revision { get; private set; }
    internal void Advance()
    {
        Revision++;
        PropertyChanged?.Invoke(this, RevisionChanged);
    }

    private static readonly PropertyChangedEventArgs Changed = new(nameof(Contact));
    private LoanContact? contact;
    private static readonly PropertyChangedEventArgs AlternateChanged = new(nameof(Alternate));
    private LoanContact? alternate;
    public LoanContact? Alternate
    {
        get => alternate;
        set { alternate = value; PropertyChanged?.Invoke(this, AlternateChanged); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public LoanContact? Contact
    {
        get => contact;
        set { contact = value; PropertyChanged?.Invoke(this, Changed); }
    }
}

public sealed class LoanContact(string name) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs RevisionChanged = new(nameof(Revision));
    public int Revision { get; private set; }
    internal void Advance()
    {
        Revision++;
        PropertyChanged?.Invoke(this, RevisionChanged);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int Listeners => PropertyChanged?.GetInvocationList().Length ?? 0;
    public string Name
    {
        get => name;
        set
        {
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(City)));
        }
    }
    public string City => Name + " City";
    public bool Active { get; private set; } = true;
    public void Refresh(string value)
    {
        name = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public void Disable()
    {
        Active = false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
