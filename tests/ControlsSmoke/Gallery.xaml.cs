using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class Gallery : UserControl
{
    public Gallery()
    {
        InitializeComponent();
        DataContext = new GalleryModel();
        Search.ItemsSource = new[] { "Laser level", "Laser measure", "Tripod" };
        Tags.ItemsSource = new[] { "Survey", "Tools", "Safety", "Optics" };
        Tags.SelectedItems = new ObservableCollection<string> { "Survey", "Optics" };
        Pages.ItemsSource = new[] { "Equipment", "Loans", "Returns" };
        Pages.SelectedItem = "Loans";
        Action.Command = new CheckOutCommand(() => Notify($"Checked out {Count.Value} × {Search.Text}."));
        Return.Completed += (_, accepted) => Notify(accepted ? "Laser level returned." : "Return cancelled.");
    }

    private void MenuAction(object sender, RoutedEventArgs args) => Notify($"{((MenuItem)sender).Header} selected.");

    private void Notify(string message)
    {
        Notice.Severity = Severity.Success;
        Notice.Message = message;
        Notice.IsOpen = true;
    }

    private sealed class CheckOutCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}

public sealed class GalleryModel
{
    public string Borrower { get; set; } = "Anna Berg";
    public EquipmentRecord Item { get; } = new();
}

public sealed class EquipmentRecord
{
    public string Equipment { get; set; } = "Laser level";
    [Range(1, 12)] public int Quantity { get; set; } = 3;
    [Display(Name = "Requires inspection")] public bool Inspect { get; set; } = true;
}
