using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed record SupplierChoice(int Id, string Name)
{
    public static string[] PickupRoutes { get; } = ["Harbor desk", "Yard gate"];
    public static SupplierChoice[] Options { get; } = [new(1, "Harbor"), new(2, "Warehouse"), new(3, "Inactive")];
}

public sealed class SupplierAliasConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value is SupplierChoice alias && parameter is SupplierChoice[] options
            ? options.FirstOrDefault(option => option.Id == alias.Id)
            : null;

    public object? ConvertBack(object? value, Type targetType, object parameter, CultureInfo culture) => value;
}

public sealed class SupplierSelectionConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var supplier = values[1] is int quantity && quantity >= 10 ? values[0] as SupplierChoice : null;
        return targetType == typeof(string) ? supplier?.Name : supplier;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        [value is null or SupplierChoice ? value! : DependencyProperty.UnsetValue, Binding.DoNothing];
}

public sealed class PickupRouteConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[0] is string route && values[1] is int quantity && quantity > 0 ? route : "";

    public object[] ConvertBack(object? value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        [value is string text && !text.Contains('!') ? text : DependencyProperty.UnsetValue, Binding.DoNothing];
}

public sealed class ManifestLinkConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is not Uri uri || values[1] is not string dockReference || !dockReference.StartsWith("DOCK-", StringComparison.Ordinal))
            return DependencyProperty.UnsetValue;

        return targetType == typeof(string) ? uri.AbsoluteUri : uri;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        var uri = value as Uri;
        if (value is string text)
            Uri.TryCreate(text, UriKind.Absolute, out uri);

        return [uri is { Host: "checkout.invalid" } ? uri : DependencyProperty.UnsetValue, Binding.DoNothing];
    }
}

public sealed class InspectionStatusConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values[1] is int quantity && quantity >= 10 && values[0] is bool status ? status : null;

    public object[] ConvertBack(object? value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        [value!, Binding.DoNothing];
}

public sealed class SupplierCheckoutRow : ObservableObject, IEditableObject
{
    private int? supplierId;
    private SupplierCheckoutRow? preferredSupplierRow;

    public SupplierCheckoutRow? PreferredSupplierRow
    {
        get => preferredSupplierRow;
        set => SetProperty(ref preferredSupplierRow, value);
    }
    private Uri manifestUri = new("https://checkout.invalid/mid");
    private string dockReference = "DOCK-0";
    private string pickupRoute = "Harbor desk";
    private SupplierChoice? dispatchSupplier;
    private int quantity = 7;
    private bool? inspected = false;
    private (int? SupplierId, int Quantity, bool? Inspected, SupplierChoice? DispatchSupplier, string PickupRoute, string DockReference, Uri ManifestUri)? original;

    public int Quantity
    {
        get => quantity;
        set
        {
            if (value is < 1 or > 99)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (SetProperty(ref quantity, value))
                OnPropertyChanged(nameof(DoubleQuantity));
        }
    }

    public int DoubleQuantity => Quantity * 2;

    public bool? CaptureInspection
    {
        set
        {
            CapturedInspection = value;
            InspectionCaptureWrites.Add(value);
        }
    }
    public int? CaptureSupplierId { set => CapturedSupplierId = value ?? CapturedSupplierId; }
    public SupplierChoice? CaptureSupplier { set => CapturedSupplier = value ?? CapturedSupplier; }

    public string CaptureRoute
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                CapturedRoute = value;
        }
    }

    internal List<bool?> InspectionCaptureWrites { get; } = [];
    internal bool? CapturedInspection { get; private set; }
    internal int? CapturedSupplierId { get; private set; }
    internal SupplierChoice? CapturedSupplier { get; private set; }
    internal string? CapturedRoute { get; private set; }

    public bool? Inspected
    {
        get => inspected;
        set => SetProperty(ref inspected, value);
    }

    public int SupplierIdRejections { get; private set; }

    public int? SupplierId
    {
        get => supplierId;
        set
        {
            if (value == 3)
            {
                SupplierIdRejections++;
                throw new ArgumentException("Inactive supplier.");
            }
            SetProperty(ref supplierId, value);
        }
    }

    public SupplierChoice? DispatchSupplier
    {
        get => dispatchSupplier;
        set
        {
            if (value?.Id == 3)
                throw new ArgumentException("Inactive dispatch supplier.");
            SetProperty(ref dispatchSupplier, value);
        }
    }

    public string PickupRoute
    {
        get => pickupRoute;
        set
        {
            if (value.Contains('!'))
                throw new ArgumentException("Route must not contain an exclamation mark.");
            SetProperty(ref pickupRoute, value);
        }
    }

    public int DockReferenceRejections { get; private set; }

    public string DockReference
    {
        get => dockReference;
        set
        {
            if (!value.StartsWith("DOCK-", StringComparison.Ordinal))
            {
                DockReferenceRejections++;
                throw new ArgumentException("A dock reference must start with DOCK-.");
            }
            SetProperty(ref dockReference, value);
        }
    }

    public Uri ManifestUri
    {
        get => manifestUri;
        set
        {
            if (!value.IsAbsoluteUri || value.Host != "checkout.invalid")
                throw new ArgumentException("Manifest URI must belong to the checkout host.");
            SetProperty(ref manifestUri, value);
        }
    }

    public void BeginEdit() => original ??= (SupplierId, Quantity, Inspected, DispatchSupplier, PickupRoute, DockReference, ManifestUri);

    public void CancelEdit()
    {
        if (original is not { } snapshot)
            return;
        SupplierId = snapshot.SupplierId;
        Quantity = snapshot.Quantity;
        Inspected = snapshot.Inspected;
        DispatchSupplier = snapshot.DispatchSupplier;
        PickupRoute = snapshot.PickupRoute;
        DockReference = snapshot.DockReference;
        ManifestUri = snapshot.ManifestUri;
        original = null;
    }

    public void EndEdit() => original = null;
}

public partial class StockSupplierGrid : DataGrid
{
    public StockSupplierGrid() => InitializeComponent();
}

public partial class CompiledSupplierGrid : DataGrid
{
    public CompiledSupplierGrid() => InitializeComponent();
}

internal static class SupplierColumnSmoke
{
    internal static void Run(bool stockOnly = false)
    {
        ExerciseSourceOnlyColumns(() => new StockSupplierGrid(), "stock", compiled: false);
        var stockPriorityRejectedPaste = ExerciseAggregateSupplierColumn(new StockSupplierGrid(), "stock", compiled: false);
        var stockPriorityClipboard = ExercisePriorityClipboardFallback(new StockSupplierGrid(), "stock");
        var stockItemAfterPaste = ExerciseAggregateSupplierItemColumn(new StockSupplierGrid(), "stock", compiled: false);
        var stockRouteAfterCommit = ExerciseAggregateRouteColumn(new StockSupplierGrid(), "stock", compiled: false);
        var stockManifestPasteDisplay = ExerciseAggregateManifestColumn(new StockSupplierGrid(), "stock", compiled: false);
        var stockDisplayAfterPaste = ExerciseAggregateInspectionColumn(new StockSupplierGrid(), "stock", compiled: false);
        var rejectedCommit = Exercise(new StockSupplierGrid(), "stock", compiled: false);
        if (stockOnly)
        {
            ExerciseManifestLinks(new StockSupplierGrid(), "stock", compiled: false);
            _ = ExerciseManifestSiblingCancel(new StockSupplierGrid(), "stock");
            return;
        }
        ExerciseSourceOnlyColumns(() => new CompiledSupplierGrid(), "compiled", compiled: true);
        var compiledPriorityRejectedPaste = ExerciseAggregateSupplierColumn(new CompiledSupplierGrid(), "compiled", compiled: true);
        Require(stockPriorityRejectedPaste == compiledPriorityRejectedPaste,
            "The row commit result for rejected explicit clipboard input must match stock WPF.");
        var compiledPriorityClipboard = ExercisePriorityClipboardFallback(new CompiledSupplierGrid(), "compiled");
        Require(stockPriorityClipboard == compiledPriorityClipboard,
            "The native PriorityBinding clipboard fallback must match stock WPF.");
        var compiledItemAfterPaste = ExerciseAggregateSupplierItemColumn(new CompiledSupplierGrid(), "compiled", compiled: true);
        Require(ReferenceEquals(stockItemAfterPaste, compiledItemAfterPaste),
            "Stock and compiled ComboBoxes must agree on the selected object immediately after paste.");
        var compiledRouteAfterCommit = ExerciseAggregateRouteColumn(new CompiledSupplierGrid(), "compiled", compiled: true);
        Require(compiledRouteAfterCommit == stockRouteAfterCommit,
            "Stock and compiled route text must behave the same immediately after a suggested selection commits.");
        var compiledManifestPasteDisplay = ExerciseAggregateManifestColumn(new CompiledSupplierGrid(), "compiled", compiled: true);
        Require(Equals(compiledManifestPasteDisplay, stockManifestPasteDisplay),
            "Stock and compiled hyperlinks must display the same URL immediately after native paste.");
        var compiledDisplayAfterPaste = ExerciseAggregateInspectionColumn(new CompiledSupplierGrid(), "compiled", compiled: true);
        Require(compiledDisplayAfterPaste == stockDisplayAfterPaste,
            "Stock and compiled checkboxes must display the same state immediately after native paste.");
        Exercise(new CompiledSupplierGrid(), "compiled", compiled: true, rejectedCommit);
        ExerciseOneTimeClipboard(new StockSupplierGrid(), "stock", compiled: false);
        ExerciseOneTimeClipboard(new CompiledSupplierGrid(), "compiled", compiled: true);
        ExerciseOneTimeComboClipboard(new StockSupplierGrid(), "stock", compiled: false);
        ExerciseOneTimeComboClipboard(new CompiledSupplierGrid(), "compiled", compiled: true);
        ExerciseManifestLinks(new StockSupplierGrid(), "stock", compiled: false);
        ExerciseManifestLinks(new CompiledSupplierGrid(), "compiled", compiled: true);
        var stockSiblingCancel = ExerciseManifestSiblingCancel(new StockSupplierGrid(), "stock");
        var compiledSiblingCancel = ExerciseManifestSiblingCancel(new CompiledSupplierGrid(), "compiled");
        Require(stockSiblingCancel == compiledSiblingCancel,
            "Cancelling a neighboring cell must match stock WPF with a realized hyperlink.");
    }

