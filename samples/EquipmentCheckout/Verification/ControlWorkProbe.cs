#if CHECKOUT_CONTROLS_25 && CHECKOUT_VERIFY_COMPONENTS
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TypedXaml.Wpf.Controls;

namespace EquipmentCheckout.Verification;

internal static class ControlWorkProbe
{
    internal static void MeasureFiltering()
    {
        var grid = new PropertyGrid { ShowCategories = true, SelectedObject = new CheckoutDraft { Equipment = "Lens" } };
        using var host = new HeadlessWindow(grid, 600, 480);
        var header = grid.Rows.OfType<TextBlock>().Single();
        var field = grid.Fields.Single(f => f.Bind == nameof(CheckoutDraft.Equipment));
        var editor = field.Editor;
        // Each prefix matches the same field. A stable result shouldn't require another layout.
        string[] filters = ["eq", "equ", "equi", "equip", "equipm", "equipme", "equipmen", "equipment"];
        grid.Filter = filters[^1];
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        int layouts = 0;
        void CountLayout(object? sender, EventArgs e) => layouts++;
        grid.LayoutUpdated += CountLayout;
        try
        {
            for (int pass = 0; pass <= 5; pass++)
            {
                layouts = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 256; i++)
                {
                    grid.Filter = filters[i % filters.Length];
                    grid.UpdateLayout();
                    HeadlessWindow.Pump();
                }
                var elapsed = Stopwatch.GetElapsedTime(start);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                AppSmoke.Require(header.Visibility == Visibility.Visible && ReferenceEquals(field.Editor, editor) &&
                    grid.Fields.Single(f => f.Visibility == Visibility.Visible) == field,
                    "Filtering should preserve the matching loan field, editor and category.");
                if (pass > 0)
                    Console.WriteLine(FormattableString.Invariant(
                        $"Filter pass={pass} layouts={layouts} ms={elapsed.TotalMilliseconds:F3} bytes={bytes}"));
            }
        }
        finally { grid.LayoutUpdated -= CountLayout; }
    }

    internal static void Run()
    {
        const int kept = 12, edits = 40;
        var rows = Enumerable.Range(0, kept + 1).Select(i => new ProbeOption(i, $"Kit {i}")).ToArray();
        var selected = new ObservableCollection<ProbeOption>(rows.Take(kept));
        var picker = new MultiSelectComboBox { DisplayMemberPath = nameof(ProbeOption.Caption) };
        picker.SetBinding(MultiSelectComboBox.ItemsSourceProperty, new Binding { Source = rows });
        picker.SetBinding(MultiSelectComboBox.SelectedItemsProperty, new Binding { Source = selected });
        using var host = new HeadlessWindow(picker, 720, 240);
        var chips = (Panel)picker.Template.FindName("PART_Chips", picker);
        var options = (ListBox)picker.Template.FindName("PART_Options", picker);
        var previous = chips.Children.Cast<Button>().ToArray();

        for (int pass = 0; pass <= 5; pass++)
        {
            int retained = 0;
            HeadlessWindow.Pump();
            long bytes = 0;
            var elapsed = TimeSpan.Zero;
            for (int edit = 0; edit < edits; edit++)
            {
                // Alternate list selection and insertion in the bound collection. Remove via the chip.
                bool adding = edit % 2 == 0;
                int index = edit / 2 % 2 == 0 ? kept : edit / 4 % kept;
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                if (!adding) ((Button)chips.Children[index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else if (index == kept) options.SelectedItems.Add(rows[kept]);
                else selected.Insert(index, rows[kept]);
                picker.UpdateLayout();
                HeadlessWindow.Pump();
                elapsed += Stopwatch.GetElapsedTime(start);
                bytes += GC.GetAllocatedBytesForCurrentThread() - before;

                int count = adding ? kept + 1 : kept;
                if (selected.Count != count || chips.Children.Count != count || options.SelectedItems.Count != count)
                    throw new InvalidOperationException("Multi-select did not propagate the edit.");
                for (int i = 0; i < count; i++)
                {
                    var item = rows[!adding || i < index ? i : i == index ? kept : i - 1];
                    if (!ReferenceEquals(selected[i], item) || !options.SelectedItems.Contains(item) ||
                        chips.Children[i] is not Button { IsEnabled: true, Content: TextBlock label } button ||
                        !ReferenceEquals(button.Tag, item) || label.Text != item.Caption + "  ×")
                        throw new InvalidOperationException($"Stale selection or chip at {i}.");
                    if (item.Id == kept) continue;
                    if (ReferenceEquals(previous[item.Id], button)) retained++;
                    previous[item.Id] = button;
                }
            }
            if (!BindingOperations.IsDataBound(picker, MultiSelectComboBox.ItemsSourceProperty) ||
                !BindingOperations.IsDataBound(picker, MultiSelectComboBox.SelectedItemsProperty))
                throw new InvalidOperationException("Multi-select lost a binding.");
            if (pass > 0)
                Console.WriteLine(FormattableString.Invariant($"Control multi-select {edits} edits pass {pass} {elapsed.TotalMilliseconds:F2} ms {bytes} B {retained}/{kept * edits} chips retained"));
        }
    }
}
#endif
