using System.Windows.Controls;

namespace EquipmentCheckout.Views;

public partial class LoanWorkspace : UserControl
{
    public LoanWorkspace(CheckoutViewModel model)
    {
        InitializeComponent();
        DataContext = model;
#if CHECKOUT_FORMS_26
        LoanForm.Validator = model.ValidateLoanAsync;
        Loans.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource != Loans || model.IsBusy || ReferenceEquals(Loans.SelectedItem, model.Selection))
                return;

            // Keep Selection one-way until the user has agreed to leave this draft.
            if (LoanForm.TryDiscard())
                model.Selection = Loans.SelectedItem as Data.Checkout;
            else
                Loans.GetBindingExpression(DataGrid.SelectedItemProperty)?.UpdateTarget();
        };
#endif
    }
}
