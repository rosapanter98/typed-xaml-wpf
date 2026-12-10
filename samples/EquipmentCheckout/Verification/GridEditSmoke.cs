using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public partial class StockGridProbes : DataGrid
{
    public StockGridProbes() => InitializeComponent();
}

public partial class CompiledGridProbes : DataGrid
{
    public CompiledGridProbes() => InitializeComponent();
}

public sealed class EditableGridRow : ObservableObject, IEditableObject, INotifyDataErrorInfo
{
    private int quantity;
    private int? originalQuantity;
    private string capturedReceipt = "";

    public string ReceiptCapture
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                SetProperty(ref capturedReceipt, value, nameof(CapturedReceipt));
        }
    }

    internal string CapturedReceipt => capturedReceipt;
    private EditableGridRow? warehouseStock;
    private ReportedError? reportedError;

    private sealed record ReportedError(string PropertyName, string Message);

    public bool HasErrors => Volatile.Read(ref reportedError) is not null;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public System.Collections.IEnumerable GetErrors(string? propertyName)
        => Volatile.Read(ref reportedError) is { } error && error.PropertyName == propertyName
            ? new[] { error.Message } : Array.Empty<string>();

    internal void SetError(string propertyName, string? message)
    {
        Volatile.Write(ref reportedError, message is null ? null : new ReportedError(propertyName, message));
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
    }

    public EditableGridRow? WarehouseStock
    {
        get => warehouseStock;
        set => SetProperty(ref warehouseStock, value);
    }

    public int Quantity
    {
        get => quantity;
        set
        {
            if (value is < 1 or > 99)
                throw new ArgumentOutOfRangeException(nameof(value));
            SetProperty(ref quantity, value);
        }
    }

    public string Equipment { get; init; } = string.Empty;

    public void BeginEdit() => originalQuantity ??= Quantity;
    public void EndEdit() => originalQuantity = null;
    public void CancelEdit()
    {
        if (originalQuantity is { } original)
            Quantity = original;
        originalQuantity = null;
    }
}

public sealed class GridSummaryValidation : ValidationRule
{
    public override ValidationResult Validate(object value, CultureInfo cultureInfo)
        => CheckoutSummaryConverter.TryReadQuantity(value, cultureInfo, out var quantity) && quantity is >= 1 and <= 99
            ? ValidationResult.ValidResult
            : new ValidationResult(false, "Enter a quantity from 1 to 99 followed by a colon.");
}

