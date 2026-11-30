using System.ComponentModel;

namespace NativeElementSourceProbe;

public sealed class Model : INotifyPropertyChanged
{
    private string name = "";
    private ChildModel? child = new();

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public ChildModel? Child
    {
        get => child;
        set
        {
            if (ReferenceEquals(child, value)) return;
            child = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Child)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

// Getter instrumentation is fixture-only: it detects stale notifications causing reevaluation.
public sealed class ChildModel : INotifyPropertyChanged
{
    private string name = "";
    internal int NameReadCount { get; private set; }

    public string Name
    {
        get { NameReadCount++; return name; }
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
