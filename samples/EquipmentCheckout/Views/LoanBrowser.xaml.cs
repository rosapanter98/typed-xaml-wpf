using System.Collections.ObjectModel;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using EquipmentCheckout.Data;

namespace EquipmentCheckout.Views;

public sealed class LoanBrowserModel(ObservableCollection<Checkout> records) : ObservableObject
{
    public ObservableCollection<Checkout> Records { get; } = records;
    public string Search
    {
        get;
        set => SetProperty(ref field, value);
    } = "";
    public bool IsLoading
    {
        get;
        set => SetProperty(ref field, value);
    }
}

public partial class LoanBrowser : UserControl
{
    public LoanBrowser(ObservableCollection<Checkout> records)
    {
        InitializeComponent();
        DataContext = new LoanBrowserModel(records);
    }
}
