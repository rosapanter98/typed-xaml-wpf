using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Markup;

[assembly: XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Wxsg.NativePackageSmoke.Models")]
[assembly: XmlnsPrefix("urn:typed-xaml", "wx")]

namespace Wxsg.NativePackageSmoke.Models;

public sealed class SmokeModel : INotifyPropertyChanged
{
    private string name = "initial";
    private bool isBusy;
    private int count = 2;
    private bool readDiagnosticValue;
    private bool diagnosticValueFails;
    private DiagnosticLabel formattedDiagnosticValue = new("ready");
    private object?[]? diagnosticFormatArgs = ["ready"];

    public string Name { get => name; set { name = value; Changed(); } }
    public bool IsBusy { get => isBusy; set { isBusy = value; Changed(); } }
    public int Count { get => count; set { count = value; Changed(); } }

    public bool ReadDiagnosticValue { get => readDiagnosticValue; set { readDiagnosticValue = value; Changed(); } }
    public int DiagnosticValue => diagnosticValueFails ? throw new ArgumentOutOfRangeException(nameof(DiagnosticValue)) : 19;
    public bool DiagnosticValueFails
    {
        set { diagnosticValueFails = value; Changed(nameof(DiagnosticValue)); }
    }

    public DiagnosticLabel FormattedDiagnosticValue
    {
        get => formattedDiagnosticValue;
        set { formattedDiagnosticValue = value; Changed(); }
    }

    public string DiagnosticFormatTemplate => "Row {0}";

    public object?[]? DiagnosticFormatArgs
    {
        get => diagnosticFormatArgs;
        set { diagnosticFormatArgs = value; Changed(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DiagnosticLabel(string? text)
{
    public override string ToString() => text ?? throw new FormatException("The diagnostic label is malformed.");
}

public sealed class MappedText : TextBlock { }

// Ordinary Binding accepts this shape; typed expressions must reject its root type.
public sealed class WrongRoot
{
    public string Name => "dynamic root";
    public bool IsBusy => false;
    public int Count => 9;
}
