using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public partial class StockProbes : UserControl
{
    public StockProbes() => InitializeComponent();
}

public partial class CompiledProbes : UserControl
{
    public CompiledProbes() => InitializeComponent();
}

public class ProbeGridAlias : Grid { }
public sealed class ProbeLayoutAlias : ProbeGridAlias { }

public sealed record ProbeOption(int Id, string Caption);

public sealed class ProbeBinCodes : ObservableCollection<string> { }

public sealed class ProbeModel : ObservableObject, IEditableObject
{
    private ProbeLeaf? leaf = new();
    private string name = "initial";
    private bool? flag = false;
    private string? choice = "A";
    private string? originalName;
    private string? note;
    private int? keyedSelection = 22;
    private IReadOnlyList<ProbeOption> keyedOptions = [];
    private Dictionary<string, ProbeLeaf> bins = new() { ["overflow"] = new() { Query = "Overflow bin" } };
    private DateTime? dueDate = new DateTime(2026, 11, 25);

    public ProbeLeaf? Leaf { get => leaf; set => SetProperty(ref leaf, value); }
    public string Name { get => name; set => SetProperty(ref name, value); }
    public string? Note { get => note; set => SetProperty(ref note, value); }
    public bool? Flag { get => flag; set => SetProperty(ref flag, value); }
    public string? Choice { get => choice; set => SetProperty(ref choice, value); }
    public int? KeyedSelection { get => keyedSelection; set => SetProperty(ref keyedSelection, value); }
    public IReadOnlyList<ProbeOption> KeyedOptions { get => keyedOptions; set => SetProperty(ref keyedOptions, value); }
    public DateTime? DueDate { get => dueDate; set => SetProperty(ref dueDate, value); }
    public List<string> Options { get; } = [with(capacity: 3), "A", "B", "C"];
    public ObservableCollection<ProbeLeaf> Rows { get; } = new(Enumerable.Range(0, 96)
        .Select(number => new ProbeLeaf { Number = number }));

    public Dictionary<string, ProbeLeaf> Bins { get => bins; set => SetProperty(ref bins, value); }
    public ProbeBinCodes BinCodes { get; } = new() { "A1", "B2" };
    public List<string> PendingBinCodes { get; } = new() { "E1", "F2" };

    public void BeginEdit() => originalName ??= Name;
    public void EndEdit() => originalName = null;
    public void CancelEdit()
    {
        if (originalName is { } old)
            Name = old;
        originalName = null;
    }
}

public sealed class ProbeLeaf : ObservableObject, IDataErrorInfo, INotifyDataErrorInfo
{
    private int number = 4;
    private decimal price = 12.5m;
    private string query = "initial";
    private string? externalError;

    public int Number
    {
        get => number;
        set
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            SetProperty(ref number, value);
        }
    }

    public string Query { get => query; set => SetProperty(ref query, value); }
    public decimal Price { get => price; set => SetProperty(ref price, value); }
    public string Error => string.Empty;
    public string this[string member] => member == nameof(Number) && Number > 50 ? "Too high" : string.Empty;

    public bool HasErrors => externalError is not null;
    public IEnumerable GetErrors(string? propertyName)
        => propertyName == nameof(Number) && externalError is not null ? new[] { externalError } : Array.Empty<string>();
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    internal void SetExternalError(string? error)
    {
        externalError = error;
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(nameof(Number)));
    }
}
