using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public partial class VirtualizationProbe : UserControl
{
    public VirtualizationProbe() => InitializeComponent();

    internal static void Run(bool scrollOnly)
    {
        // Exercise names that always fit, sometimes fit, or always need trimming.
        var rows = Enumerable.Range(0, 4096).Select(i => new LoanResult((i % 3) switch
        {
            0 => $"Kit {i:D4}",
            1 => $"Camera {i:D4} with bracket",
            _ => $"Camera {i:D4} with underwater inspection lights, spare batteries and mounting bracket"
        })).ToArray();
        var view = new VirtualizationProbe();
        var list = view.Loans;
        list.ItemsSource = rows;
        using var host = new HeadlessWindow(view, 400, 420);
        var panel = BindingSmoke.FindChild<VirtualizingStackPanel>(list)
            ?? throw new InvalidOperationException("Missing virtualizing panel.");
        Require(panel.ExtentHeight == rows.Length && panel.ViewportHeight >= 12 &&
            VirtualizingPanel.GetVirtualizationMode(list) == VirtualizationMode.Recycling,
            "Expected a recycling list with item scrolling.");

        int jumps = scrollOnly ? 256 : 24;
        int[] widths = scrollOnly ? [] : [304, 264, 144, 120, 104, 136, 280, 336];
        var seen = new ConditionalWeakTable<TextBlock, LoanResult>();
        var reference = new TextBlock { FontFamily = list.FontFamily, FontSize = list.FontSize };
        var naturalWidths = new double[rows.Length];
        // Keep early samples visible as well as sustained layout after tiered compilation.
        for (int pass = 0; pass <= 10; pass++)
        {
            long jumpBytes = 0, resizeBytes = 0;
            double jumpMs = 0, resizeMs = 0;
            int reused = 0, peak = 0, checks = 0;
            for (int step = 0; step < jumps; step++)
            {
                int offset = step * 157 % (rows.Length - 32);
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                panel.SetVerticalOffset(offset);
                list.UpdateLayout();
                HeadlessWindow.Pump();
                jumpMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                jumpBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;

                int realized = VisualTreeHelper.GetChildrenCount(panel);
                Require(realized >= 12 && realized <= panel.ViewportHeight + 3 &&
                    list.ItemContainerGenerator.ContainerFromIndex(offset) is ListBoxItem,
                    "Unexpected realized loan range.");
                peak = Math.Max(peak, realized);
                var labels = new (TextBlock Label, int Index)[realized];
                for (int i = 0; i < realized; i++)
                {
                    var item = (ListBoxItem)VisualTreeHelper.GetChild(panel, i);
                    int index = list.ItemContainerGenerator.IndexFromContainer(item);
                    var label = BindingSmoke.FindChild<TextBlock>(item)!;
                    Require(index >= 0, "A realized loan needs a matching collection entry.");
                    if (seen.TryGetValue(label, out var previous) && previous != rows[index]) reused++;
                    seen.AddOrUpdate(label, rows[index]);
                    if (naturalWidths[index] == 0)
                    {
                        reference.Text = rows[index].Equipment;
                        reference.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        naturalWidths[index] = reference.DesiredSize.Width;
                    }
                    labels[i] = (label, index);
                }
                Check();

                // Measure a resize sweep separately from the jump to fresh content.
                foreach (int width in widths)
                {
                    bytes = GC.GetAllocatedBytesForCurrentThread();
                    start = Stopwatch.GetTimestamp();
                    list.Width = width;
                    list.UpdateLayout();
                    HeadlessWindow.Pump();
                    resizeMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    resizeBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
                    Check();
                }

                void Check()
                {
                    foreach (var (label, index) in labels)
                    {
                        var available = label.ActualWidth - label.Padding.Left - label.Padding.Right;
                        bool clipped = naturalWidths[index] > available;
                        Require(label.IsLoaded && ReferenceEquals(label.DataContext, rows[index]) &&
                            label.Text == rows[index].Equipment &&
                            Equals(label.ToolTip, clipped ? rows[index].Equipment : null),
                            "A recycled loan must show its current name only when clipped.");
                        checks++;
                    }
                }
            }
            Require(reused > 0, "Scrolling must recycle actual label instances.");
            if (pass > 0)
                Console.WriteLine(FormattableString.Invariant($"Virtualization pass={pass} rows={rows.Length} jumps={jumps} resizes={jumps * widths.Length} peak={peak} reused={reused} checks={checks} jumpMs={jumpMs:F3} jumpBytes={jumpBytes} resizeMs={resizeMs:F3} resizeBytes={resizeBytes}"));
        }

        // Recheck an unchanged name with different formatting and available space.
        panel.SetVerticalOffset(0);
        list.UpdateLayout();
        HeadlessWindow.Pump();
        var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
        var camera = BindingSmoke.FindChild<TextBlock>(first)!;
        camera.FontSize = 32;
        Resize(320, true);
        camera.ClearValue(TextBlock.FontSizeProperty);
        Resize(328, false);
        camera.Padding = new Thickness(100, 0, 100, 0);
        Resize(336, true);

        void Resize(int width, bool clipped)
        {
            list.Width = width;
            list.UpdateLayout();
            HeadlessWindow.Pump();
            Require(Equals(camera.ToolTip, clipped ? rows[1].Equipment : null),
                "A font or padding change must affect clipping.");
        }
    }
}
