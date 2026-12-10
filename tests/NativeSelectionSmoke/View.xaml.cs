using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Markup;

[assembly: XmlnsPrefix("clr-namespace:Wxsg.NativeSelectionSmoke", "local")]
[assembly: XmlnsPrefix("urn:typed-xaml", "wx")]

namespace Wxsg.NativeSelectionSmoke;

public partial class View : UserControl
{
    public View() => InitializeComponent();
}

public sealed class SmokeModel : INotifyPropertyChanged
{
    private string name = "initial";

    public string Name
    {
        get => name;
        set { name = value; Changed(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
