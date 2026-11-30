using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

internal static class RowDetailsSmoke
{
    internal static void Run()
    {
        Exercise(compiled: false);
        Console.WriteLine("stock: row details passed validation, scrolling and item source replacement.");
        Exercise(compiled: true);
        Console.WriteLine("compiled: row details passed validation, scrolling and item source replacement.");
    }

    private static void Exercise(bool compiled)
    {
        DataGrid grid = compiled ? new CompiledGridProbes() : new StockGridProbes();
        grid.RowDetailsVisibilityMode = DataGridRowDetailsVisibilityMode.VisibleWhenSelected;
        var rows = Enumerable.Range(1, 80)
            .Select(n => new EditableGridRow { Equipment = $"Tool {n}", Quantity = n }).ToArray();
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 480, 255);

        var editor = Select(grid, rows[0], compiled);
        Check(editor.Text == "1", "Initial details must read the selected row.");
        var binding = editor.GetBindingExpression(TextBox.TextProperty)!;
        editor.SetCurrentValue(TextBox.TextProperty, "invalid");
        binding.UpdateSource();
        Check(Validation.GetHasError(editor) && rows[0].Quantity == 1, "Invalid details input must leave the model unchanged.");

        editor.SetCurrentValue(TextBox.TextProperty, "24");
        binding.UpdateSource();
        Check(!Validation.GetHasError(editor) && rows[0].Quantity == 24, "Valid details input must clear the error and update the selected row.");
        editor.SetCurrentValue(TextBox.TextProperty, "55");
        Check(rows[0].Quantity == 24, "An uncommitted explicit details edit must stay off the model.");

        var distantEditor = Select(grid, rows[72], compiled);
        Check(VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
              grid.ItemContainerGenerator.ContainerFromItem(rows[0]) is null,
            "Scrolling must retire the old row container in a recycling-enabled grid.");
        Check(distantEditor.Text == "73" && rows[0].Quantity == 24, "Selecting a distant row must discard the former details edit and show the new row.");
        distantEditor.SetCurrentValue(TextBox.TextProperty, "78");
        distantEditor.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Check(rows[72].Quantity == 78 && rows[0].Quantity == 24, "A write after scrolling must remain on its own row.");

        var returned = Select(grid, rows[0], compiled);
        Check(returned.Text == "24" && !Validation.GetHasError(returned), "Returning to the former row must show its committed value.");

        var replacement = new EditableGridRow { Equipment = "Replacement tool", Quantity = 17 };
        grid.ItemsSource = new[] { replacement };
        var replacementEditor = Select(grid, replacement, compiled);
        rows[0].Quantity = 29;
        HeadlessWindow.Pump();
        Check(replacementEditor.Text == "17", "Notifications from a retired row must not update its replacement details.");
        replacementEditor.SetCurrentValue(TextBox.TextProperty, "18");
        replacementEditor.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Check(replacement.Quantity == 18 && rows[0].Quantity == 29 && rows[72].Quantity == 78,
            "Replacement details must write only to the new row.");
    }

    private static TextBox Select(DataGrid grid, EditableGridRow row, bool compiled)
    {
        grid.SelectedItem = row;
        grid.ScrollIntoView(row);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        grid.UpdateLayout();
        var container = grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow
            ?? throw new InvalidOperationException("The selected DataGrid row was not realized.");
        var editor = Find<TextBox>(container, "DetailQuantity")
            ?? throw new InvalidOperationException("The selected row details editor did not open.");
        Check(ReferenceEquals(editor.DataContext, row), "The details template must have the selected row's context.");
        Check(Find<TextBlock>(container, "DetailLabel")?.Text == row.Equipment, "The details label must read from the selected row.");
        var binding = editor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
        Check(binding?.Mode == BindingMode.TwoWay && binding.UpdateSourceTrigger == UpdateSourceTrigger.Explicit &&
              binding.Path.PathParameters.Count == (compiled ? 1 : 0), "WPF must retain the intended typed shape and explicit write behavior.");
        return editor;
    }

    private static T? Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is T match && match.Name == name)
            return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find<T>(VisualTreeHelper.GetChild(root, i), name) is { } child)
                return child;
        }
        return null;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}