using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

// Run with Test-CheckoutPopups.ps1 -AppDll <ControlsSmoke.dll> -Probe FormEditing.
internal static class FormEditingProbe
{
    private sealed class Line : INotifyPropertyChanged
    {
        internal static int Reads;
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Quantity { get { Reads++; return field; } set; } = 1;
        public bool Returned { get { Reads++; return field; } set; }
        public TimeSpan Duration { get { Reads++; return field; } set; } = TimeSpan.FromHours(1);

        [Required]
        public string Name
        {
            get { Reads++; return field; }
            set
            {
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Name)));
            }
        } = "Ada";
    }

    internal static async Task Run()
    {
        foreach (int count in new[] { 4, 50, 200 }) await Measure(count);
    }

    private static async Task Measure(int count)
    {
        // Distinct detail rows share one form. Edit the last field so an early dirty
        // field cannot mask the cost of reading unrelated properties on every key.
        var rows = Enumerable.Range(0, (count + 3) / 4).Select(_ => new Line()).ToArray();
        var summary = new ChangeSummary();
        var form = new Form { Edit = rows, Children = { summary, new ValidationSummary() } };
        string[] paths = [nameof(Line.Name), nameof(Line.Quantity), nameof(Line.Duration), nameof(Line.Returned)];
        for (int i = count - 1; i >= 0; i--)
            form.Children.Add(new Field { DataContext = rows[i / 4], Bind = paths[i % 4] });
        var window = new Window
        {
            ShowInTaskbar = false, ShowActivated = false, Width = 580, Height = 520,
            Content = new ScrollViewer { Content = form }
        };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var input = (TextBox)((Field)form.Children[form.Children.Count - 1]).Editor!;
            string[] cycle = ["Ada ", "Ada L", "Ada Li", "Ada L", "", "Ada"];
            const int edits = 120;
            var settled = new double[edits];
            var immediate = new double[edits];
            for (int pass = 0; pass <= 4; pass++)
            {
                int reads = 0;
                long bytes = 0;
                for (int i = 0; i < edits; i++)
                {
                    string value = cycle[i % cycle.Length];
                    Line.Reads = 0;
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    input.Text = value;
                    immediate[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                    bool dirty = form.IsDirty;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    settled[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                    bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                    reads += Line.Reads;
                    if (dirty != (value != "Ada") || dirty != form.IsDirty || form.HasErrors != (value.Length == 0) ||
                        summary.Items.Count != (dirty ? 1 : 0) || rows[0].Name != (value.Length == 0 ? "Ada L" : value))
                        throw new InvalidOperationException($"Form with {count} fields lost edit {i}.");
                }
                if (pass == 0) continue;
                Array.Sort(immediate);
                Array.Sort(settled);
                Console.WriteLine(FormattableString.Invariant(
                    $"Form fields={count} pass={pass} edits={edits} reads={reads} bytes={bytes} immediateMedianUs={immediate[edits / 2]:F2} settledMedianUs={settled[edits / 2]:F2} settledP95Us={settled[edits * 95 / 100 - 1]:F2}"));
            }
        }
        finally { window.Close(); }
    }
}