internal static class GridEditSmoke
{
    internal static async Task RunAsync(bool stockOnly = false)
    {
        var failures = new List<string>();
        bool? stockDeliveredRetiredError = null;
        foreach (bool useStock in stockOnly ? new[] { true } : new[] { true, false })
        {
            string variant = useStock ? "stock" : "compiled";
            try
            {
                DataGrid grid = useStock ? new StockGridProbes() : new CompiledGridProbes();
                var rows = Enumerable.Range(1, 80).Select(n => new EditableGridRow { Quantity = n, Equipment = $"Tool {n}" }).ToArray();
                grid.ItemsSource = rows;
                using var host = new HeadlessWindow(grid, 450, 330);

                var editor = Begin(grid, rows[0]);
                AppSmoke.SetText(editor, "41");
                Require(rows[0].Quantity == 41, "A valid edit updates the row.");
                Require(grid.CancelEdit(DataGridEditingUnit.Row), "The row edit cancels.");
                HeadlessWindow.Pump();
                Require(rows[0].Quantity == 1, "IEditableObject rollback restores the original value.");

                editor = Begin(grid, rows[72]);
                AppSmoke.SetText(editor, "invalid");
                Require(Validation.GetHasError(editor), "A bad quantity marks the real cell editor invalid.");
                Require(!grid.CommitEdit(DataGridEditingUnit.Row, true), "An invalid cell blocks commit.");
                Require(rows[72].Quantity == 73 && rows[0].Quantity == 1, "The invalid edit leaves both rows unchanged.");
                AppSmoke.SetText(editor, "84");
                Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "An edited cell commits when valid.");
                HeadlessWindow.Pump();
                Require(rows[72].Quantity == 84 && rows[0].Quantity == 1, "The committed edit stays on its own row.");

                editor = Begin(grid, rows[0]);
                Require(editor.Text == "1", "Reused editors read the newly selected row.");
                AppSmoke.SetText(editor, "22");
                Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The original row can be edited after recycling.");
                Require(rows[0].Quantity == 22 && rows[72].Quantity == 84, "A reused editor never writes the old row.");
                editor = Begin(grid, rows[72], columnIndex: 1);
                editor.SetCurrentValue(TextBox.TextProperty, "67");
                Require(rows[72].Quantity == 84, "The delayed edit is still buffered before row commit.");
                Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The grid commits while a write is buffered.");
                HeadlessWindow.Pump();
                Require(rows[72].Quantity == 67, "Row commit flushes the final delayed edit.");

                editor = Begin(grid, rows[72], columnIndex: 1);
                editor.SetCurrentValue(TextBox.TextProperty, "69");
                Require(grid.CancelEdit(DataGridEditingUnit.Row), "The grid cancels while a write is buffered.");
                await Task.Delay(350);
                HeadlessWindow.Pump();
                Require(rows[72].Quantity == 67, "The canceled delayed edit cannot write after the timer fires.");
                var sortColumn = grid.Columns[2];
                Require(sortColumn.CanUserSort && sortColumn.SortMemberPath == nameof(EditableGridRow.Quantity),
                    "The bound column exposes its real CLR member to WPF sorting.");
                foreach (var direction in new[] { ListSortDirection.Ascending, ListSortDirection.Descending })
                {
                    grid.Items.SortDescriptions.Clear();
                    grid.Items.SortDescriptions.Add(new SortDescription(sortColumn.SortMemberPath, direction));
                    HeadlessWindow.Pump();
                    var visibleOrder = grid.Items.Cast<EditableGridRow>().Select(row => row.Quantity);
                    var expectedOrder = direction == ListSortDirection.Ascending ?
                        rows.Select(row => row.Quantity).Order() : rows.Select(row => row.Quantity).OrderDescending();
                    Require(visibleOrder.SequenceEqual(expectedOrder), $"The WPF collection view sorts the column {direction}.");
                }
                Console.WriteLine($"{variant}: DataGrid validation, delayed commit/cancel, and compiled-column sort path passed.");
                grid.Items.SortDescriptions.Clear();
                await ExerciseMultiBindingAsync(grid, rows, columnIndex: 3, compiled: !useStock);
                Console.WriteLine($"{variant}: recycled DataGrid containers, mixed-child MultiBinding validation, commit, and delayed cancel passed.");
                ExerciseDirectColumn(grid, rows, compiled: !useStock);
                Console.WriteLine($"{variant}: direct DataGridTextColumn binding collections followed their rows and routed read-only validation to the grid.");
                rows[0].Quantity = 22;
                rows[72].Quantity = 67;
                await ExerciseMultiBindingAsync(grid, rows, columnIndex: 6, compiled: !useStock);
                Console.WriteLine($"{variant}: direct editable DataGridTextColumn MultiBinding passed selective background validation, delayed commit, recycling, and rollback.");
                var nativeColumn = (DataGridTextColumn)grid.Columns[6];
                var deliveredRetiredError = await ExerciseQueuedValidationAsync(nativeColumn.Binding);
                if (useStock)
                    stockDeliveredRetiredError = deliveredRetiredError;
                else
                    Require(stockDeliveredRetiredError == deliveredRetiredError,
                        "Stock and compiled bindings must agree on the queued error after a live source replacement.");
                Console.WriteLine($"{variant}: queued retired validation visible={deliveredRetiredError}; current error reported and cleared.");
                await ExercisePriorityColumnEditAsync(grid, rows, compiled: !useStock);
                ExerciseSourceOnlyColumn(grid, rows, compiled: !useStock);
                ExerciseDirectSourceOnlyColumn(grid, rows, compiled: !useStock);
                Console.WriteLine($"{variant}: native source-only columns preserved display values and captured into the current row.");
                Console.WriteLine($"{variant}: editable DataGridTextColumn PriorityBinding matched native data-error handling and passed source promotion, delayed commit, cancellation, and recycling.");
                await GridTemplateLifetimeSmoke.RunAsync(compiled: !useStock);
            }
            catch (Exception error)
            {
                failures.Add($"{variant}: {error.GetBaseException().Message}");
            }
        }

