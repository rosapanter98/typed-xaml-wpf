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

public sealed partial class EditorModel : ObservableObject
{
    [ObservableProperty]
    private string name = "Equipment";

    public string ReadOnlyName => Name;
}

public class OpenEditorModel
{
    public string ReadOnlyName => "Design sample";
}

public sealed class CheckoutRow
{
    public string Title { get; set; } = "";
}
