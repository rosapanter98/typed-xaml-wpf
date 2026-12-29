using System.ComponentModel;

namespace LiveDiagnosticsFixture;

public enum Step { Loading, Ready, Failed }

public sealed class SwitchModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    public Step Current => Step.Loading;
}
