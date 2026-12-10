using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Markup;

[assembly: XmlnsPrefix("clr-namespace:Wxsg.NativePresenterContextSmoke", "local")]
[assembly: XmlnsPrefix("urn:typed-xaml", "wx")]
[assembly: XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Wxsg.NativePresenterContextSmoke")]

namespace Wxsg.NativePresenterContextSmoke;

public sealed class ChildModel : INotifyPropertyChanged
{
    private string name = "initial";
    private bool flag;
    public string Name { get => name; set { name = value; Changed(); } }
    public bool Flag { get => flag; set { flag = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? property = null)
        => PropertyChanged?.Invoke(this, new(property));
}

public sealed class ParentModel : INotifyPropertyChanged
{
    private ChildModel? child;
    public ChildModel? Child
    {
        get => child;
        set { child = value; PropertyChanged?.Invoke(this, new(nameof(Child))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
