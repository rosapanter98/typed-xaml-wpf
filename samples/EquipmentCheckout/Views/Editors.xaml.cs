using System.Windows.Controls;
using System.Windows.Markup;

[assembly: XmlnsPrefix("urn:wxsg", "wx")]

namespace EquipmentCheckout.Views;

public partial class StockEditor : UserControl
{
    public StockEditor() => InitializeComponent();
}

public partial class CompiledEditor : UserControl
{
    public CompiledEditor() => InitializeComponent();
}
