using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using EquipmentCheckout.Data;
using TypedXaml.Wpf;

namespace EquipmentCheckout.Verification;

[Component]
public sealed partial class LoanFilterProbe : UserControl
{
    [Prop] public partial ObservableCollection<Checkout>? Loans { get; set; }
    [State] private string query = "";
    [State] private bool openOnly;

    public bool HasFilter => Query.Length > 0;
    public int MatchCount => Loans?.Count(loan => (!OpenOnly || !loan.Returned) &&
        loan.Equipment.Contains(Query, StringComparison.OrdinalIgnoreCase)) ?? 0;
    public string Summary => $"{MatchCount} matches";

    [Command(CanExecute = nameof(HasFilter))]
    public void Reset() => Query = "";

    public LoanFilterProbe() => InitializeComponent();

    internal static void Verify(Checkout loan)
    {
        var parent = new ObservableCollection<Checkout> { loan };
        var view = new LoanFilterProbe { DataContext = parent };
        view.SetBinding(LoansProperty, new Binding());
        using var window = new HeadlessWindow(view, 360, 200);
        AppSmoke.Require(ReferenceEquals(view.DataContext, parent) && view.Result.Text == "1 matches",
            "The parent context supplies Loans while content binds to the component.");
        var changes = 0;
        ((INotifyPropertyChanged)view).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Summary)) changes++;
        };
        parent.Add(loan);
        AppSmoke.Require(changes == 1 && view.Result.Text == "2 matches", "One change per collection edit.");
        AppSmoke.SetText(view.Search, "no such equipment");
        AppSmoke.Require(view.Result.Text == "0 matches" && view.ResetButton.IsEnabled, "Typing filters loans.");
        view.ResetButton.Command.Execute(null);
        AppSmoke.Require(view.Search.Text == "" && !view.ResetButton.IsEnabled && view.Result.Text == "2 matches",
            "Reset clears the editor and refreshes command availability.");
        view.OnlyOpen.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        AppSmoke.Require(!view.OpenOnly, "Explicit checkbox edits stay pending.");
        view.OnlyOpen.GetBindingExpression(CheckBox.IsCheckedProperty)!.UpdateSource();
        AppSmoke.Require(view.OpenOnly, "Explicit checkbox edits commit through WPF.");
        view.DataContext = new ObservableCollection<Checkout>();
        HeadlessWindow.Pump();
        changes = 0;
        parent.Clear();
        AppSmoke.Require(changes == 0 && view.Result.Text == "0 matches", "Retired collections stop notifying.");
        Console.WriteLine("PASS  Reactive loan filter, parent input, command, explicit commit and collection replacement.");
    }
}