        if (failures.Count != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static async Task ExerciseMultiBindingAsync(DataGrid grid, EditableGridRow[] rows, int columnIndex, bool compiled)
    {
        var column = grid.Columns[columnIndex];
        var owners = new Dictionary<DataGridRow, EditableGridRow>();
        var reusedContainer = false;
        foreach (var row in rows.Where((_, index) => index % 9 == 0))
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            var container = grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow
                ?? throw new InvalidOperationException("The summary row was not realized.");
            reusedContainer |= owners.TryGetValue(container, out var previous) && !ReferenceEquals(previous, row);
            owners[container] = row;
            var display = FindVisual<TextBlock>(column.GetCellContent(row))
                ?? throw new InvalidOperationException("The summary display template did not produce a TextBlock.");
            CheckBinding(display, TextBlock.TextProperty, row);
            Require(display.Text == $"{row.Quantity}: {row.Equipment}", "The recycled display must read the current row.");
        }
        Require(reusedContainer, "The probe must observe a DataGridRow being reused for another item.");

        var first = rows[0];
        var next = rows[72];
        var firstEditor = Begin(grid, first, columnIndex);
        CheckBinding(firstEditor, TextBox.TextProperty, first);
        Require(firstEditor.Text == "22: Tool 1", "The first summary must show its own row.");
        if (column is DataGridTextColumn)
        {
            await Task.Run(() => first.SetError(nameof(EditableGridRow.Quantity), "First row quantity rejected"));
            await WaitForErrorAsync(firstEditor, "First row quantity rejected");
            await Task.Run(() => first.SetError(nameof(EditableGridRow.Quantity), null));
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(firstEditor), "The first editor must clear its own background error.");
        }
        firstEditor.SetCurrentValue(TextBox.TextProperty, "43: ignored");
        Require(first.Quantity == 22, "The first pending summary edit must still be delayed.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "A pending summary edit must cancel.");

        var nextEditor = Begin(grid, next, columnIndex);
        CheckBinding(nextEditor, TextBox.TextProperty, next);
        Require(nextEditor.Text == "67: Tool 73", "The next editor must show its own row.");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(first.Quantity == 22 && next.Quantity == 67 && nextEditor.Text == "67: Tool 73",
            "The canceled timer must not write to either row after the next editor opens.");

        if (column is DataGridTextColumn)
        {
            Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null,
                "The previous row must be unrealized before raising its background error.");
            await Task.Run(() => first.SetError(nameof(EditableGridRow.Quantity), "Retired row quantity error"));
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(nextEditor), "An unrealized row cannot revalidate the new editor.");
            await Task.Run(() => first.SetError(nameof(EditableGridRow.Quantity), null));

            await Task.Run(() => next.SetError(nameof(EditableGridRow.Equipment), "Equipment message"));
            HeadlessWindow.Pump();
            Require(next.HasErrors && !Validation.GetHasError(nextEditor),
                "The Equipment child opts out while the combined editor remains attached.");
            await Task.Run(() => next.SetError(nameof(EditableGridRow.Equipment), null));

