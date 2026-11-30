using System.ComponentModel;

namespace Wxsg.NativeColumnBuildLoop;

public sealed class ObservableRow : INotifyPropertyChanged
{
    private string? name;
    private int count;
    public int NameWrites { get; private set; }
    public int CountWrites { get; private set; }

    public string? Name
    {
        get => name;
        set { NameWrites++; if (name == value) return; name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
    }

    public int Count
    {
        get => count;
        set { CountWrites++; if (count == value) return; count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
