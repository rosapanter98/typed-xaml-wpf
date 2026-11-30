using System.Windows.Controls;

namespace EquipmentCheckout.Views;

public partial class Dashboard : UserControl
{
    public Dashboard(bool useStockBindings)
    {
        InitializeComponent();
        Editor = useStockBindings ? new StockEditor() : new CompiledEditor();
        EditorHost.Content = Editor;
    }

    internal UserControl Editor { get; }
}
