using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class LoanPicker : ObservableObject
{
    private int? loanNumber = 22;
    private int? supplierId = 22;
    public ObservableCollection<int> LoanNumbers { get; } = [11, 22];
    public ObservableCollection<ProbeOption> Options { get; } = [];
    public int? LoanNumber { get => loanNumber; set => SetProperty(ref loanNumber, value); }
    public int? SupplierId { get => supplierId; set => SetProperty(ref supplierId, value); }

    internal void LoadOptions()
    {
        Options.Add(new ProbeOption(11, "Rental"));
        Options.Add(new ProbeOption(22, "Rental"));
    }
}

public partial class Selection32Probe : UserControl
{
    public Selection32Probe() => InitializeComponent();

    internal static void Measure()
    {
        var numbers = new ListBox();
        numbers.SetBinding(ItemsControl.ItemsSourceProperty, nameof(LoanPicker.LoanNumbers));
        numbers.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(LoanPicker.LoanNumber)) { Mode = BindingMode.TwoWay });
        var suppliers = new ComboBox { DisplayMemberPath = "Caption", SelectedValuePath = "Id" };
        suppliers.SetBinding(ItemsControl.ItemsSourceProperty, nameof(LoanPicker.Options));
        suppliers.SetBinding(Selector.SelectedValueProperty, new Binding(nameof(LoanPicker.SupplierId)) { Mode = BindingMode.TwoWay });
        var stock = new UserControl { Content = new StackPanel { Children = { numbers, suppliers } } };
        Run("stock", stock, numbers, suppliers, direct: false);
        var typed = new Selection32Probe();
#if CHECKOUT_VERIFY_SELECTION32
        Run("typed", typed, typed.Numbers, typed.Suppliers, direct: true);
#else
        Run("typed", typed, typed.Numbers, typed.Suppliers, direct: false);
#endif
    }

    private static void Run(string label, UserControl view, ListBox numbers, ComboBox suppliers, bool direct)
    {
        var first = new LoanPicker();
        view.DataContext = first;
        var panel = new Grid { Children = { view } };
        using var host = new HeadlessWindow(panel, 320, 180);
        CheckRoute(numbers, Selector.SelectedItemProperty);
        CheckRoute(suppliers, Selector.SelectedValueProperty);
        Console.WriteLine($"Selection {label} pair routes { (direct ? "direct" : "WPF") }");
        if (numbers.SelectedIndex != 1 || suppliers.SelectedIndex != -1 || first.SupplierId != 22)
            throw new InvalidOperationException("Pending supplier key or initial loan was lost.");
        first.LoadOptions();
        HeadlessWindow.Pump();
        Check(first, 1);
        first.LoanNumbers.RemoveAt(1);
        first.Options.Clear();
        HeadlessWindow.Pump();
        if (first.LoanNumber != null || first.SupplierId != null)
            throw new InvalidOperationException("Clearing the selection did not clear both nullable IDs.");

        var model = new LoanPicker();
        model.LoadOptions();
        view.DataContext = model;
        HeadlessWindow.Pump();
        Check(model, 1);
        first.LoanNumber = first.SupplierId = 11;
        Check(model, 1);

        for (int pass = 0; pass < 6; pass++)
        {
            Batch("edit", 1000, i =>
            {
                int index = i & 1;
                numbers.SetCurrentValue(Selector.SelectedIndexProperty, index);
                suppliers.SetCurrentValue(Selector.SelectedIndexProperty, index);
                Check(model, index);
            });
            Batch("reattach", 100, _ =>
            {
                panel.Children.Remove(view);
                HeadlessWindow.Pump();
                panel.Children.Add(view);
                HeadlessWindow.Pump();
                if (!view.IsLoaded) throw new InvalidOperationException("The picker did not reload.");
                Check(model, 1);
            });

            void Batch(string operation, int count, Action<int> iteration)
            {
                HeadlessWindow.Pump();
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++) iteration(i);
                HeadlessWindow.Pump();
                var elapsed = Stopwatch.GetElapsedTime(start);
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                if (pass > 0)
                    Console.WriteLine(FormattableString.Invariant($"Selection {label} {operation} {count} pass {pass} {elapsed.TotalMilliseconds:F2} ms {bytes} B"));
            }
        }

        void CheckRoute(Selector control, DependencyProperty property)
        {
            if (BindingOperations.IsDataBound(control, ItemsControl.ItemsSourceProperty) == direct ||
                BindingOperations.IsDataBound(control, property) == direct)
                throw new InvalidOperationException($"Unexpected {label} route for ItemsSource and {property.Name}.");
        }

        void Check(LoanPicker expected, int index)
        {
            int id = expected.LoanNumbers[index];
            if (expected.LoanNumber != id || expected.SupplierId != id || numbers.SelectedIndex != index ||
                !ReferenceEquals(suppliers.SelectedItem, expected.Options[index]))
                throw new InvalidOperationException($"Stale {label} selection at index {index}.");
        }
    }
}
