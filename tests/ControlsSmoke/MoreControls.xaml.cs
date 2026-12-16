using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class MoreControls : UserControl
{
    public MoreControls()
    {
        InitializeComponent();
        Due.Value = new DateTime(2026, 12, 18, 14, 30, 0);
        Kit.ItemsSource = new ObservableCollection<string> { "Laser level", "Tripod", "Carry case" };
    }

    private void Announce(object sender, RoutedEventArgs e) =>
        Messages.Show("The kit is ready for pickup.", Severity.Success);

    private async void Confirm(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog { Title = "Reserve this kit?", Body = "All items will be held for pickup.", PrimaryText = "Reserve" };
        if (await dialog.ShowAsync(Window.GetWindow(this)!))
            Messages.Show("Kit reserved.", Severity.Success);
    }
}
