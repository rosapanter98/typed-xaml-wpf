using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CheckoutDemo;

// WPF resolves internal members of a local type in its temporary assembly.
internal sealed class PickerPanel : StackPanel
{
    internal string Note { get; set; } = "";
}

public partial class RepeatPickerView : UserControl
{
    public RepeatPickerView() => InitializeComponent();
}

public partial class PickerView : UserControl
{
    public PickerView() => InitializeComponent();

    public static void Verify(bool repaired)
    {
        var loan = new Loan();
        var first = new PickerView { DataContext = loan };
        var second = new RepeatPickerView { DataContext = loan };
        // These assignments require WPF to generate correctly typed x:Name fields.
        Picker<Supplier> vendor = first.Vendor;
        Picker<Customer> client = first.Client;
        Picker<Supplier> repeated = second.Vendor;
        var text = (TextBlock)client.ItemTemplate.LoadContent();
        text.DataContext = loan.Customer;
        var panel = new StackPanel { Children = { first, second, text } };
        using var host = new HwndSource(new HwndSourceParameters("Generic pickers")
        {
            WindowStyle = 0, Width = 240, Height = 180
        }) { RootVisual = panel };
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

        if (first.MetadataProbe.Note != "internal" ||
            typeof(PickerView).Assembly.IsDefined(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute), false))
            throw new InvalidOperationException("WPF must retain internal markup members without changing application visibility.");
        if (!Equals(first.Tag, repaired ? "Repaired" : "Initial") || vendor.GetType() != repeated.GetType())
            throw new InvalidOperationException("The two pages must share the same closed Supplier picker after an edit.");
        if (vendor.MinWidth != 156 || client.MinWidth != 156 || text.Text != loan.Customer.Name)
            throw new InvalidOperationException("The picker style or inferred Customer item template failed.");
        loan.Customer.Name = "Updated";
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        if (text.Text != "Updated")
            throw new InvalidOperationException("The inferred item binding did not observe the edited customer.");
        if (!ReferenceEquals(vendor.SelectedItem, loan.Supplier) || !ReferenceEquals(repeated.SelectedItem, loan.Supplier) ||
            !ReferenceEquals(client.SelectedItem, loan.Customer) || !ReferenceEquals(vendor.Options, loan.Suppliers) ||
            !ReferenceEquals(repeated.Options, loan.Suppliers) || !ReferenceEquals(client.ItemsSource, loan.Customers))
            throw new InvalidOperationException("The two closed picker types did not bind to the expected items and selection.");
        Console.WriteLine($"{first.Tag} supplier={vendor.Selected?.Name}, customer={text.Text}, width={client.MinWidth}");
    }
}
