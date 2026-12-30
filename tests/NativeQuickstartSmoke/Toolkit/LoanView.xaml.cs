using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CheckoutDemo;

public sealed record Supplier(string Name);
public sealed partial class Customer(string name) : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = name;
}

public sealed partial class Loan : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Total))]
    public partial int Quantity { get; set; } = 2;
    public int Rate => 10;
    public int Total => Quantity * Rate;
    public List<Supplier> Suppliers { get; } = [new("SailCo")];
    public Supplier Supplier => Suppliers[0];
    public List<Customer> Customers { get; } = [new("Tenant")];
    public Customer Customer => Customers[0];
}

public class Picker<T> : ComboBox where T : class
{
    public static readonly DependencyProperty OptionsProperty = DependencyProperty.Register(
        nameof(Options), typeof(IEnumerable<T>), typeof(Picker<T>),
        new PropertyMetadata(null, (picker, args) => ((Picker<T>)picker).ItemsSource = (IEnumerable<T>?)args.NewValue));

    public IEnumerable<T>? Options
    {
        get => (IEnumerable<T>?)GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
        nameof(Selected), typeof(T), typeof(Picker<T>),
        new PropertyMetadata(null, (picker, args) => ((Picker<T>)picker).SelectedItem = args.NewValue));

    public T? Selected
    {
        get => (T?)GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }
}

public sealed class CustomerPicker : Picker<Customer> { }

public partial class LoanView : UserControl
{
    public LoanView() => InitializeComponent();

    public static void Verify(bool repaired)
    {
        var loan = new Loan();
        var view = new LoanView { DataContext = loan };
        using var host = new HwndSource(new HwndSourceParameters("Toolkit bindings")
        {
            WindowStyle = 0, Width = 240, Height = 140
        }) { RootVisual = view };
        CheckTotals("20", "20");
        if (view.Client.Items.Count != 1 || !ReferenceEquals(view.Client.Selected, loan.Customer) ||
            !ReferenceEquals(view.Client.SelectedItem, loan.Customer))
            throw new InvalidOperationException("The inherited picker property did not select the bound Customer.");

        loan.Quantity = 3;
        CheckTotals(repaired ? "30" : "20", "30");
        Console.WriteLine($"Stock={view.Stock.Text}, typed={view.Typed.Text}, inline={view.Inline.Text}, customer={view.Client.Selected.Name}");

        void CheckTotals(string expectedBound, string expectedInline)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            if (view.Stock.Text != expectedBound || view.Typed.Text != expectedBound || view.Inline.Text != expectedInline)
                throw new InvalidOperationException(
                    $"Unexpected totals. Stock={view.Stock.Text}, typed={view.Typed.Text}, inline={view.Inline.Text}.");
        }
    }
}
