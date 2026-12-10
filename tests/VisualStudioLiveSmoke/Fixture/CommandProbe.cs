using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.Input;

namespace LiveDiagnosticsFixture;

public sealed class CommandProbeModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

    public IRelayCommand<Visibility> SetVisibility { get; } = new RelayCommand<Visibility>(_ => { });
}
