using System.ComponentModel;

namespace HotReloadProbe;

public sealed class Model : INotifyPropertyChanged
{
    public string Caption => "Initial";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caption)));
}
