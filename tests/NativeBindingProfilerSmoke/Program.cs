using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
#if TYPEDXAML_WPF_BINDING_PROFILER
using TypedXaml.Wpf.Diagnostics;
#endif

namespace ProfileProbe;

public partial class ProbeView : UserControl
{
    public ProbeView() => InitializeComponent();
}

public class Row : INotifyPropertyChanged
{
    private string name = "private-value";
    public bool Throw { get; set; }
    public int Reads { get; private set; }
    public string Name
    {
        get
        {
            Reads++;
            if (Throw) throw new InvalidOperationException("private-error");
            return name;
        }
    }
    public decimal Price => 4m;
    public int Quantity { get; private set; } = 2;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Rename(string value) { name = value; Raise(nameof(Name)); }
    public void Increment() { Quantity++; Raise(nameof(Quantity)); }
    protected void Raise(string member) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(member));
}

public sealed class Loan : Row
{
    public bool IsOverdue { get; private set; }
    public void MarkOverdue(bool value) { IsOverdue = value; Raise(nameof(IsOverdue)); }
}

public sealed class Model : Row
{
    public Row Child { get; private set; } = new();
    public Loan[] Rows { get; } = [new()];
    public int Divisor { get; private set; } = 1;
    public string Notes { get; set; } = "private-note";
    public void Replace() { Child = new(); Raise(nameof(Child)); }
    public void SetDivisor(int value) { Divisor = value; Raise(nameof(Divisor)); }
    public void NotifyNotes() => Raise(nameof(Notes));
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var enabled = args[0] == "enabled";
        Check((typeof(ProbeView).Assembly.GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler") != null) == enabled,
            "Unexpected profiler presence in compiled app.");
#if TYPEDXAML_WPF_BINDING_PROFILER
        Check(enabled, "Disabled build exposed the instrumentation symbol.");
        var focus = Keyboard.FocusedElement;
        var model = new Model();
        var view = new ProbeView { DataContext = model };
        var recycled = (TextBlock)((DataTemplate)view.Resources["RowTemplate"]).LoadContent();
        recycled.DataContext = model.Rows[0];
        using var host = new HwndSource(new HwndSourceParameters("Binding profile smoke")
            { WindowStyle = 0, ExtendedWindowStyle = 0x08000000, Width = 600, Height = 350 });
        host.RootVisual = view;
        Drain();
        var grid = (DataGrid)view.FindName("RowsGrid");
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var cell = (TextBlock)grid.Columns[0].GetCellContent(row);
        var total = (TextBlock)grid.Columns[1].GetCellContent(row);
        var first = Capture(args[1]);
        BindingProfiler.Reset();

        var initialReads = model.Reads;
        model.Rename("private-user");
        model.Throw = true;
        model.Rename("private-hidden");
        model.Throw = false;
        var old = model.Child;
        old.Rename("private-first");
        model.Replace();
        old.Rename("private-stale");
        model.Child.Rename("private-child");
        model.Increment();
        model.SetDivisor(0);
        model.SetDivisor(1);
        model.Notes = "private-changed";
        model.NotifyNotes();
        model.NotifyNotes();
        var item = model.Rows[0];
        item.MarkOverdue(true);
        item.MarkOverdue(true);
        item.MarkOverdue(false);
        item.Throw = true;
        item.Rename("private-failed");
        item.Throw = false;
        Task.Run(() =>
        {
            model.Rename("private-worker");
            item.Rename("private-worker-row");
            item.Increment();
        }).GetAwaiter().GetResult();
        Drain();

        Check(((TextBlock)view.FindName("Title")).Text == "private-worker", "Worker delivery lost.");
        Check(((TextBlock)view.FindName("Detail")).Text == "private-child", "Nested binding lost.");
        Check(((TextBlock)view.FindName("Total")).Text == "12", "Expression transfer lost.");
        Check(((TextBlock)view.FindName("Echo")).Text == "private-changed", "Named transfer lost.");
        Check(recycled.Text == "3", "Template transfer lost.");
        Check(cell.Text == "private-worker-row" && total.Text == "12.00", "Cell delivery lost.");
        var rows = Capture(args[1]);
        JsonElement Site(string engine, string member) => rows.Single(s =>
            s.GetProperty("engine").GetString() == engine && s.GetProperty("member").GetString() == member);
        var label = Site("direct", "Name");
        Check(Count(label, "evaluations") == 3 && model.Reads - initialReads == 3, "Profiler changed getter count.");
        Check(Count(label, "writes") == 3 && Count(label, "failures") == 1 && Count(label, "notifications") == 3,
            "Direct transfer counters are incorrect.");
        Check(Count(Site("direct", "Child.Name"), "notifications") == 3, "Stale nested notification counted.");
        Check(Count(Site("direct", "expression"), "evaluations") == 3 &&
              Count(Site("direct", "expression"), "failures") == 1, "Expression recovery count is incorrect.");
        Check(Count(Site("direct", "Notes"), "evaluations") == 2 && Count(Site("direct", "Notes"), "writes") == 1,
            "Skipped two-way target writes were counted.");
        Check(Count(Site("direct", "Text"), "notifications") > 0, "Named text notification was missed.");
        Check(Count(Site("direct", "Quantity"), "evaluations") == 1, "Template refresh was missed.");
        Check(Count(Site("direct-grid", "Name"), "failures") == 1, "Grid read failure missing.");
        Check(Count(Site("direct-grid", "expression"), "writes") == 1, "Grid expression transfer missing.");
        var trigger = Site("direct-trigger", "IsOverdue");
        Check(Count(trigger, "transitions") == 2 && Count(trigger, "evaluations") == 3,
            "The repeated True notification must not count as another trigger transition.");
        Check(rows.Any(s => s.GetProperty("engine").GetString() == "wpf" &&
                            s.GetProperty("evaluations").ValueKind == JsonValueKind.Null), "Missing WPF fallback.");
        Check(rows.Any(s => s.GetProperty("elapsedTicks").ValueKind == JsonValueKind.Number && Count(s, "elapsedTicks") > 0),
            "No measured refresh work.");

        BindingProfiler.Reset();
        // The UI cannot drain between these updates. One cell and one trigger
        // each have a pending delivery, even when the physical post is shared.
        Task.Run(() =>
        {
            item.Rename("private-one");
            item.Rename("private-two");
            item.MarkOverdue(true);
            item.MarkOverdue(true);
        }).GetAwaiter().GetResult();
        Drain();
        var burstPath = Path.ChangeExtension(args[1], ".burst.json");
        var burst = Capture(burstPath);
        var rule = burst.Single(site => site.GetProperty("engine").GetString() == "direct-trigger");
        Check(cell.Text == "private-two" && Count(rule, "evaluations") == 1 && Count(rule, "transitions") == 1,
            "Coalescing lost the latest cell or trigger change.");
        using var snapshot = JsonDocument.Parse(File.ReadAllText(burstPath));
        var queue = snapshot.RootElement.GetProperty("dispatcher");
        Check(Count(queue, "arrivals") == 4 && Count(queue, "merged") == 2 && Count(queue, "deliveries") == 2 &&
            Count(queue, "canceled") == 0 && Count(queue, "waitTicks") > 0 &&
            queue.GetProperty("waitBuckets").EnumerateArray().Sum(value => value.GetInt64()) == 2,
            $"Unexpected logical delivery counters {queue}");
#if TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE
        Check(Count(queue, "posts") == 1, $"Expected one shared post {queue}");
#else
        Check(Count(queue, "posts") == 2, $"Expected separate cell and trigger posts {queue}");
#endif

        for (var i = 0; i < 32; i++)
        {
            var replacement = new Model();
            view.DataContext = replacement;
            recycled.DataContext = replacement.Rows[0];
        }
        Drain();
        BindingProfiler.Reset();
        model.Rename("private-detached");
        model.Child.Rename("private-detached-child");
        item.Increment();
        item.MarkOverdue(false);
        Drain();
        var reset = Capture(Path.ChangeExtension(args[1], ".reset.json"));
        Check(rows.Length == first.Length && reset.Length == first.Length, "Site list grew during view recycling.");
        Check(reset.Where(s => s.GetProperty("engine").GetString() != "wpf")
            .All(s => Count(s, "evaluations") == 0 && Count(s, "notifications") == 0), "Detached model was still observed.");
        Check(ReferenceEquals(Keyboard.FocusedElement, focus), "Keyboard focus changed.");
        host.RootVisual = null;
#endif
    }

#if TYPEDXAML_WPF_BINDING_PROFILER
    private static JsonElement[] Capture(string path)
    {
        BindingProfiler.Save(path);
        var text = File.ReadAllText(path);
        Check(!text.Contains("private-", StringComparison.Ordinal) && !text.Contains("InvalidOperationException", StringComparison.Ordinal),
            "Profile leaked application data.");
        using var report = JsonDocument.Parse(text);
        var root = report.RootElement;
        Check(root.GetProperty("schemaVersion").GetInt32() == 2 && !root.GetProperty("truncated").GetBoolean() &&
            root.GetProperty("timestampFrequency").GetInt64() == System.Diagnostics.Stopwatch.Frequency, "Invalid report header.");
        var rows = root.GetProperty("bindings").EnumerateArray().Select(s => s.Clone()).ToArray();
        Check(rows.All(s => s.GetProperty("file").GetString() == "ProbeView.xaml" &&
            Count(s, "line") > 0 && Count(s, "column") > 0), "Missing source locations.");
        Check(rows.All(s => s.GetProperty("documentHash").GetString()?.Length == 64 &&
            s.GetProperty("siteId").GetString()?.Length == 64 &&
            (s.GetProperty("engine").GetString() == "direct-trigger") ==
            (s.GetProperty("transitions").ValueKind == JsonValueKind.Number)),
            "Missing profile identity or a transition count on an unrelated site.");
        return rows;
    }

    private static long Count(JsonElement site, string name) => site.GetProperty(name).GetInt64();
    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
#endif

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
