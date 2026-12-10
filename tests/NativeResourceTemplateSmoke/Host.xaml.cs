using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Markup;

[assembly: XmlnsPrefix("clr-namespace:Wxsg.NativeResourceTemplates", "local")]
[assembly: XmlnsPrefix("urn:typed-xaml", "wx")]

namespace Wxsg.NativeResourceTemplates;

public partial class Host : UserControl
{
    public Host() => InitializeComponent();
}

internal sealed class Model : INotifyPropertyChanged
{
    private string? name = "initial";
    private bool isBusy;
    private int count;
    private bool? nullableFlag;
    public string? Name { get => name; set { name = value; Changed(); } }
    public bool IsBusy { get => isBusy; set { isBusy = value; Changed(); } }
    public bool? NullableFlag { get => nullableFlag; set { nullableFlag = value; Changed(); } }
    public int Count { get => count; set { count = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}

internal sealed class OtherModel : INotifyPropertyChanged
{
    private string caption = "other";
    public string Caption { get => caption; set { caption = value; PropertyChanged?.Invoke(this, new(nameof(Caption))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
