using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace VerifyProbe;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (Environment.GetEnvironmentVariable("VERIFY_PROBE_STARTUP") is { } marker)
            File.WriteAllText(marker, "Unexpected application startup");
        Shutdown(91);
    }
}

public partial class LoanView : UserControl
{
    public LoanView() => InitializeComponent();
}

public partial class LiveStatus : UserControl
{
    public LiveStatus() => InitializeComponent();
}

public sealed class Borrower(string name) : INotifyPropertyChanged
{
    public string Name { get; private set; } = name;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Rename(string value) { Name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
    private bool failRead;
    public string OptionalLabel => failRead ? throw new InvalidOperationException("private-getter") : "private-ok";
    public void FailRead(bool value) { failRead = value; PropertyChanged?.Invoke(this, new(nameof(OptionalLabel))); }
}

public sealed class Loan : INotifyPropertyChanged, INotifyDataErrorInfo
{
    private string equipment = "private-camera";

    public string Equipment
    {
        get => equipment;
        set
        {
            if (equipment == value) return;
            equipment = value;
            Changed(nameof(Equipment));
            Changed(nameof(CanSave));
            ErrorsChanged?.Invoke(this, new(nameof(Equipment)));
        }
    }

    public Borrower Borrower { get; private set; } = new("private-name");
    public bool IsLive { get; private set; }
    public string LiveLabel { get; private set; } = "private-live";
    public string SavedLabel => "private-saved";
    public void SetLiveLabel(string value) { LiveLabel = value; Changed(nameof(LiveLabel)); }
    public void ShowLive() { IsLive = true; Changed(nameof(IsLive)); }
    public void Transfer(string name) { Borrower = new(name); Changed(nameof(Borrower)); }
    public string? Saved { get; private set; }
    public bool CanSave => !HasErrors;
    public void Save() => Saved = Equipment;
    public bool HasErrors => Equipment.Length == 0;
    public IEnumerable GetErrors(string? propertyName) =>
        propertyName == nameof(Equipment) && HasErrors ? new[] { "private-error" } : Array.Empty<string>();

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
}