    private static void ExerciseSourceOnlyColumns(Func<DataGrid> createGrid, string variant, bool compiled)
    {
        (DependencyProperty Target, object Canceled, object Saved, object? Stored, Func<SupplierCheckoutRow, object?> Read)[] cases =
        [
            (ToggleButton.IsCheckedProperty, true, true, null, row => row.CapturedInspection),
            (Selector.SelectedValueProperty, 1, 2, 2, row => row.CapturedSupplierId),
            (Selector.SelectedItemProperty, SupplierChoice.Options[0], SupplierChoice.Options[1], SupplierChoice.Options[1], row => row.CapturedSupplier),
            (ComboBox.TextProperty, "not saved", "Receiving gate", "Receiving gate", row => row.CapturedRoute)
        ];

        for (var index = 0; index < cases.Length; index++)
        {
            var probe = cases[index];
            var grid = createGrid();
            var column = grid.Columns[11 + index];
            grid.Columns.Clear();
            grid.Columns.Add(column);
            var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow()).ToArray();
            var first = rows[0];
            var next = rows[72];
            grid.ItemsSource = rows;
            using var host = new HeadlessWindow(grid, 320, 200);

            var firstDisplay = Cell(first);
            CheckBinding(firstDisplay, first);
            var initial = probe.Read(first);
            var editor = Begin(first);
            CheckBinding(editor, first);
            var editorInitial = probe.Read(first);
            editor.SetCurrentValue(probe.Target, probe.Canceled);
            Require(Equals(probe.Read(first), editorInitial), $"{column.Header}: explicit input stays pending.");
            Require(grid.CancelEdit(DataGridEditingUnit.Row), $"{column.Header}: pending input can cancel.");
            HeadlessWindow.Pump();
            var afterCancel = probe.Read(first);
            Require(!Equals(afterCancel, probe.Canceled), $"{column.Header}: cancel discards the pending input.");

            editor = Begin(next);
            CheckBinding(editor, next);
            Require(VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                    grid.ItemContainerGenerator.ContainerFromItem(first) is null,
                $"{column.Header}: the first row must be unrealized during the next edit.");
            var before = probe.Read(next);
            editor.SetCurrentValue(probe.Target, probe.Saved);
            Require(Equals(probe.Read(next), before), $"{column.Header}: next input waits for commit.");
            var committed = grid.CommitEdit(DataGridEditingUnit.Row, true);
            HeadlessWindow.Pump();
            var after = probe.Read(next);
            CheckBinding(Cell(next), next);
            Require(committed && Equals(after, probe.Stored) && Equals(probe.Read(next), probe.Stored) &&
                    Equals(probe.Read(first), afterCancel), $"{column.Header}: row outcomes must match the native capture behavior.");
            if (probe.Target == ToggleButton.IsCheckedProperty)
            {
                Require(next.InspectionCaptureWrites.TakeLast(2).SequenceEqual(new bool?[] { true, null }),
                    "The checkbox writes the edit, then the display cell replaces it with its unset value.");
                Console.WriteLine($"{variant} checkbox attachment: display={initial ?? "null"}, editor={editorInitial ?? "null"}, commit writes={string.Join(", ", next.InspectionCaptureWrites.Select(value => value?.ToString() ?? "null"))}.");
            }
            else
                Console.WriteLine($"{variant} {column.Header}: captured {after} across row recycling.");

            FrameworkElement Cell(SupplierCheckoutRow row)
            {
                grid.ScrollIntoView(row, column);
                grid.UpdateLayout();
                HeadlessWindow.Pump();
                return column.GetCellContent(row) as FrameworkElement
                    ?? throw new InvalidOperationException($"{column.Header}: the native cell was not realized.");
            }

            FrameworkElement Begin(SupplierCheckoutRow row)
            {
                _ = Cell(row);
                grid.CurrentCell = new DataGridCellInfo(row, column);
                HeadlessWindow.Pump();
                Require(grid.BeginEdit(), $"{column.Header}: the native editor must open.");
                HeadlessWindow.Pump();
                return column.GetCellContent(row) as FrameworkElement
                    ?? throw new InvalidOperationException($"{column.Header}: the native editor was not realized.");
            }

            void CheckBinding(FrameworkElement target, SupplierCheckoutRow row)
            {
                var binding = target.GetBindingExpression(probe.Target);
                Require(binding is not null && binding.ParentBinding.Mode == BindingMode.OneWayToSource &&
                        binding.ParentBinding.UpdateSourceTrigger == UpdateSourceTrigger.Explicit &&
                        binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                        ReferenceEquals(binding.DataItem, row),
                    $"{column.Header}: the correct source-only binding must attach to the row.");
            }
        }
    }

    private static bool? ExerciseAggregateInspectionColumn(DataGrid grid, string variant, bool compiled)
    {
        var column = grid.Columns.OfType<DataGridCheckBoxColumn>()
            .Single(candidate => Equals(candidate.Header, "Inspection status"));
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow { Quantity = 12 }).ToArray();
        var first = rows[0];
        var next = rows[72];
        next.Inspected = null;
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        Require(ReferenceEquals(column.Binding, column.ClipboardContentBinding) &&
                column.SortMemberPath == nameof(SupplierCheckoutRow.Inspected),
            "The checkbox must retain its ordinary clipboard fallback and explicit sort path.");

        var display = Show(first, edit: false);
        Require(display.IsThreeState && display.IsChecked is false, "A complete row shows its inspection state.");
        first.Quantity = 9;
        HeadlessWindow.Pump();
        Require(display.IsChecked is null, "A change on the one-way quantity child must recompute the status.");
        first.Quantity = 12;
        HeadlessWindow.Pump();
        Require(display.IsChecked is false, "The inspection state returns when the row meets the quantity condition.");

        var editor = Show(first, edit: true);
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(first.Inspected is true && first.Quantity == 12 && next.Inspected is null,
            "The converter writes only the first binding on the edited row.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The aggregate inspection edit must cancel.");
        HeadlessWindow.Pump();
        Require(first.Inspected is false && Show(first, edit: false).IsChecked is false,
            "Cancel restores the row and its converted display state.");

        editor = Show(next, edit: true);
        Require(editor.IsChecked is null && grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
            "The recycled editor must show the new row's indeterminate state.");
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The aggregate inspection edit must commit.");
        HeadlessWindow.Pump();
        Require(next.Inspected is true && next.Quantity == 12 && first.Inspected is false,
            "Commit keeps only the recycled row's edit.");
        Require(column.OnCopyingCellClipboardContent(next) is true && column.OnCopyingCellClipboardContent(first) is false,
            "Copy must read the aggregate from both the visible row and the unrealized row.");

        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null, "Paste coverage starts with an unrealized row.");
        column.OnPastingCellClipboardContent(first, true);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The clipboard edit must commit.");
        HeadlessWindow.Pump();
        var displayAfterPaste = Show(first, edit: false).IsChecked;
        Require(first.Inspected is true && first.Quantity == 12 && next.Inspected is true &&
                column.OnCopyingCellClipboardContent(first) is true,
            "Paste updates the unrealized row's inspection value and its clipboard readback.");

        editor = Show(next, edit: true);
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, null);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The indeterminate aggregate state can commit.");
        HeadlessWindow.Pump();
        Require(next.Inspected is null && next.Quantity == 12 && first.Inspected is true,
            "ConvertBack preserves the nullable state through a second recycling pass.");
        Require(Show(first, edit: false).IsChecked is true,
            "The realized checkbox must display the pasted state after recycling.");
        Console.WriteLine($"{variant}: checkbox MultiBinding passed live conversion, cancel, recycled commit and native copy/paste. Display after paste={displayAfterPaste?.ToString() ?? "null"}, after recycling=True.");
        return displayAfterPaste;

        CheckBox Show(SupplierCheckoutRow row, bool edit)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                HeadlessWindow.Pump();
                Require(grid.BeginEdit(), "The aggregate checkbox editor must open.");
                HeadlessWindow.Pump();
            }
            var box = (CheckBox)column.GetCellContent(row);
            var expression = BindingOperations.GetMultiBindingExpression(box, ToggleButton.IsCheckedProperty);
            Require(expression is not null && ReferenceEquals(expression.ParentMultiBinding, column.Binding) &&
                    expression.ParentMultiBinding.Converter is InspectionStatusConverter &&
                    expression.BindingExpressions.Cast<BindingExpression>().All(child =>
                        ReferenceEquals(child.DataItem, row) &&
                        child.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0)),
                "Both aggregate children must bind on the native checkbox for the current row.");
            return box;
        }
    }

    private static bool ExerciseAggregateSupplierColumn(DataGrid grid, string variant, bool compiled)
    {
        var column = (DataGridComboBoxColumn)grid.Columns[15];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow { SupplierId = 1 }).ToArray();
        var first = rows[0];
        var next = rows[72];
        var preferred = new SupplierCheckoutRow { SupplierId = 1 };
        first.PreferredSupplierRow = preferred;
        next.SupplierId = 2;
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        var editor = Begin(first, activeIndex: 0);
        Require(editor.SelectedValue is 1, "The native supplier editor must display its preferred source.");
        editor.SetCurrentValue(Selector.SelectedValueProperty, 2);
        HeadlessWindow.Pump();
        Require(preferred.SupplierId == 2 && first.SupplierId == 1, "Supplier selection updates the active source.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The priority supplier edit must commit.");
        HeadlessWindow.Pump();
        Require(preferred.SupplierId == 2 && first.SupplierId == 1 && next.SupplierId == 2,
            "The preferred supplier receives the edit without changing the fallback.");

        editor = Begin(next, activeIndex: 1);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                editor.SelectedValue is 2, "The recycled supplier editor must use the new row fallback.");
        editor.SetCurrentValue(Selector.SelectedValueProperty, 1);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The fallback supplier edit can commit.");
        HeadlessWindow.Pump();
        Require(next.SupplierId == 1 && first.SupplierId == 1 && preferred.SupplierId == 2,
            "The fallback supplier edit reaches only the current row.");
        Require(column.ClipboardContentBinding is Binding { Mode: BindingMode.Default } clipboard &&
                clipboard.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "The independent clipboard binding must apply to an unrealized row.");
        Require(column.OnCopyingCellClipboardContent(first) is 1 && preferred.SupplierId == 2,
            "The explicit clipboard binding must copy the row supplier while selection uses the preferred one.");

        column.OnPastingCellClipboardContent(first, 3);
        var rejectedPasteCommitted = grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        Require(first.SupplierIdRejections > 0 && first.SupplierId == 1 && preferred.SupplierId == 2 && next.SupplierId == 1,
            "Rejected clipboard input must reach source validation and preserve all supplier fields.");
        if (!rejectedPasteCommitted)
        {
            Require(grid.CancelEdit(DataGridEditingUnit.Row), "The rejected clipboard edit must cancel.");
            HeadlessWindow.Pump();
        }
        Show(next);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "The target row must be unrealized before the corrected paste.");
        preferred.SupplierId = 1;
        column.OnPastingCellClipboardContent(first, 2);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The independent clipboard edit must commit.");
        HeadlessWindow.Pump();
        Require(first.SupplierId == 2 && preferred.SupplierId == 1 && next.SupplierId == 1 &&
                column.OnCopyingCellClipboardContent(first) is 2,
            "Paste writes only the destination row's explicit supplier field.");
        Require(Show(next).SelectedValue is 1 && grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                Show(first).SelectedValue is 1, "The recycled display still reads the higher-priority child.");
        first.PreferredSupplierRow = null;
        HeadlessWindow.Pump();
        Require(Show(first).SelectedValue is 2, "Removing the preferred child reveals the pasted fallback value.");
        Console.WriteLine($"{variant}: PriorityBinding selection and explicit clipboard binding passed preferred writes, recycled fallback, validated copy and paste. Rejected row commit={rejectedPasteCommitted}.");
        return rejectedPasteCommitted;

        ComboBox Show(SupplierCheckoutRow row)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            return (ComboBox)column.GetCellContent(row);
        }

        ComboBox Begin(SupplierCheckoutRow row, int activeIndex)
        {
            Show(row);
            grid.CurrentCell = new DataGridCellInfo(row, column);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), "The native priority supplier editor must open.");
            HeadlessWindow.Pump();
            var combo = (ComboBox)column.GetCellContent(row);
            var priority = BindingOperations.GetPriorityBindingExpression(combo, Selector.SelectedValueProperty)!;
            var child = (BindingExpression)priority.BindingExpressions[activeIndex];
            Require(ReferenceEquals(priority.ParentPriorityBinding, column.SelectedValueBinding) &&
                    ReferenceEquals(priority.ActiveBindingExpression, child) && ReferenceEquals(child.DataItem, row) &&
                    child.ParentBinding.Path.PathParameters.Count == (compiled ? activeIndex == 0 ? 2 : 1 : 0),
                "The canonical column must bind the expected child to its own row.");
            return combo;
        }
    }

    private static bool Exercise(DataGrid grid, string variant, bool compiled, bool? rejectedStockCommit = null)
    {
        Require(new[]
        {
            ((DataGridComboBoxColumn)grid.Columns[0]).SelectedValueBinding,
            ((DataGridTextColumn)grid.Columns[1]).Binding,
            ((DataGridCheckBoxColumn)grid.Columns[2]).Binding,
            ((DataGridComboBoxColumn)grid.Columns[3]).SelectedItemBinding,
            ((DataGridComboBoxColumn)grid.Columns[4]).TextBinding,
            ((DataGridTextColumn)grid.Columns[5]).Binding,
            ((DataGridHyperlinkColumn)grid.Columns[7]).Binding
        }.All(binding => binding is Binding { Mode: BindingMode.Default }),
            "The seven primary column bindings must leave direction to WPF target metadata.");
        grid.Columns.RemoveAt(9);
        grid.Columns.RemoveAt(8);
        grid.Columns.RemoveAt(7);
        var rows = Enumerable.Range(0, 75).Select(index => new SupplierCheckoutRow { SupplierId = (index % 2) + 1 }).ToArray();
        var first = rows[0];
        var next = rows[71];
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        var column = (DataGridComboBoxColumn)grid.Columns[0];
        Require(column.CanUserSort && !column.IsReadOnly && column.SortMemberPath == nameof(SupplierCheckoutRow.SupplierId),
            "The native ComboBox column must stay editable and retain its CLR sort path.");

        var firstDisplay = Show(first, edit: false);
        Require(firstDisplay.SelectedValue is 1, "The first row must show the stored supplier.");
        var editor = Show(first, edit: true);
        Require(!ReferenceEquals(editor, firstDisplay), "WPF must create its actual editing control.");
        editor.SetCurrentValue(Selector.SelectedValueProperty, 2);
        HeadlessWindow.Pump();
        Require(first.SupplierId == 2 && next.SupplierId == 2, "Selecting a supplier must write only the current row.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The supplier row edit must cancel.");
        HeadlessWindow.Pump();
        Require(first.SupplierId == 1 && Show(first, edit: false).SelectedValue is 1,
            "Cancel must restore the row and the display selection.");

        editor = Show(next, edit: true);
        Require(editor.SelectedValue is 2, "The next editor must resolve its own row.");
        editor.SetCurrentValue(Selector.SelectedValueProperty, 3);
        HeadlessWindow.Pump();
        var invalidSelection = editor.SelectedValue;
        var hasError = Validation.GetHasError(editor);
        var invalidCommit = grid.CommitEdit(DataGridEditingUnit.Row, true);
        Console.WriteLine($"{variant}: ComboBox rejected item had SelectedValue={invalidSelection}, error={hasError}, commit={invalidCommit}, row={next.SupplierId}.");
        Require(invalidSelection is 3 && hasError && next.SupplierId == 2 && first.SupplierId == 1,
            "WPF must flag the rejected supplier and keep both rows unchanged.");
        if (rejectedStockCommit is { } stockCommit)
            Require(invalidCommit == stockCommit, "The rejected row commit must match stock WPF.");
        if (invalidCommit)
            editor = Show(next, edit: true);
        editor.SetCurrentValue(Selector.SelectedValueProperty, 1);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A valid supplier edit must commit.");
        HeadlessWindow.Pump();
        Require(next.SupplierId == 1 && first.SupplierId == 1 && Show(next, edit: false).SelectedValue is 1,
            "Commit updates the selected value and the backing row.");

        editor = Show(first, edit: true);
        editor.SetCurrentValue(Selector.SelectedIndexProperty, -1);
        HeadlessWindow.Pump();
        Require(first.SupplierId is null && next.SupplierId == 1, "Clearing the combo must write null to the current row only.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A null supplier must commit.");
        grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
        HeadlessWindow.Pump();
        Require(grid.Items.Cast<SupplierCheckoutRow>().Select(row => row.SupplierId)
                .SequenceEqual(rows.Select(row => row.SupplierId).Order()),
            "WPF must sort by the stored nullable supplier ID.");
        Require(Show(first, edit: false).SelectedIndex == -1 && Show(next, edit: false).SelectedValue is 1,
            "Sorting and scrolling must retain both rows' selections.");
        Require(column.OnCopyingCellClipboardContent(next) is 1, "The column clipboard callback must read the effective supplier ID.");
        column.OnPastingCellClipboardContent(first, 2);
        HeadlessWindow.Pump();
        Require(first.SupplierId == 2 && next.SupplierId == 1 && Show(first, edit: false).SelectedValue is 2,
            "The column clipboard callback must write the same effective row binding.");
        Console.WriteLine($"{variant}: ComboBox column selection, validation, rollback, clear, sorting and clipboard callbacks passed.");
        ExerciseDirectColumns(grid, first, next, compiled: compiled);
        Console.WriteLine($"{variant}: direct text and three-state checkbox columns passed validation, rollback, recycling, sorting and clipboard callbacks.");
        ExerciseSupplierItem(grid, first, next, compiled);
        Console.WriteLine($"{variant}: direct supplier object selection preserved identity, validation, cancel, sorting and clipboard callbacks.");
        ExercisePickupRoute(grid, first, next, compiled);
        Console.WriteLine($"{variant}: editable ComboBox text passed typed and listed input, validation, rollback, sorting and clipboard callbacks.");
        ExerciseExplicitClipboard(grid, first, next, compiled);
        Console.WriteLine($"{variant}: Default clipboard bindings kept copy and paste independent of the displayed field, validated invalid input, and committed the correct row.");
        return invalidCommit;

        ComboBox Show(SupplierCheckoutRow row, bool edit)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The native ComboBox column must enter edit mode.");
                HeadlessWindow.Pump();
            }
            var combo = column.GetCellContent(row) as ComboBox
                ?? throw new InvalidOperationException("The native column must generate a ComboBox.");
            var binding = combo.GetBindingExpression(Selector.SelectedValueProperty)
                ?? throw new InvalidOperationException("The native ComboBox must have a selected value binding.");
            Require(ReferenceEquals(binding.ParentBinding, column.SelectedValueBinding) &&
                ReferenceEquals(binding.DataItem, row) && ReferenceEquals(combo.ItemsSource, SupplierChoice.Options) &&
                binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "Selection must use the row binding and the separate stock supplier list.");
            return combo;
        }
    }

    private static void ExerciseDirectColumns(DataGrid grid, SupplierCheckoutRow first, SupplierCheckoutRow next, bool compiled)
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        grid.Items.SortDescriptions.Clear();
        var text = (DataGridTextColumn)grid.Columns[1];
        var checks = (DataGridCheckBoxColumn)grid.Columns[2];
        Require(!text.IsReadOnly && text.SortMemberPath == nameof(SupplierCheckoutRow.Quantity) &&
            !checks.IsReadOnly && checks.SortMemberPath == nameof(SupplierCheckoutRow.Inspected),
            "Native columns must stay editable and expose the authored CLR sort paths.");

        var display = Show<TextBlock>(first, text, TextBlock.TextProperty, edit: false);
        display.SetCurrentValue(TextBlock.TextProperty, "19");
        HeadlessWindow.Pump();
        Require(first.Quantity == 7, "The default binding on the generated display must stay one-way.");
        var editor = Show<TextBox>(first, text, TextBox.TextProperty, edit: true);
        Require(editor.Text == "7", "The direct text editor must display its own row value.");
        AppSmoke.SetText(editor, "16");
        Require(first.Quantity == 16 && next.Quantity == 7, "A text edit must reach only the first row.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "Text row rollback must succeed.");
        HeadlessWindow.Pump();
        Require(first.Quantity == 7 && Show<TextBlock>(first, text, TextBlock.TextProperty, edit: false).Text == "7",
            "Cancel must restore the row and display value.");

        editor = Show<TextBox>(next, text, TextBox.TextProperty, edit: true);
        AppSmoke.SetText(editor, "invalid");
        Require(Validation.GetHasError(editor) && !grid.CommitEdit(DataGridEditingUnit.Row, true) &&
            next.Quantity == 7 && first.Quantity == 7,
            "An invalid quantity must block the direct text edit commit.");
        AppSmoke.SetText(editor, "100");
        Require(Validation.GetHasError(editor) && next.Quantity == 7,
            "Setter validation must preserve the current row.");
        AppSmoke.SetText(editor, "63");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A corrected direct text edit must commit.");
        Require(text.OnCopyingCellClipboardContent(next) is 63, "Copy must read the committed native column value.");

        var checkbox = Show<CheckBox>(first, checks, ToggleButton.IsCheckedProperty, edit: true);
        Require(checkbox.IsThreeState && checkbox.IsChecked is false, "The checkbox must begin in its row's false state.");
        checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(first.Inspected is true && next.Inspected is false, "The true state must write only to the current row.");
        checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, null);
        HeadlessWindow.Pump();
        Require(first.Inspected is null, "The indeterminate state must write a nullable value.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The checkbox edit must cancel.");
        HeadlessWindow.Pump();
        Require(first.Inspected is false && Show<CheckBox>(first, checks, ToggleButton.IsCheckedProperty, edit: false).IsChecked is false,
            "Cancel must restore the original checkbox state.");

        checkbox = Show<CheckBox>(next, checks, ToggleButton.IsCheckedProperty, edit: true);
        checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, null);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The nullable check state must commit.");
        Require(next.Inspected is null && first.Inspected is false, "Checkbox commit must stay on the edited row.");
        grid.Items.SortDescriptions.Add(new SortDescription(checks.SortMemberPath, ListSortDirection.Ascending));
        HeadlessWindow.Pump();
        Require(ReferenceEquals(grid.Items[0], next) &&
            Show<CheckBox>(next, checks, ToggleButton.IsCheckedProperty, edit: false).IsChecked is null,
            "Native checkbox sorting must preserve nullable state.");
        checks.OnPastingCellClipboardContent(first, true);
        text.OnPastingCellClipboardContent(first, "18");
        HeadlessWindow.Pump();
        Require(first.Inspected is true && first.Quantity == 18 && next.Inspected is null && next.Quantity == 63,
            "Native clipboard callbacks must write through the typed bindings to the chosen row.");

        var readout = grid.Columns.OfType<DataGridTextColumn>().Single(column => Equals(column.Header, "Count readout"));
        Require(readout.IsReadOnly && readout.SortMemberPath == nameof(SupplierCheckoutRow.DoubleQuantity) &&
            readout.Binding is Binding { Mode: BindingMode.Default } &&
            ReferenceEquals(readout.Binding, readout.ClipboardContentBinding),
            "A read-only default column must retain the native clipboard fallback and CLR sort path.");
        Require(Show<TextBlock>(first, readout, TextBlock.TextProperty, edit: false).Text == "36" &&
            readout.OnCopyingCellClipboardContent(first) is 36, "The read-only default column must display and copy its source.");
        first.Quantity = 20;
        HeadlessWindow.Pump();
        Require(Show<TextBlock>(first, readout, TextBlock.TextProperty, edit: false).Text == "40" &&
            readout.OnCopyingCellClipboardContent(first) is 40, "The read-only display and copy must follow live source updates.");
        readout.OnPastingCellClipboardContent(first, "41");
        HeadlessWindow.Pump();
        Require(first.Quantity == 20 && first.DoubleQuantity == 40, "WPF must skip paste on the read-only column.");
        first.Quantity = 18;
        HeadlessWindow.Pump();
        Console.WriteLine((compiled ? "WXSG" : "stock WPF") +
            ": default-mode column display, edit/cancel/commit, validation, sort and native clipboard callbacks passed.");

        T Show<T>(SupplierCheckoutRow row, DataGridBoundColumn column, DependencyProperty property, bool edit) where T : FrameworkElement
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The direct native column must enter edit mode.");
                HeadlessWindow.Pump();
            }
            var cell = column.GetCellContent(row) as T
                ?? throw new InvalidOperationException("The native bound column must create its own cell control.");
            var binding = cell.GetBindingExpression(property)
                ?? throw new InvalidOperationException("The display or editor must have the native binding.");
            Require(ReferenceEquals(binding.ParentBinding, column.Binding) && ReferenceEquals(binding.DataItem, row) &&
                binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native column must apply the exact authored binding to the current row.");
            return cell;
        }
    }

    private static void ExerciseSupplierItem(DataGrid grid, SupplierCheckoutRow first, SupplierCheckoutRow next, bool compiled)
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        grid.Items.SortDescriptions.Clear();
        var column = (DataGridComboBoxColumn)grid.Columns[3];
        var (harbor, warehouse, inactive) = (SupplierChoice.Options[0], SupplierChoice.Options[1], SupplierChoice.Options[2]);
        first.DispatchSupplier = harbor;
        next.DispatchSupplier = warehouse;
        Require(column.CanUserSort && !column.IsReadOnly && column.SortMemberPath == "DispatchSupplier.Name",
            "The authored nested sort path must stay on the editable selected-item column.");
        Require(ReferenceEquals(Show(first).SelectedItem, harbor), "The display must keep the list item's identity.");

        var editor = Show(first, edit: true);
        editor.SetCurrentValue(Selector.SelectedItemProperty, warehouse);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(first.DispatchSupplier, warehouse) && ReferenceEquals(next.DispatchSupplier, warehouse),
            "The selected list object must write into the current row.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "An object selection can be rolled back.");
        HeadlessWindow.Pump();
        Require(ReferenceEquals(first.DispatchSupplier, harbor) && ReferenceEquals(Show(first).SelectedItem, harbor),
            "Cancel restores the model and native display selection.");

        editor = Show(next, edit: true);
        editor.SetCurrentValue(Selector.SelectedItemProperty, inactive);
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(editor) && ReferenceEquals(next.DispatchSupplier, warehouse),
            "Setter validation must reject the inactive object.");
        editor.SetCurrentValue(Selector.SelectedItemProperty, null);
        HeadlessWindow.Pump();
        Require(next.DispatchSupplier is null && ReferenceEquals(first.DispatchSupplier, harbor),
            "Clearing selection must write null to the current row only.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A cleared object selection must commit.");
        grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
        HeadlessWindow.Pump();
        Require(ReferenceEquals(grid.Items[grid.Items.Count - 1], first) && ReferenceEquals(Show(first).SelectedItem, harbor),
            "Sorting by the selected supplier's display name must preserve the row binding.");
        Require(ReferenceEquals(column.OnCopyingCellClipboardContent(first), harbor), "Clipboard copy must use the selected item binding.");
        column.OnPastingCellClipboardContent(next, warehouse);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(next.DispatchSupplier, warehouse) && ReferenceEquals(Show(next).SelectedItem, warehouse) &&
            ReferenceEquals(first.DispatchSupplier, harbor), "Clipboard paste must assign the original object to the requested row.");

        ComboBox Show(SupplierCheckoutRow row, bool edit = false)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The selected-item cell must enter edit mode.");
                HeadlessWindow.Pump();
            }
            var combo = (ComboBox)column.GetCellContent(row);
            var binding = combo.GetBindingExpression(Selector.SelectedItemProperty);
            Require(binding is not null && ReferenceEquals(binding.ParentBinding, column.SelectedItemBinding) &&
                ReferenceEquals(binding.DataItem, row) && binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native control must use the exact column binding with its current row.");
            return combo;
        }
    }

    private static SupplierChoice? ExerciseAggregateSupplierItemColumn(DataGrid grid, string variant, bool compiled)
    {
        var column = grid.Columns.OfType<DataGridComboBoxColumn>()
            .Single(candidate => Equals(candidate.Header, "Current dispatch supplier"));
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow { Quantity = 12 }).ToArray();
        var first = rows[0];
        var next = rows[72];
        var harbor = SupplierChoice.Options[0];
        var warehouse = SupplierChoice.Options[1];
        var inactive = SupplierChoice.Options[2];
        var archivedHarbor = new SupplierChoice(harbor.Id, "Former harbor name");
        first.DispatchSupplier = archivedHarbor;
        next.DispatchSupplier = warehouse;
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        Require(!column.IsReadOnly && ReferenceEquals(column.SelectedItemBinding, column.ClipboardContentBinding) &&
                column.SortMemberPath == "DispatchSupplier.Name",
            "The effective item binding must preserve native editability, fallback and the authored sort path.");
        var display = Show(first);
        Require(ReferenceEquals(display.SelectedItem, harbor) && ReferenceEquals(first.DispatchSupplier, archivedHarbor),
            "The child converter resolves a retired model object to the canonical supplier.");
        first.Quantity = 9;
        HeadlessWindow.Pump();
        Require(display.SelectedItem is null && ReferenceEquals(first.DispatchSupplier, archivedHarbor),
            "The read-only quantity input clears the display while leaving the saved supplier alone.");
        first.Quantity = 12;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(display.SelectedItem, harbor), "The displayed choice updates when the row is available.");

        var editor = Show(first, edit: true);
        editor.SetCurrentValue(Selector.SelectedItemProperty, warehouse);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(first.DispatchSupplier, warehouse) && ReferenceEquals(next.DispatchSupplier, warehouse) &&
                first.Quantity == 12, "The post-conversion object must write only to the active supplier property.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The supplier edit must cancel.");
        HeadlessWindow.Pump();
        Require(ReferenceEquals(first.DispatchSupplier, archivedHarbor) && ReferenceEquals(Show(first).SelectedItem, harbor),
            "Cancelling restores the original object and canonical display choice.");

        editor = Show(next, edit: true);
        Require(ReferenceEquals(editor.SelectedItem, warehouse) &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "The recycled editor starts from the new row's supplier.");
        editor.SetCurrentValue(Selector.SelectedItemProperty, inactive);
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(editor) && ReferenceEquals(next.DispatchSupplier, warehouse),
            "The inactive object must trigger setter validation and preserve the model.");
        editor.SetCurrentValue(Selector.SelectedItemProperty, null);
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(editor) && next.DispatchSupplier is null,
            "Clearing the selection sends null and clears the native validation error.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The null selection must commit.");
        HeadlessWindow.Pump();
        Require(ReferenceEquals(column.OnCopyingCellClipboardContent(first), harbor) &&
                column.OnCopyingCellClipboardContent(next) is null &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "Copy uses the converted canonical object for an unrealized row and returns null for the cleared row.");

        column.OnPastingCellClipboardContent(first, warehouse);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The pasted supplier must commit.");
        HeadlessWindow.Pump();
        var pasteDisplay = Show(first).SelectedItem as SupplierChoice;
        Require(ReferenceEquals(first.DispatchSupplier, warehouse) && ReferenceEquals(column.OnCopyingCellClipboardContent(first), warehouse) &&
                first.Quantity == 12 && next.DispatchSupplier is null,
            "Paste preserves supplier reference identity and the unrelated row and quantity.");
        Show(next);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                ReferenceEquals(Show(first).SelectedItem, warehouse),
            "The pasted object remains selected after row recycling.");
        Console.WriteLine($"{variant}: supplier SelectedItem MultiBinding passed alias conversion, validation, cancel, clear, recycling and native copy/paste.");
        return pasteDisplay;

        ComboBox Show(SupplierCheckoutRow row, bool edit = false)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The aggregate supplier editor must open.");
                HeadlessWindow.Pump();
            }
            var combo = (ComboBox)column.GetCellContent(row);
            var expression = BindingOperations.GetMultiBindingExpression(combo, Selector.SelectedItemProperty);
            Require(expression is not null && ReferenceEquals(expression.ParentMultiBinding, column.SelectedItemBinding) &&
                    expression.ParentMultiBinding.Converter is SupplierSelectionConverter &&
                    expression.BindingExpressions[0] is BindingExpression
                    {
                        ParentBinding.Converter: SupplierAliasConverter,
                        ParentBinding.ConverterParameter: SupplierChoice[] options
                    } && ReferenceEquals(options, SupplierChoice.Options) &&
                    expression.BindingExpressions.Cast<BindingExpression>().All(child =>
                        ReferenceEquals(child.DataItem, row) &&
                        child.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0)),
                "The native ComboBox must use the expected compiled row children and the original converter resources.");
            return combo;
        }
    }

    private static (bool CloneFailed, bool Committed, int? SupplierId, int? PreferredId)
        ExercisePriorityClipboardFallback(DataGrid grid, string variant)
    {
        var column = (DataGridComboBoxColumn)grid.Columns[15];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        column.ClipboardContentBinding = null;
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow { SupplierId = 1 }).ToArray();
        var row = rows[72];
        var preferred = new SupplierCheckoutRow { SupplierId = 2 };
        row.PreferredSupplierRow = preferred;
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        Require(!column.IsReadOnly && ReferenceEquals(column.ClipboardContentBinding, column.SelectedValueBinding) &&
                column.ClipboardContentBinding is PriorityBinding,
            "Removing the explicit clipboard binding restores the native priority fallback.");
        Require(grid.ItemContainerGenerator.ContainerFromItem(row) is null && column.OnCopyingCellClipboardContent(row) is 2,
            "Native priority copy reads the active child even for an unrealized row.");

        grid.ScrollIntoView(row, column);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        try
        {
            column.OnPastingCellClipboardContent(row, 1);
            var committed = grid.CommitEdit(DataGridEditingUnit.Row, true);
            HeadlessWindow.Pump();
            Console.WriteLine($"{variant}: PriorityBinding native fallback paste returned commit={committed}, row={row.SupplierId}, preferred={preferred.SupplierId}.");
            return (false, committed, row.SupplierId, preferred.SupplierId);
        }
        catch (ArgumentOutOfRangeException error) when (error.StackTrace?.Contains(
                   "System.Windows.Data.PriorityBinding.InitializeClone", StringComparison.Ordinal) == true)
        {
            Require(row.SupplierId == 1 && preferred.SupplierId == 2,
                "The native clone failure must precede any source update.");
            Console.WriteLine($"{variant}: PriorityBinding native fallback copy passed; paste threw ArgumentOutOfRangeException in PriorityBinding.InitializeClone.");
            return (true, false, row.SupplierId, preferred.SupplierId);
        }
    }

    private static string? ExerciseAggregateRouteColumn(DataGrid grid, string variant, bool compiled)
    {
        var column = grid.Columns.OfType<DataGridComboBoxColumn>()
            .Single(candidate => Equals(candidate.Header, "Pickup route text"));
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow { Quantity = 12 }).ToArray();
        var first = rows[0];
        var next = rows[72];
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        Require(!column.IsReadOnly && ReferenceEquals(column.TextBinding, column.ClipboardContentBinding) &&
                column.SortMemberPath == nameof(SupplierCheckoutRow.PickupRoute),
            "The effective text aggregate must retain clipboard fallback and the authored sort member.");
        Require(Show(first).Text == "Harbor desk", "The generated ComboBox displays the converted route.");
        var editor = Show(first, edit: true);
        AppSmoke.SetText(EditableTextBox(editor), "Temporary ramp");
        Require(editor.SelectedItem is null && first.PickupRoute == "Temporary ramp" && next.PickupRoute == "Harbor desk",
            "Free text must update the currently edited row only.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The aggregate route cancel must succeed.");
        HeadlessWindow.Pump();
        Require(first.PickupRoute == "Harbor desk" && Show(first).Text == "Harbor desk",
            "Cancelling restores both the row and displayed route.");

        editor = Show(next, edit: true);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                editor.Text == "Harbor desk", "The recycled route editor starts on its own row.");
        AppSmoke.SetText(EditableTextBox(editor), "Invalid!");
        Require(Validation.GetHasError(editor) && next.PickupRoute == "Harbor desk",
            "The invalid text must raise a validation error and preserve the source.");
        editor.SetCurrentValue(Selector.SelectedItemProperty, SupplierChoice.PickupRoutes[1]);
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(editor) && next.PickupRoute == "Yard gate",
            "Selecting a suggestion must clear validation and save the route.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A suggested route can commit.");
        HeadlessWindow.Pump();
        var routeDisplay = Show(next).Text;
        var nextCopy = column.OnCopyingCellClipboardContent(next);
        var firstCopy = column.OnCopyingCellClipboardContent(first);
        var firstUnrealized = grid.ItemContainerGenerator.ContainerFromItem(first) is null;
        Require(Equals(nextCopy, "Yard gate") && Equals(firstCopy, "Harbor desk") && firstUnrealized,
            "Copy reads the effective text source for visible and unrealized rows.");

        column.OnPastingCellClipboardContent(first, "Offshore gate");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The aggregate route paste can commit.");
        HeadlessWindow.Pump();
        Require(first.PickupRoute == "Offshore gate" && next.PickupRoute == "Yard gate" &&
                first.Quantity == 12 && Equals(column.OnCopyingCellClipboardContent(first), "Offshore gate"),
            "Native paste must change the correct row's route and preserve the converter's other input.");
        Require(Show(next).Text == "Yard gate", "The selected route must display when the row is realized again.");
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null && Show(first).Text == "Offshore gate",
            "Recycling displays the saved route from native paste.");
        Console.WriteLine($"{variant}: route ComboBox MultiBinding passed free text, validation recovery by selection, cancellation, recycling and native copy/paste. Text immediately after commit='{routeDisplay ?? "<null>"}'.");
        return routeDisplay;

        ComboBox Show(SupplierCheckoutRow row, bool edit = false)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The aggregate route editor must open.");
                HeadlessWindow.Pump();
            }
            var combo = (ComboBox)column.GetCellContent(row);
            var expression = BindingOperations.GetMultiBindingExpression(combo, ComboBox.TextProperty);
            Require(expression is not null && ReferenceEquals(expression.ParentMultiBinding, column.TextBinding) &&
                    expression.ParentMultiBinding.Converter is PickupRouteConverter &&
                    expression.BindingExpressions.Cast<BindingExpression>().All(child =>
                        ReferenceEquals(child.DataItem, row) &&
                        child.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0)),
                "The displayed and editable ComboBox must use the same native aggregate on the current row.");
            return combo;
        }
    }

    private static void ExercisePickupRoute(DataGrid grid, SupplierCheckoutRow first, SupplierCheckoutRow next, bool compiled)
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        grid.Items.SortDescriptions.Clear();
        var column = (DataGridComboBoxColumn)grid.Columns[4];
        Require(column.CanUserSort && !column.IsReadOnly && column.SortMemberPath == nameof(SupplierCheckoutRow.PickupRoute),
            "A text-only ComboBox column must stay editable and sort on its row text.");
        Require(Show(first).Text == "Harbor desk", "The ComboBox display must show the row's text.");

        var editor = Show(first, edit: true);
        AppSmoke.SetText(EditableTextBox(editor), "Custom ramp");
        Require(editor.SelectedItem is null && first.PickupRoute == "Custom ramp" && next.PickupRoute == "Harbor desk",
            "Unlisted text must write only to the row in edit mode.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "Free-text edits must be cancellable.");
        HeadlessWindow.Pump();
        Require(first.PickupRoute == "Harbor desk" && Show(first).Text == "Harbor desk",
            "Cancel must restore the model and display text.");

        editor = Show(next, edit: true);
        AppSmoke.SetText(EditableTextBox(editor), "Invalid!");
        Require(Validation.GetHasError(editor) && next.PickupRoute == "Harbor desk",
            "The row setter must reject invalid free text.");
        editor.SetCurrentValue(Selector.SelectedItemProperty, SupplierChoice.PickupRoutes[1]);
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(editor) && next.PickupRoute == "Yard gate" && first.PickupRoute == "Harbor desk",
            "A suggested item must update the row's text and clear validation.");
        AppSmoke.SetText(EditableTextBox(editor), "South ramp");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "Valid custom text must commit.");
        HeadlessWindow.Pump();
        Require(next.PickupRoute == "South ramp" && Show(next).Text == "South ramp",
            "Committed free text must stay on the edited row.");
        grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Descending));
        HeadlessWindow.Pump();
        Require(ReferenceEquals(grid.Items[0], next), "Sorting must move the row with the new text to the front.");
        Require(column.OnCopyingCellClipboardContent(next) is "South ramp", "Clipboard copy must read the effective text binding.");
        column.OnPastingCellClipboardContent(first, "North ramp");
        HeadlessWindow.Pump();
        Require(first.PickupRoute == "North ramp" && next.PickupRoute == "South ramp",
            "Clipboard paste must write the custom text to the requested row.");

        ComboBox Show(SupplierCheckoutRow row, bool edit = false)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (edit)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Require(grid.BeginEdit(), "The native ComboBox must enter text edit mode.");
                HeadlessWindow.Pump();
            }
            var combo = (ComboBox)column.GetCellContent(row);
            var binding = combo.GetBindingExpression(ComboBox.TextProperty);
            Require(binding is not null && ReferenceEquals(binding.ParentBinding, column.TextBinding) &&
                ReferenceEquals(binding.DataItem, row) && binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native editor must use the exact text binding with its current row.");
            return combo;
        }

    }

    private static TextBox EditableTextBox(ComboBox combo)
    {
        combo.ApplyTemplate();
        return (TextBox)combo.Template.FindName("PART_EditableTextBox", combo);
    }

    private static void ExerciseExplicitClipboard(DataGrid grid, SupplierCheckoutRow first, SupplierCheckoutRow next, bool compiled)
    {
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        grid.Items.SortDescriptions.Clear();
        var text = (DataGridTextColumn)grid.Columns[5];
        var template = (DataGridTemplateColumn)grid.Columns[6];
        first.DockReference = "DOCK-41";
        next.DockReference = "DOCK-72";
        Require(!text.IsReadOnly && text.SortMemberPath == nameof(SupplierCheckoutRow.PickupRoute) &&
            !template.CanUserSort && string.IsNullOrEmpty(template.SortMemberPath),
            "Clipboard paths must neither override the display sort path nor make a template column sortable.");

        foreach (var column in new DataGridColumn[] { text, template })
        {
            Require(column.ClipboardContentBinding is Binding binding &&
                binding.Mode == BindingMode.Default &&
                binding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The column must keep Default on its explicit native clipboard binding.");
            Require(column.OnCopyingCellClipboardContent(first) is "DOCK-41" &&
                column.OnCopyingCellClipboardContent(next) is "DOCK-72",
                "Native copy must evaluate the dock reference for each row.");
        }
        grid.ScrollIntoView(first, text);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        Require(text.GetCellContent(first) is TextBlock { Text: "North ramp" },
            "The bound column must display the route label alongside its separate clipboard path.");

        grid.ScrollIntoView(next, text);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        text.OnPastingCellClipboardContent(next, "invalid");
        HeadlessWindow.Pump();
        var invalidCommit = grid.CommitEdit(DataGridEditingUnit.Row, true);
        HeadlessWindow.Pump();
        Require(!invalidCommit && next.DockReferenceRejections > 0 && next.DockReference == "DOCK-72" &&
            next.PickupRoute == "South ramp", $"Invalid clipboard input must reach validation and leave both fields unchanged. Commit={invalidCommit}, rejected={next.DockReferenceRejections}.");
        // An invalid clipboard value can leave the native cell in error and block the next BeginEdit.
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The invalid paste transaction must cancel.");
        HeadlessWindow.Pump();
        grid.ScrollIntoView(next, text);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        text.OnPastingCellClipboardContent(next, "DOCK-83");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The bound-column paste must commit.");
        HeadlessWindow.Pump();
        Require(next.DockReference == "DOCK-83" && next.PickupRoute == "South ramp" && first.DockReference == "DOCK-41",
            "Bound-column paste must write the clipboard field on the destination row.");

        grid.ScrollIntoView(first, template);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        template.PastingCellClipboardContent += (_, args) =>
        {
            Require(ReferenceEquals(args.Item, first) && ReferenceEquals(args.Column, template),
                "Native paste events must identify the exact template column and row.");
            args.Content = args.Content is "skip" ? null : "DOCK-94";
        };
        template.OnPastingCellClipboardContent(first, "skip");
        Require(first.DockReference == "DOCK-41", "Cancelling the native paste event must prevent a write.");
        template.OnPastingCellClipboardContent(first, "import");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The template-column paste must commit.");
        HeadlessWindow.Pump();
        Require(first.DockReference == "DOCK-94" && first.PickupRoute == "North ramp" && next.DockReference == "DOCK-83",
            "Template-column paste must use the rewritten event value without changing the display field.");
        Require(template.OnCopyingCellClipboardContent(first) is "DOCK-94", "Copy must see the updated clipboard source.");
    }

    private static Uri? ExerciseAggregateManifestColumn(DataGrid grid, string variant, bool compiled)
    {
        var column = grid.Columns.OfType<DataGridHyperlinkColumn>()
            .Single(candidate => Equals(candidate.Header, "Validated manifest"));
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 80).Select(_ => new SupplierCheckoutRow()).ToArray();
        var first = rows[0];
        var next = rows[72];
        first.DockReference = "DOCK-11";
        first.ManifestUri = new Uri("https://checkout.invalid/first");
        next.DockReference = "DOCK-72";
        next.ManifestUri = new Uri("https://checkout.invalid/next");
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);

        Require(!column.IsReadOnly && ReferenceEquals(column.Binding, column.ClipboardContentBinding) &&
                column.SortMemberPath == "ManifestUri.AbsolutePath",
            "The aggregate must preserve native editability, clipboard fallback, and the authored sort path.");
        var (link, label) = Display(first);
        Require(Equals(link.NavigateUri, first.ManifestUri) && Equals(label.Content, "DOCK-11"),
            "The native hyperlink must display the aggregate URI with its independent label.");
        first.DockReference = "DOCK-12";
        HeadlessWindow.Pump();
        Require(Equals(label.Content, "DOCK-12") && Equals(link.NavigateUri, first.ManifestUri),
            "The label continues to update while the aggregate's OneTime child remains independent.");

        var editor = Edit(first);
        Require(editor.Text == first.ManifestUri.AbsoluteUri, "The converter presents the same URI as editor text.");
        AppSmoke.SetText(editor, "https://checkout.invalid/cancel");
        Require(first.ManifestUri.AbsolutePath == "/cancel" && next.ManifestUri.AbsolutePath == "/next",
            "A valid edit must write to only the active row's URI.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The aggregate URI edit must cancel.");
        HeadlessWindow.Pump();
        Require(first.ManifestUri.AbsolutePath == "/first" && Equals(Display(first).Link.NavigateUri, first.ManifestUri),
            "Cancellation restores the original row value and NavigateUri.");

        editor = Edit(next);
        Require(editor.Text == next.ManifestUri.AbsoluteUri &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "The recycled editor must load its own URI.");
        AppSmoke.SetText(editor, "https://other.invalid/invalid");
        Require(Validation.GetHasError(editor) && !grid.CommitEdit(DataGridEditingUnit.Row, true) &&
                next.ManifestUri.AbsolutePath == "/next", "The invalid URL must fail conversion and block commit.");
        AppSmoke.SetText(editor, "https://checkout.invalid/committed");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A corrected URL can commit.");
        HeadlessWindow.Pump();
        var (nextLink, nextLabel) = Display(next);
        Require(next.ManifestUri.AbsolutePath == "/committed" && Equals(nextLink.NavigateUri, next.ManifestUri) &&
                Equals(nextLabel.Content, "DOCK-72"), "The committed link uses the new URI and the unchanged label.");
        Require(Equals(column.OnCopyingCellClipboardContent(next), next.ManifestUri) &&
                Equals(column.OnCopyingCellClipboardContent(first), first.ManifestUri) &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "Copy must return a URI for both visible and unrealized rows.");

        column.OnPastingCellClipboardContent(first, "https://checkout.invalid/pasted");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The clipboard edit can commit.");
        HeadlessWindow.Pump();
        var pasteDisplay = Display(first).Link.NavigateUri;
        Require(first.ManifestUri.AbsolutePath == "/pasted" && next.ManifestUri.AbsolutePath == "/committed" &&
                first.DockReference == "DOCK-12" && Equals(column.OnCopyingCellClipboardContent(first), first.ManifestUri),
            "Pasting a string URI updates the target and preserves the label and other row.");
        Display(next);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                Equals(Display(first).Link.NavigateUri, first.ManifestUri),
            "The recycled hyperlink must display the pasted URI.");
        Console.WriteLine($"{variant}: hyperlink MultiBinding passed URI display, edit validation, cancel, recycling and native copy/paste.");
        return pasteDisplay;

        (Hyperlink Link, ContentPresenter Label) Display(SupplierCheckoutRow row)
        {
            ScrollTo(row);
            var block = (TextBlock)column.GetCellContent(row);
            var hyperlink = (Hyperlink)block.Inlines.FirstInline;
            RequireMultiBinding(hyperlink, Hyperlink.NavigateUriProperty, row);
            return (hyperlink, (ContentPresenter)((InlineUIContainer)hyperlink.Inlines.FirstInline).Child);
        }

        TextBox Edit(SupplierCheckoutRow row)
        {
            ScrollTo(row);
            grid.CurrentCell = new DataGridCellInfo(row, column);
            Require(grid.BeginEdit(), "The native URI editor must open.");
            HeadlessWindow.Pump();
            var textBox = (TextBox)column.GetCellContent(row);
            RequireMultiBinding(textBox, TextBox.TextProperty, row);
            return textBox;
        }

        void ScrollTo(SupplierCheckoutRow row)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
        }

        void RequireMultiBinding(DependencyObject control, DependencyProperty property, SupplierCheckoutRow row)
        {
            var expression = BindingOperations.GetMultiBindingExpression(control, property);
            Require(expression is not null && ReferenceEquals(expression.ParentMultiBinding, column.Binding) &&
                    expression.ParentMultiBinding.Converter is ManifestLinkConverter &&
                    expression.BindingExpressions.Cast<BindingExpression>().All(child =>
                        ReferenceEquals(child.DataItem, row) &&
                        child.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0)),
                "The display and editor must use the native aggregate and the expected row paths.");
        }
    }

    private static void ExerciseManifestLinks(DataGrid grid, string variant, bool compiled)
    {
        var column = (DataGridHyperlinkColumn)grid.Columns[7];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 75).Select(_ => new SupplierCheckoutRow()).ToArray();
        var first = rows[0];
        var next = rows[71];
        first.DockReference = "DOCK-94";
        next.DockReference = "DOCK-83";
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);
        first.ManifestUri = new Uri("https://checkout.invalid/zeta");
        next.ManifestUri = new Uri("https://checkout.invalid/yard");
        Require(column.CanUserSort && !column.IsReadOnly && column.SortMemberPath == "ManifestUri.AbsolutePath",
            "The hyperlink must remain editable with its own URI sort path.");
        var (link, label) = Display(first);
        var labelBinding = BindingOperations.GetBindingExpression(label, ContentPresenter.ContentProperty);
        Require(labelBinding is { ParentBinding.Mode: BindingMode.Default } &&
            ReferenceEquals(labelBinding.ParentBinding, column.ContentBinding) &&
            ReferenceEquals(labelBinding.DataItem, first) &&
            labelBinding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The native hyperlink presenter must receive the separate default-mode label binding.");
        label.SetCurrentValue(ContentPresenter.ContentProperty, "temporary label");
        HeadlessWindow.Pump();
        Require(first.DockReference == "DOCK-94",
            "Changing the label presenter must leave the source alone under its default metadata.");
        Require(link.TargetName == "DispatchManifest" && Equals(link.NavigateUri, first.ManifestUri) && Equals(label.Content, "DOCK-94"),
            "The native link must use the manifest URI and show the independent dock reference.");
        first.DockReference = "DOCK-96";
        HeadlessWindow.Pump();
        Require(Equals(label.Content, "DOCK-96") && Equals(link.NavigateUri, first.ManifestUri),
            "Changing the dock reference must update the existing label without changing the URI.");

        var editor = Edit(first);
        AppSmoke.SetText(editor, "https://checkout.invalid/cancel");
        Require(first.ManifestUri.AbsolutePath == "/cancel" && next.ManifestUri.AbsolutePath == "/yard",
            "URI edits must reach only the row in edit mode.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The manifest edit must cancel.");
        HeadlessWindow.Pump();
        Require(first.ManifestUri.AbsolutePath == "/zeta" && Equals(Display(first).Link.NavigateUri, first.ManifestUri),
            "Cancel must restore the original navigation target.");

        editor = Edit(next);
        AppSmoke.SetText(editor, "https://other.invalid/yard");
        Require(Validation.GetHasError(editor) && next.ManifestUri.AbsolutePath == "/yard",
            "Native validation must reject a manifest outside the checkout host.");
        AppSmoke.SetText(editor, "https://checkout.invalid/alpha");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A corrected manifest must commit.");
        HeadlessWindow.Pump();
        var (nextLink, nextLabel) = Display(next);
        Require(next.ManifestUri.AbsolutePath == "/alpha" && Equals(nextLink.NavigateUri, next.ManifestUri) &&
            Equals(nextLabel.Content, "DOCK-83"), "Commit must update the next row's URI without touching its label.");
        grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
        HeadlessWindow.Pump();
        Require(ReferenceEquals(grid.Items[0], next) &&
            Equals(column.OnCopyingCellClipboardContent(next), next.ManifestUri),
            "Sorting must move the edited row, and clipboard fallback must read its URI.");
        column.ContentBinding = null;
        HeadlessWindow.Pump();
        Require(Equals(Display(next).Label.Content, next.ManifestUri),
            "Removing a custom label must restore the native URI content fallback.");
        Console.WriteLine($"{variant}: hyperlink column passed live labels, URI editing, validation, rollback, sorting and native fallback.");

        (Hyperlink Link, ContentPresenter Label) Display(SupplierCheckoutRow row)
        {
            ScrollTo(row);
            var text = (TextBlock)column.GetCellContent(row);
            var link = (Hyperlink)text.Inlines.FirstInline;
            var label = (ContentPresenter)((InlineUIContainer)link.Inlines.FirstInline).Child;
            RequireBinding(link, Hyperlink.NavigateUriProperty, column.Binding, row);
            RequireBinding(label, ContentPresenter.ContentProperty, column.ContentBinding ?? column.Binding, row);
            return (link, label);
        }

        TextBox Edit(SupplierCheckoutRow row)
        {
            ScrollTo(row);
            grid.CurrentCell = new DataGridCellInfo(row, column);
            Require(grid.BeginEdit(), "The native hyperlink column must enter edit mode.");
            HeadlessWindow.Pump();
            var editor = (TextBox)column.GetCellContent(row);
            RequireBinding(editor, TextBox.TextProperty, column.Binding, row);
            return editor;
        }

        void ScrollTo(SupplierCheckoutRow row)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
        }

        void RequireBinding(DependencyObject target, DependencyProperty property, BindingBase expected, SupplierCheckoutRow row)
        {
            var expression = BindingOperations.GetBindingExpression(target, property);
            Require(expression is not null && ReferenceEquals(expression.ParentBinding, expected) &&
                ReferenceEquals(expression.DataItem, row) && expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native hyperlink display or editor must be bound to the current row.");
        }
    }

    private static bool ExerciseManifestSiblingCancel(DataGrid grid, string variant)
    {
        var units = (DataGridTextColumn)grid.Columns[1];
        var manifest = (DataGridHyperlinkColumn)grid.Columns[7];
        grid.Columns.Clear();
        grid.Columns.Add(units);
        grid.Columns.Add(manifest);
        var row = new SupplierCheckoutRow();
        grid.ItemsSource = new[] { row };
        using var host = new HeadlessWindow(grid, 340, 210);
        grid.CurrentCell = new DataGridCellInfo(row, units);
        Require(grid.BeginEdit(), "The neighboring quantity cell must enter edit mode.");
        HeadlessWindow.Pump();
        Require(manifest.GetCellContent(row) is TextBlock { Inlines.FirstInline: Hyperlink },
            "The neighboring native hyperlink must be realized during the quantity edit.");
        AppSmoke.SetText((TextBox)units.GetCellContent(row), "17");
        Require(row.Quantity == 17, "The quantity edit must reach the row before cancel.");
        try
        {
            Require(grid.CancelEdit(DataGridEditingUnit.Row), "The neighboring row edit must cancel.");
            HeadlessWindow.Pump();
            Require(row.Quantity == 7, "Cancel must restore the previous quantity.");
            Console.WriteLine($"{variant}: cancelling next to a realized hyperlink restored the row.");
            return false;
        }
        catch (ArgumentException error) when (error.StackTrace?.Contains("System.Windows.Controls.DataGridHelper.UpdateTarget",
                   StringComparison.Ordinal) == true)
        {
            Console.WriteLine($"{variant}: cancelling next to a realized hyperlink hit WPF's VisualTreeHelper exception.");
            return true;
        }
    }

    private static void ExerciseOneTimeClipboard(DataGrid grid, string variant, bool compiled)
    {
        var column = (DataGridTextColumn)grid.Columns[8];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 75).Select(_ => new SupplierCheckoutRow()).ToArray();
        var first = rows[0];
        var next = rows[71];
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 340, 210);
        Require(!column.IsReadOnly && ReferenceEquals(column.Binding, column.ClipboardContentBinding) &&
            column.Binding is Binding { Mode: BindingMode.OneTime } binding &&
            binding.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The OneTime primary binding must be the editable column's native clipboard fallback.");
        var display = Show(first);
        Require(display.Text == "7", "OneTime must sample the initial row value.");
        first.Quantity = 18;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(display, Show(first)) && display.Text == "7",
            "The original OneTime display must keep its snapshot.");
        Require(column.OnCopyingCellClipboardContent(first) is 18, "A new clipboard read must sample the current model.");

        grid.CurrentCell = new DataGridCellInfo(first, column);
        Require(grid.BeginEdit(), "WPF permits a OneTime column to enter edit mode.");
        HeadlessWindow.Pump();
        AppSmoke.SetText((TextBox)column.GetCellContent(first), "25");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && first.Quantity == 18,
            "The OneTime display binding must not write back normal text edits.");

        Require(Show(next).Text == "7", "The distant row must begin with its own value.");
        column.OnPastingCellClipboardContent(next, "31");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "WPF must commit the fallback clipboard write.");
        HeadlessWindow.Pump();
        Require(next.Quantity == 31 && first.Quantity == 18,
            "Paste must clone the OneTime binding as TwoWay and update only the destination row.");
        Require(column.OnCopyingCellClipboardContent(next) is 31, "The clipboard must read back the pasted value.");
        Console.WriteLine($"{variant}: OneTime clipboard fallback kept the display snapshot and wrote the pasted value to the destination row.");

        TextBlock Show(SupplierCheckoutRow row)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            return (TextBlock)column.GetCellContent(row);
        }
    }

    private static void ExerciseOneTimeComboClipboard(DataGrid grid, string variant, bool compiled)
    {
        var column = (DataGridComboBoxColumn)grid.Columns[9];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var first = new SupplierCheckoutRow { SupplierId = 1 };
        var next = new SupplierCheckoutRow { SupplierId = 2 };
        grid.ItemsSource = new[] { first, next };
        using var host = new HeadlessWindow(grid, 340, 210);
        Require(!column.IsReadOnly && ReferenceEquals(column.ClipboardContentBinding, column.SelectedValueBinding) &&
            column.SelectedValueBinding is Binding { Mode: BindingMode.OneTime } binding &&
            binding.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The OneTime selected value must be the native clipboard fallback.");
        Require(column.GetCellContent(next) is ComboBox { SelectedValue: 2 },
            "OneTime must sample the initial supplier selection.");
        column.OnPastingCellClipboardContent(next, 1);
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The selected-value clipboard row must commit.");
        HeadlessWindow.Pump();
        Require(first.SupplierId == 1 && next.SupplierId == 1 && column.OnCopyingCellClipboardContent(next) is 1,
            "The paste clone must write the selected value to the chosen row.");
        Console.WriteLine($"{variant}: OneTime ComboBox clipboard fallback wrote and copied the supplier ID.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}