            await Task.Run(() => next.SetError(nameof(EditableGridRow.Quantity), "Current row quantity rejected"));
            await WaitForErrorAsync(nextEditor, "Current row quantity rejected");
            await Task.Run(() => next.SetError(nameof(EditableGridRow.Quantity), null));
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(nextEditor), "The current row clears its own error after recycling.");
        }
        nextEditor.SetCurrentValue(TextBox.TextProperty, "invalid");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && Validation.GetHasError(nextEditor),
            "The MultiBinding validation rule must block an invalid row commit.");
        Require(first.Quantity == 22 && next.Quantity == 67, "Rejected input must leave both quantities unchanged.");
        nextEditor.SetCurrentValue(TextBox.TextProperty, "81: ignored");
        Require(next.Quantity == 67, "A valid pending edit must still be delayed before commit.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "A valid MultiBinding edit must commit before the timer fires.");
        HeadlessWindow.Pump();
        Require(first.Quantity == 22 && next.Quantity == 81 && next.Equipment == "Tool 73",
            "Commit must update only the writable child of the current row.");

        var returnedEditor = Begin(grid, first, columnIndex);
        CheckBinding(returnedEditor, TextBox.TextProperty, first);
        next.Quantity = 68;
        HeadlessWindow.Pump();
        Require(returnedEditor.Text == "22: Tool 1", "The retired row must not refresh the current editor.");
        returnedEditor.SetCurrentValue(TextBox.TextProperty, "32: ignored");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(first.Quantity == 32 && next.Quantity == 68, "The fired timer must update only the current row.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "A summary edit can cancel after the timer updates the source.");
        HeadlessWindow.Pump();
        Require(first.Quantity == 22 && next.Quantity == 68, "Row rollback must restore only the current row.");

        void CheckBinding(DependencyObject target, DependencyProperty property, EditableGridRow row)
        {
            var multi = BindingOperations.GetMultiBindingExpression(target, property)
                ?? throw new InvalidOperationException("The summary target has no MultiBinding.");
            if (column is DataGridTextColumn directColumn)
                Require(ReferenceEquals(multi.ParentMultiBinding, directColumn.Binding),
                    "The display and editor must use the column's own MultiBinding.");
            var children = multi.BindingExpressions.Cast<BindingExpression>().ToArray();
            Require(target is not TextBox || children[0].ParentBinding.Mode == BindingMode.Default,
                "The summary editor must preserve the authored child mode.");
            Require(children.Length == 2 && children.All(child => ReferenceEquals(child.DataItem, row)) &&
                children[0].ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                children[1].ResolvedSourcePropertyName == nameof(EditableGridRow.Equipment),
                "Both children must resolve against the current row with the expected paths.");
            if (column is DataGridTextColumn)
                Require(multi.ParentMultiBinding.ValidatesOnNotifyDataErrors && !children[1].ParentBinding.ValidatesOnNotifyDataErrors &&
                        children[1].ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                    "The direct MultiBinding preserves the parent's validation and the read child's opt-out.");
        }
    }

    private static void ExerciseDirectColumn(DataGrid grid, EditableGridRow[] rows, bool compiled)
    {
        var column = (DataGridTextColumn)grid.Columns[4];
        Require(column.IsReadOnly && column.CanUserSort && column.SortMemberPath == nameof(EditableGridRow.Equipment),
            "The native column must retain its explicit Equipment sort path.");
        var parent = column.Binding as MultiBinding
            ?? throw new InvalidOperationException("The native column must own a MultiBinding.");
        var first = rows[0];
        var second = rows[72];
        var firstCell = Show(first);
        Require(firstCell.Text == "22: Tool 1", "The bound column must read the first row.");
        TestRoutedReadValidation(first, firstCell);
        first.Quantity = 45;
        HeadlessWindow.Pump();
        Require(firstCell.Text == "45: Tool 1", "The compiled child must refresh its current cell on a model edit.");

        var secondCell = Show(second);
        first.Quantity = 48;
        HeadlessWindow.Pump();
        Require(secondCell.Text == "68: Tool 73", "The retired cell owner must not refresh the current row.");

        grid.Items.SortDescriptions.Clear();
        grid.Items.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
        HeadlessWindow.Pump();
        var expected = rows.OrderBy(row => row.Equipment, StringComparer.CurrentCulture);
        Require(grid.Items.Cast<EditableGridRow>().SequenceEqual(expected),
            "WPF must sort the aggregate column by its authored CLR member.");
        Require(Show(first).Text == "48: Tool 1", "Sorting and rematerializing a cell must keep its row binding.");
        grid.Items.SortDescriptions.Clear();

        var priorityColumn = (DataGridTextColumn)grid.Columns[5];
        Require(string.IsNullOrEmpty(priorityColumn.SortMemberPath), "A binding collection must not pick a sort path.");
        grid.ScrollIntoView(second, priorityColumn);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        var priorityCell = FindVisual<TextBlock>(priorityColumn.GetCellContent(second))
            ?? throw new InvalidOperationException("The priority column did not generate a TextBlock.");
        var priority = BindingOperations.GetPriorityBindingExpression(priorityCell, TextBlock.TextProperty)
            ?? throw new InvalidOperationException("The direct cell must receive the native PriorityBinding.");
        var active = priority.ActiveBindingExpression as BindingExpression
            ?? throw new InvalidOperationException("The primary priority child must be active.");
        Require(ReferenceEquals(priority.ParentPriorityBinding, priorityColumn.Binding) &&
                ReferenceEquals(priority.BindingExpressions[0], active) && ReferenceEquals(active.DataItem, second) &&
                active.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) && priorityCell.Text == "Tool 73",
            "The priority column must read its own current row through the first child.");

        void TestRoutedReadValidation(EditableGridRow row, TextBlock cell)
        {
            const string message = "Warehouse quantity needs review";
            var expression = BindingOperations.GetMultiBindingExpression(cell, TextBlock.TextProperty)!;
            var quantity = (BindingExpression)expression.BindingExpressions[0];
            Require(column.IsReadOnly && parent.ValidatesOnNotifyDataErrors && !parent.NotifyOnValidationError &&
                    quantity.ParentBinding.Mode == BindingMode.OneWay && quantity.ParentBinding.NotifyOnValidationError,
                "The OneWay child must enable routed validation on the read-only column.");

            var events = new List<ValidationErrorEventArgs>();
            EventHandler<ValidationErrorEventArgs> handler = (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, cell))
                    events.Add(args);
            };
            Validation.AddErrorHandler(grid, handler);
            try
            {
                row.SetError(nameof(EditableGridRow.Quantity), message);
                HeadlessWindow.Pump();
                Require(Validation.GetHasError(cell), "The read-only cell must show the source error.");
                row.SetError(nameof(EditableGridRow.Quantity), null);
                HeadlessWindow.Pump();
                Require(!Validation.GetHasError(cell) &&
                        events.Select(args => args.Action).SequenceEqual(
                            new[] { ValidationErrorEventAction.Added, ValidationErrorEventAction.Removed }) &&
                        events.All(args => ReferenceEquals(args.Error.BindingInError, quantity) &&
                            Equals(args.Error.ErrorContent, message)),
                    "The grid must receive the read child's added and removed validation events.");

                row.SetError(nameof(EditableGridRow.Equipment), "Equipment needs review");
                HeadlessWindow.Pump();
                Require(Validation.GetHasError(cell) && events.Count == 2,
                    "The sibling without the flag reports validation state without routing an event.");
                row.SetError(nameof(EditableGridRow.Equipment), null);
                HeadlessWindow.Pump();
                Require(!Validation.GetHasError(cell) && events.Count == 2,
                    "Clearing the sibling's error leaves the routed event count unchanged.");
            }
            finally
            {
                Validation.RemoveErrorHandler(grid, handler);
            }
        }

        TextBlock Show(EditableGridRow row)
        {
            grid.ScrollIntoView(row, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            var cell = FindVisual<TextBlock>(column.GetCellContent(row))
                ?? throw new InvalidOperationException("The direct bound column did not generate a TextBlock.");
            var binding = BindingOperations.GetMultiBindingExpression(cell, TextBlock.TextProperty)
                ?? throw new InvalidOperationException("The direct cell must receive the native MultiBinding.");
            var children = binding.BindingExpressions.Cast<BindingExpression>().ToArray();
            Require(ReferenceEquals(binding.ParentMultiBinding, parent) && children.Length == 2 &&
                    children.All(child => ReferenceEquals(child.DataItem, row)) &&
                    children[0].ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                    children[1].ParentBinding.Path.Path == nameof(EditableGridRow.Equipment),
                "The native column must supply its current row to both children and preserve their path kinds.");
            return cell;
        }
    }

    private static async Task ExercisePriorityColumnEditAsync(DataGrid grid, EditableGridRow[] rows, bool compiled)
    {
        const int columnIndex = 7;
        var column = (DataGridTextColumn)grid.Columns[columnIndex];
        Require(column.Binding is PriorityBinding && !column.IsReadOnly,
            "The native column owns an editable PriorityBinding.");
        var first = rows[0];
        var next = rows[72];
        int depotQuantity = first.Quantity;
        int nextQuantity = next.Quantity;
        var editor = Begin(grid, first, columnIndex);
        var priority = CheckBinding(editor, first, activeIndex: 1);
        var fallback = (BindingExpression)priority.BindingExpressions[1];
        editor.SetCurrentValue(TextBox.TextProperty, "27");
        Require(fallback.IsDirty && first.Quantity == depotQuantity, "The first depot edit is queued.");

        var warehouse = new EditableGridRow { Quantity = 29 };
        first.WarehouseStock = warehouse;
        HeadlessWindow.Pump();
        CheckBinding(editor, first, activeIndex: 0);
        Require(editor.Text == "29", "The preferred quantity replaces the pending depot value.");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(first.Quantity == depotQuantity && warehouse.Quantity == 29,
            "The queued edit must leave both sources unchanged after promotion.");

        var direct = new TextBox();
        BindingOperations.SetBinding(direct, TextBox.TextProperty, new Binding(nameof(EditableGridRow.Quantity))
        {
            Mode = BindingMode.OneWay,
            Source = warehouse
        });
        using (var directHost = new HeadlessWindow(direct, 220, 45))
        {
            await Task.Run(() => warehouse.SetError(nameof(EditableGridRow.Quantity), "Warehouse quantity rejected"));
            await WaitForErrorAsync(direct, "Warehouse quantity rejected");
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(editor) && !priority.HasValidationError,
                "Native PriorityBinding suppresses data-error notifications even when the same source reports them through a direct binding.");
            await Task.Run(() => warehouse.SetError(nameof(EditableGridRow.Quantity), null));
        }

        editor.SetCurrentValue(TextBox.TextProperty, "30");
        Require(warehouse.Quantity == 29, "The preferred edit is delayed.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The preferred edit can commit immediately.");
        HeadlessWindow.Pump();
        Require(warehouse.Quantity == 30 && first.Quantity == depotQuantity,
            "Commit writes only to the preferred quantity.");

        first.WarehouseStock = null;
        editor = Begin(grid, first, columnIndex);
        priority = CheckBinding(editor, first, activeIndex: 1);
        editor.SetCurrentValue(TextBox.TextProperty, "31");
        Require(priority.ActiveBindingExpression!.IsDirty && first.Quantity == depotQuantity,
            "The depot has a pending edit before row cancellation.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The pending depot edit can cancel.");

        editor = Begin(grid, next, columnIndex);
        priority = CheckBinding(editor, next, activeIndex: 1);
        Require(VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null,
            "The first row must be unrealized while the next editor is active.");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(first.Quantity == depotQuantity && next.Quantity == nextQuantity && warehouse.Quantity == 30,
            "The canceled timer leaves both rows and the detached source unchanged.");

        editor.SetCurrentValue(TextBox.TextProperty, "100");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(priority.HasValidationError && Validation.GetHasError(editor),
            "When the timer writes, a rejected quantity must mark the active binding and cell.");
        Require(Validation.GetErrors(editor).Any(error => error.RuleInError is ExceptionValidationRule),
            "The visible validation error must come from the setter exception.");
        Require(next.Quantity == nextQuantity && first.Quantity == depotQuantity && warehouse.Quantity == 30,
            "Rejected input left both rows and the detached source unchanged.");

        editor.SetCurrentValue(TextBox.TextProperty, "76");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The next row can commit.");
        HeadlessWindow.Pump();
        Require(next.Quantity == 76 && first.Quantity == depotQuantity && warehouse.Quantity == 30,
            "The new editor writes only to its own depot quantity.");

        PriorityBindingExpression CheckBinding(TextBox target, EditableGridRow row, int activeIndex)
        {
            var expression = BindingOperations.GetPriorityBindingExpression(target, TextBox.TextProperty)
                ?? throw new InvalidOperationException("The editor has no native PriorityBinding.");
            var children = expression.BindingExpressions.Cast<BindingExpression>().ToArray();
            Require(ReferenceEquals(expression.ParentPriorityBinding, column.Binding) &&
                    ReferenceEquals(children[activeIndex], expression.ActiveBindingExpression) &&
                    ReferenceEquals(children[activeIndex].DataItem, row) &&
                    children.All(child => child.ParentBinding.ValidatesOnExceptions && child.ParentBinding.Delay == 250 &&
                        child.ParentBinding.Mode == BindingMode.Default) &&
                    children[0].ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                    children[1].ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The column must select the expected child and bind it to the current row.");
            return expression;
        }
    }

    private static async Task<bool> ExerciseQueuedValidationAsync(BindingBase binding)
    {
        const string retiredError = "Queued error from the retired draft";
        const string currentError = "Error from the current draft";
        var retired = new EditableGridRow { Quantity = 18, Equipment = "Old tool" };
        var current = new EditableGridRow { Quantity = 25, Equipment = "New tool" };
        var editor = new TextBox { DataContext = retired };
        BindingOperations.SetBinding(editor, TextBox.TextProperty, binding);
        using var window = new HeadlessWindow(editor, 240, 45);
        var expression = BindingOperations.GetMultiBindingExpression(editor, TextBox.TextProperty)
            ?? throw new InvalidOperationException("The live editor must have a native MultiBinding.");
        var child = (BindingExpression)expression.BindingExpressions[0];
        Require(ReferenceEquals(child.DataItem, retired) && editor.Text == "18: Old tool",
            "The old quantity must be active before the background callback is queued.");

        var errorDescriptor = DependencyPropertyDescriptor.FromProperty(Validation.HasErrorProperty, typeof(TextBox))!;
        var deliveredRetiredError = false;
        EventHandler track = (_, _) => deliveredRetiredError |= Validation.GetErrors(editor)
            .Any(error => Equals(error.ErrorContent, retiredError));
        errorDescriptor.AddValueChanged(editor, track);
        try
        {
            // Keep the dispatcher inside this callback until the worker has queued its event.
            // Change the source before the dispatcher can process the resulting validation work.
            Task.Run(() => retired.SetError(nameof(EditableGridRow.Quantity), retiredError))
                .WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            Require(retired.HasErrors && !Validation.GetHasError(editor),
                "The worker must have published the old error while the dispatcher is still occupied.");
            editor.DataContext = current;
            Require(ReferenceEquals(expression, BindingOperations.GetMultiBindingExpression(editor, TextBox.TextProperty)) &&
                    ReferenceEquals(child.DataItem, current) && editor.Text == "25: New tool",
                "The same binding expression must switch to the new draft before the callback runs.");

            HeadlessWindow.Pump();
            deliveredRetiredError |= Validation.GetErrors(editor).Any(error => Equals(error.ErrorContent, retiredError));
            await Task.Run(() => current.SetError(nameof(EditableGridRow.Quantity), currentError));
            await WaitForErrorAsync(editor, currentError);
            await Task.Run(() => current.SetError(nameof(EditableGridRow.Quantity), null));
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(editor) && editor.Text == "25: New tool",
                "The current draft must clear validation without changing the editor's value.");
            return deliveredRetiredError;
        }
        finally
        {
            errorDescriptor.RemoveValueChanged(editor, track);
        }
    }

    private static async Task WaitForErrorAsync(TextBox target, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!Validation.GetErrors(target).Any(error => Equals(error.ErrorContent, expected)))
            await Task.Delay(20, timeout.Token);
    }

    private static void ExerciseSourceOnlyColumn(DataGrid grid, EditableGridRow[] rows, bool compiled)
    {
        const int index = 8;
        var column = (DataGridTextColumn)grid.Columns[index];
        var first = rows[0];
        var next = rows[72];
        var firstValue = first.Quantity;
        var nextValue = next.Quantity;
        grid.ScrollIntoView(first, column);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        var firstDisplay = FindVisual<TextBlock>(column.GetCellContent(first))
            ?? throw new InvalidOperationException("The capture column must use a native display cell.");
        CheckBinding(firstDisplay, TextBlock.TextProperty, first);
        Require(firstDisplay.Text == first.Equipment && first.Quantity == firstValue,
            "Realizing the display must show the equipment label and leave the capture source intact.");

        var firstEditor = Begin(grid, first, index);
        var firstBinding = CheckBinding(firstEditor, TextBox.TextProperty, first);
        firstEditor.SetCurrentValue(TextBox.TextProperty, "52");
        Require(firstBinding.IsDirty && first.Quantity == firstValue, "Input must wait for an explicit save.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The first receipt capture can cancel.");
        HeadlessWindow.Pump();
        Require(first.Quantity == firstValue, "The canceled input must not write to its source.");

        var nextEditor = Begin(grid, next, index);
        var nextBinding = CheckBinding(nextEditor, TextBox.TextProperty, next);
        Require(VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling &&
                grid.ItemContainerGenerator.ContainerFromItem(first) is null && nextEditor.Text == next.Equipment,
            "The next editor must bind to its own row after the first row is unrealized.");
        nextEditor.SetCurrentValue(TextBox.TextProperty, "53");
        Require(nextBinding.IsDirty && next.Quantity == nextValue, "The next value must stay pending before row commit.");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The next receipt capture can commit.");
        HeadlessWindow.Pump();
        Require(next.Quantity == 53 && first.Quantity == firstValue && next.Equipment == "Tool 73",
            "The committed capture must update only the active row's quantity.");
        var nextDisplay = FindVisual<TextBlock>(column.GetCellContent(next))
            ?? throw new InvalidOperationException("The committed capture must return to the display cell.");
        CheckBinding(nextDisplay, TextBlock.TextProperty, next);
        Require(nextDisplay.Text == next.Equipment && next.Quantity == 53,
            "Rebuilding the display must preserve the captured value.");

        MultiBindingExpression CheckBinding(DependencyObject target, DependencyProperty property, EditableGridRow row)
        {
            var binding = BindingOperations.GetMultiBindingExpression(target, property)!;
            var capture = (BindingExpression)binding.BindingExpressions[1];
            Require(ReferenceEquals(binding.ParentMultiBinding, column.Binding) &&
                    ReferenceEquals(capture.DataItem, row) && capture.ParentBinding.Mode == BindingMode.OneWayToSource &&
                    capture.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native column must preserve the source-only child and resolve the active row.");
            return binding;
        }
    }

    private static void ExerciseDirectSourceOnlyColumn(DataGrid grid, EditableGridRow[] rows, bool compiled)
    {
        const int index = 9;
        var column = (DataGridTextColumn)grid.Columns[index];
        Require(!column.IsReadOnly && !column.CanUserSort && column.SortMemberPath == nameof(EditableGridRow.Equipment),
            "A receipt capture stays editable and preserves the authored sort setting.");
        var first = rows[0];
        var next = rows[72];
        grid.ScrollIntoView(first, column);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        var display = FindVisual<TextBlock>(column.GetCellContent(first))!;
        Require(display.Text == "" && first.CapturedReceipt == "", "The blank display does not submit a receipt.");

        var editor = Begin(grid, first, index);
        CheckBinding(editor, first);
        editor.SetCurrentValue(TextBox.TextProperty, "uncommitted receipt");
        Require(first.CapturedReceipt == "", "A new receipt stays pending until commit.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "Receipt capture can cancel.");

        editor = Begin(grid, next, index);
        CheckBinding(editor, next);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null && first.CapturedReceipt == "" &&
                next.CapturedReceipt == "", "The recycled editor does not submit the canceled receipt.");
        editor.SetCurrentValue(TextBox.TextProperty, "checkout receipt 73");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "Receipt capture can commit.");
        HeadlessWindow.Pump();
        Require(next.CapturedReceipt == "checkout receipt 73" && first.CapturedReceipt == "",
            "The setter-only path must capture exactly the active row's receipt.");
        var nextDisplay = FindVisual<TextBlock>(column.GetCellContent(next))!;
        Require(nextDisplay.Text == "" && next.CapturedReceipt == "checkout receipt 73",
            "Recreating the blank display leaves the saved receipt intact.");

        Require(column.OnCopyingCellClipboardContent(first) is null && column.OnCopyingCellClipboardContent(next) is null &&
                next.CapturedReceipt == "checkout receipt 73" && first.CapturedReceipt == "",
            "Copy through the source-only fallback leaves both receipts intact and returns no value.");
        column.OnPastingCellClipboardContent(first, "clipboard receipt 1");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The source-only fallback paste can commit.");
        HeadlessWindow.Pump();
        Require(first.CapturedReceipt == "clipboard receipt 1" && next.CapturedReceipt == "checkout receipt 73",
            "The fallback paste changes only the target row.");

        var separate = (DataGridTextColumn)grid.Columns[8];
        var clipboard = (Binding)separate.ClipboardContentBinding;
        Require(!ReferenceEquals(clipboard, separate.Binding) && clipboard.Mode == BindingMode.OneWayToSource &&
                clipboard.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The summary column must use a separate native source-only clipboard binding.");
        var firstQuantity = first.Quantity;
        var nextQuantity = next.Quantity;
        Require(separate.OnCopyingCellClipboardContent(first) is null &&
                separate.OnCopyingCellClipboardContent(next) is null && first.CapturedReceipt == "clipboard receipt 1",
            "The independent clipboard binding preserves receipt values during copy.");
        separate.OnPastingCellClipboardContent(next, "separate receipt 73");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The independent clipboard paste can commit.");
        HeadlessWindow.Pump();
        Require(next.CapturedReceipt == "separate receipt 73" && first.CapturedReceipt == "clipboard receipt 1" &&
                next.Quantity == nextQuantity && first.Quantity == firstQuantity,
            "The independent clipboard binding captures only the selected receipt, leaving both summary quantities intact.");
        Console.WriteLine($"{(compiled ? "compiled" : "stock")}: source-only fallback and explicit clipboard callbacks passed.");

        void CheckBinding(TextBox target, EditableGridRow row)
        {
            var expression = target.GetBindingExpression(TextBox.TextProperty)!;
            Require(ReferenceEquals(expression.ParentBinding, column.Binding) && ReferenceEquals(expression.DataItem, row) &&
                    expression.ParentBinding.Mode == BindingMode.OneWayToSource &&
                    expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The editor must use the native source-only column binding for its own row.");
        }
    }

    private static TextBox Begin(DataGrid grid, EditableGridRow row, int columnIndex = 0)
    {
        var column = grid.Columns[columnIndex];
        grid.ScrollIntoView(row, column);
        HeadlessWindow.Pump();
        grid.CurrentCell = new DataGridCellInfo(row, column);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        Require(grid.BeginEdit(), "The current DataGrid cell entered edit mode.");
        HeadlessWindow.Pump();
        return FindVisual<TextBox>(column.GetCellContent(row)) ?? throw new InvalidOperationException("The cell editing template did not produce a TextBox.");
    }

    private static T? FindVisual<T>(DependencyObject? node) where T : DependencyObject
    {
        if (node is null)
            return null;
        if (node is T match)
            return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (FindVisual<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
