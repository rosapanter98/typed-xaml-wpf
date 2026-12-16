using System.Windows.Controls;

namespace EquipmentCheckout.Views;

public partial class LoanWorkspace : UserControl
{
    public LoanWorkspace(CheckoutViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
}
