using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls;

namespace LiveDiagnosticsFixture;

public partial class Live : UserControl
{
    public Live() => InitializeComponent();
}

public sealed class EditorModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

    public bool CanEdit => true;
    public System.Threading.Tasks.Task SaveAsync() => System.Threading.Tasks.Task.CompletedTask;
    public void Return(EditorRow row) { }
    public void Rename(string equipment) { }
    /// <summary>Name of the selected equipment.</summary>
    public string Name => "Typed XAML diagnostics";
    public string StockName => "Stock binding diagnostics";
    public string EditableName { get; set; } = "Handheld radio";
    public ObservableCollection<EditorRow> Rows { get; } = new() { new EditorRow() };
    public ObservableCollection<EditorRow> Chosen { get; } = new();
}

public sealed class EditorRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    public string Equipment => "Handheld radio";
    public string Location => "Workshop";
    public string Borrower { get; set; } = "Sam";
    public bool CanReturn => true;
}
