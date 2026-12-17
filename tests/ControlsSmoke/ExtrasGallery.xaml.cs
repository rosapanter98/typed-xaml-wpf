using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace ControlsSmoke;

internal sealed record ExtrasRow(string Name, string Code, string Status);

public partial class ExtrasGallery : UserControl
{
    public ExtrasGallery()
    {
        InitializeComponent();
        TagEditor.Tags = new ObservableCollection<string> { "wpf", "typed-xaml" };
        RangePicker.ItemsSource = new[] { "Day", "Week", "Month" };
        WizardSteps.ItemsSource = new[] { "Connect", "Select", "Import" };
        EquipmentGrid.ItemsSource = new ExtrasRow[]
        {
            new("Thermal camera", "TC-0834", "Available"),
            new("Laser level", "LL-0129", "On loan"),
            new("Torque wrench", "TW-0410", "Available")
        };
    }

    private void ToggleDrawer(object sender, RoutedEventArgs e) => Inspector.IsOpen = !Inspector.IsOpen;
}
