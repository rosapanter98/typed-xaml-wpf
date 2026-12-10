using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WpfMigrationSmoke;

public partial class Editor : UserControl
{
    public Editor()
    {
        InitializeComponent();
        DataContext = new EditorModel();
    }
}

public partial class EditorModel : ObservableObject
{
    [ObservableProperty]
    private string name = "Equipment";

    public string ReadOnlyName => Name;
}

public sealed class CheckoutRow
{
    public string Title { get; set; } = "";
}
