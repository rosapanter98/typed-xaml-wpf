using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class CheckoutFormModel : ObservableObject
{
    public CheckoutFormModel() => SaveCommand = new RelayCommand<string>(Saved.Add);

    public const string Caption = "ItemCaption";
    public sealed record Cell(int Row);
    public Cell Placement { get; } = new(1);

    public string Equipment
    {
        get;
        set => SetProperty(ref field, value);
    } = "Camera";

    public int Quantity
    {
        get;
        set => SetProperty(ref field, value > 0 ? value : throw new ArgumentException("Enter a positive quantity."));
    } = 1;

    public List<string?> Saved { get; } = [];
    public ICommand SaveCommand { get; }
}

public partial class CheckoutFormProbe : UserControl
{
    public CheckoutFormProbe() => InitializeComponent();

    internal static void Verify(string output)
    {
        var model = new CheckoutFormModel();
        var view = new CheckoutFormProbe { DataContext = model };
        using var host = new HeadlessWindow(view, 560, 380);
        var field = (StackPanel)view.CountBox.Parent;
        var label = (Label)field.Children[0];
        var error = (TextBlock)field.Children[2];
        var column = view.Editor.ColumnDefinitions[0];

        static void Check(bool passed, string reason)
        {
            if (!passed) throw new InvalidOperationException(reason);
        }

        bool Press(Key key, UIElement? origin = null)
        {
            origin ??= view.Asset;
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(origin), 0, key)
                { RoutedEvent = Keyboard.KeyDownEvent };
            origin.RaiseEvent(input);
            return input.Handled;
        }

        void Resize(int width)
        {
            view.Width = width;
            view.Measure(new Size(width, 380));
            view.Arrange(new Rect(0, 0, width, 380));
            HeadlessWindow.Pump();
            view.UpdateLayout();
        }

        static Rect Bounds(FrameworkElement child, Grid parent)
            => child.TransformToAncestor(parent).TransformBounds(new Rect(child.RenderSize));

        void Compare()
        {
            Check(Bounds(view.Asset, view.Editor) == Bounds(view.StockAsset, view.Reference) &&
                  Bounds(view.CountBox, view.Editor) == Bounds(view.StockCount, view.Reference),
                "Automatic columns, gaps and field placement must match explicit WPF.");
        }

        Compare();
        Check(label.Target == view.CountBox && error.Visibility == Visibility.Collapsed, "Label and initial validation.");
        var positioned = (StackPanel)view.Positioned.Parent;
        Check(Grid.GetRow(positioned) == 2 && Grid.GetColumn(positioned) == 2 && positioned.Margin == new Thickness(3),
            "Property-element placement respects the generated spacing tracks.");
        var bound = (StackPanel)view.BoundPosition.Parent;
        Check(Grid.GetRow(bound) == 1 && ((Label)bound.Children[0]).Content is TextBlock { Text: "Item" },
            "Preserve the input's local binding and resource scope.");
        AppSmoke.SetText(view.Asset, "Tripod");
        Check(!Press(Key.F6) && Press(Key.F5) && model.Saved.SequenceEqual(["Tripod"]),
            "The shortcut saves the current edit before focus moves.");
        AppSmoke.Capture(view, Path.Combine(output, "form-wide.png"), 560, 188);

        Resize(340);
        Check(Grid.GetColumn(field) == 0 && Grid.GetRow(field) == 2 &&
              view.Editor.RowDefinitions[1].Height.Value == 12 && view.Editor.ColumnDefinitions.Count == 0,
              "Narrow form stacks with the requested gap.");
        AppSmoke.SetText(view.CountBox, "0");
        AppSmoke.SetText(view.StockCount, "0");
        Check(Validation.GetHasError(view.StockCount) && error.IsVisible &&
              error.Text == Validation.GetErrors(view.StockCount)[0].ErrorContent.ToString(),
              "Show the real WPF validation error.");
        Check(!view.Save.IsEnabled && !Press(Key.F5) && model.Saved.Count == 1, "Disabled shortcut.");
        AppSmoke.Capture(view, Path.Combine(output, "form-narrow.png"), 340, 300);

        AppSmoke.SetText(view.CountBox, "2");
        Check(model.Quantity == 2 && error.Visibility == Visibility.Collapsed && view.Save.IsEnabled, "Correction clears the error.");
        Resize(560);
        Check(view.Editor.ColumnDefinitions[0] == column && label.Target == view.CountBox, "Restore the same columns and controls.");
        Compare();
        var panel = (Panel)view.Save.Parent;
        panel.Children.Remove(view.Save);
        HeadlessWindow.Pump();
        Check(!Press(Key.F5), "A detached shortcut must be inactive.");
        panel.Children.Add(view.Save);
        HeadlessWindow.Pump();
        Check(Press(Key.F5) && model.Saved.Count == 2, "A reloaded shortcut runs once.");
#if CHECKOUT_VERIFY_SHORTCUT_MOVE
        var other = new StackPanel { DataContext = model };
        using var second = new HeadlessWindow(other, 560, 380);
        panel.Children.Remove(view.Save);
        other.Children.Add(view.Save);
        other.UpdateLayout();
        // Loaded and Unloaded are deferred. Route once before either can clean up the old handler.
        Check(view.Save.IsVisible && !Press(Key.F5) && model.Saved.Count == 2,
            "The old window must not save after the button has moved.");
        HeadlessWindow.Pump();
        Check(!Press(Key.F5) && Press(Key.F5, other) && model.Saved.Count == 3,
            "Only the new window can invoke the shortcut after the move.");
#endif
        Console.WriteLine("PASS  Responsive checkout form matches stock WPF, validates and routes shortcuts.");
    }
}
