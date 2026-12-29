using System.Globalization;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed partial class AllocationDraft : ObservableObject, IEditableObject
{
    private (int Requested, int Available)? original;

    [ObservableProperty]
    public partial int Requested { get; set; }

    [ObservableProperty]
    public partial int Available { get; set; }

    public void BeginEdit() => original ??= (Requested, Available);
    public void EndEdit() => original = null;
    public void CancelEdit()
    {
        if (original is { } values)
        {
            Requested = values.Requested;
            Available = values.Available;
        }
        original = null;
    }
}

public sealed class AllocationRule : ValidationRule
{
    internal const string Excess = "Requested quantity exceeds the available equipment.";
    internal static bool Accepts(int requested, int available) => requested >= 0 && requested <= available;

    public override ValidationResult Validate(object value, CultureInfo cultureInfo)
    {
        if (value is not BindingGroup group)
            return new ValidationResult(false, "A checkout binding group is required.");

        var models = group.Items.OfType<AllocationDraft>().Take(2).ToArray();
        if (models is not [var model] ||
            !group.TryGetValue(model, nameof(AllocationDraft.Requested), out var requested) ||
            !group.TryGetValue(model, nameof(AllocationDraft.Available), out var available) ||
            requested is not int requestedCount || available is not int availableCount)
            return new ValidationResult(false, "Both converted quantities must be present.");

        return Accepts(requestedCount, availableCount)
            ? ValidationResult.ValidResult
            : new ValidationResult(false, Excess);
    }
}

public partial class StockAllocationProbe : UserControl
{
    public StockAllocationProbe() => InitializeComponent();
}

public partial class CompiledAllocationProbe : UserControl
{
    public CompiledAllocationProbe() => InitializeComponent();
}

public partial class StockAllocationGrid : DataGrid
{
    public StockAllocationGrid() => InitializeComponent();
}

public partial class CompiledAllocationGrid : DataGrid
{
    public CompiledAllocationGrid() => InitializeComponent();
}

internal static class CheckoutAllocationSmoke
{
    internal static void Run()
    {
#if CHECKOUT_CONTROLS_38
        CheckoutAllocationPaste.Run(new StockAllocationGrid());
        CheckoutAllocationPaste.Run(new CompiledAllocationGrid());
#endif
        var stockRow = ExerciseGrid(new StockAllocationGrid(), "stock", compiled: false);
        var compiledRow = ExerciseGrid(new CompiledAllocationGrid(), "compiled", compiled: true);
        Require(stockRow == compiledRow, "Stock and compiled row proposals must transfer to the display identically.");
        ExerciseNewRow(new StockAllocationGrid(), "stock", compiled: false);
        ExerciseNewRow(new CompiledAllocationGrid(), "compiled", compiled: true);
        Exercise(new StockAllocationProbe(), "stock", compiled: false);
        NestedAllocationSmoke.Run();
        Exercise(new CompiledAllocationProbe(), "compiled", compiled: true);
        var stockMove = ExerciseMove(new StockAllocationProbe(), new StockAllocationProbe(), "stock", compiled: false);
        var compiledMove = ExerciseMove(new CompiledAllocationProbe(), new CompiledAllocationProbe(), "compiled", compiled: true);
        Require(stockMove == compiledMove, "The two editors must follow stock WPF pending-value behavior across group moves.");
    }

    private static string ExerciseGrid(DataGrid grid, string variant, bool compiled)
    {
        var requested = (DataGridTextColumn)grid.Columns[0];
        var available = (DataGridTextColumn)grid.Columns[1];
        var readback = (DataGridTextColumn)grid.Columns[2];
        var rows = Enumerable.Range(0, 80).Select(_ => new AllocationDraft { Requested = 2, Available = 6 }).ToArray();
        var first = rows[0];
        var next = rows[72];
        next.Requested = 1;
        next.Available = 4;
        grid.ItemsSource = rows;
        using var window = new HeadlessWindow(grid, 340, 210);

        var firstRow = ScrollTo(first, requested);
        Require(firstRow.BindingGroup.SharesProposedValues, "The DataGrid group must retain proposals across cell edits.");
        SetCell(first, requested, "8");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The individually valid requested quantity must leave cell edit.");
        HeadlessWindow.Pump();
        var pendingDisplay = ((TextBlock)requested.GetCellContent(first)).Text;
        Require(first.Requested == 2 && first.Available == 6, "Cell commit leaves both model values buffered.");

        readback.Visibility = Visibility.Visible;
        ScrollTo(first, readback);
        var nativeReadback = (TextBlock)readback.GetCellContent(first);
        var readbackBinding = nativeReadback.GetBindingExpression(TextBlock.TextProperty);
        Require(readbackBinding is not null && ReferenceEquals(readbackBinding.DataItem, first) &&
                readbackBinding.ParentBinding.Path.PathParameters.Count == 0,
            "The late readback must use a plain WPF path for the same row.");
        Require(nativeReadback.Text == "8" && first.Requested == 2,
            "A newly attached ordinary binding must see the staged proposal before the model changes.");

        SetCell(first, available, "5");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && first.Requested == 2 && first.Available == 6,
            "The row must reject requested 8 against available 5 and keep both original values.");
        Require(firstRow.BindingGroup.ValidationErrors?.Any(error => Equals(error.ErrorContent, AllocationRule.Excess)) == true,
            "Row validation must read the converted proposal from both closed cells by property name.");

        SetCell(first, available, "10");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && first.Requested == 8 && first.Available == 10,
            "Correcting the available quantity must commit both fields and retain the first cell's detached proposal.");
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(firstRow), "A valid row commit must clear the group error.");

        SetCell(next, requested, "3");
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null &&
                VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
            "Editing the far row must cause the first allocation row to be unrealized.");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The recycled requested cell can commit.");
        SetCell(next, available, "5");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "A row cancel must discard both staged cell edits.");
        HeadlessWindow.Pump();
        Require(next.Requested == 1 && next.Available == 4 && first.Requested == 8 && first.Available == 10,
            "Cancel must leave both rows at their own committed values.");
        Require(((TextBlock)requested.GetCellContent(next)).Text == "1" &&
                ((TextBlock)available.GetCellContent(next)).Text == "4" &&
                ((TextBlock)readback.GetCellContent(next)).Text == "1",
            "The recycled row's display must return to its model values.");

        SetCell(next, requested, "4");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The recycled cell can stage another proposal.");
        var nativeEditor = EditCell(next, readback);
        Require(nativeEditor.Text == "4" && next.Requested == 1,
            "A plain WPF editor must pick up the buffered proposal before the model changes.");
        AppSmoke.SetText(nativeEditor, "3");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) && next.Requested == 1,
            "The plain editor must replace the pending value without writing the model.");
        SetCell(next, available, "7");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && next.Requested == 3 && next.Available == 7 &&
                first.Requested == 8 && first.Available == 10,
            "The recycled row must commit its new pair after transferring the proposal to a plain editor.");
        Console.WriteLine($"{variant}: allocation DataGrid row group kept buffered proposals, rejected invalid pairs, shared pending input with plain WPF bindings, and canceled and committed across recycling. Pending display='{pendingDisplay}'.");
        return pendingDisplay;

        DataGridRow ScrollTo(AllocationDraft draft, DataGridTextColumn column)
        {
            grid.ScrollIntoView(draft, column);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            return (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(draft)!;
        }

        void SetCell(AllocationDraft draft, DataGridTextColumn column, string text)
            => AppSmoke.SetText(EditCell(draft, column), text);

        TextBox EditCell(AllocationDraft draft, DataGridTextColumn column)
        {
            var row = ScrollTo(draft, column);
            var cell = new DataGridCellInfo(draft, column);
            if (!grid.CurrentCell.Equals(cell) || column.GetCellContent(draft) is not TextBox)
            {
                grid.CurrentCell = cell;
                Require(grid.BeginEdit(), "The generated allocation cell must enter edit mode.");
                HeadlessWindow.Pump();
            }
            var editor = (TextBox)column.GetCellContent(draft);
            var binding = editor.GetBindingExpression(TextBox.TextProperty);
            Require(binding is not null && ReferenceEquals(binding.DataItem, draft) &&
                    ReferenceEquals(binding.ParentBinding, column.Binding) &&
                    binding.ParentBinding.Path.PathParameters.Count == (compiled && column != readback ? 1 : 0) &&
                    row.BindingGroup.BindingExpressions.Contains(binding),
                "The generated editor must join the current row group with its correct property path.");
            return editor;
        }
    }

    private static void ExerciseNewRow(DataGrid grid, string variant, bool compiled)
    {
        var requested = (DataGridTextColumn)grid.Columns[0];
        var available = (DataGridTextColumn)grid.Columns[1];
        var original = new AllocationDraft { Requested = 2, Available = 6 };
        var rows = new ObservableCollection<AllocationDraft> { original };
        grid.ItemsSource = rows;
        grid.CanUserAddRows = true;
        var editing = (IEditableCollectionView)grid.Items;
        var initialized = 0;
        grid.InitializingNewItem += (_, e) =>
        {
            initialized++;
            ((AllocationDraft)e.NewItem).Available = 5;
        };
        using var window = new HeadlessWindow(grid, 340, 210);

        var (draft, editor) = BeginNew();
        AppSmoke.SetText(editor, "8");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The new row can buffer its requested quantity.");
        grid.CurrentCell = new DataGridCellInfo(draft, available);
        Require(grid.BeginEdit(), "The pending row can edit its available quantity.");
        HeadlessWindow.Pump();
        AppSmoke.SetText(ReadEditor(draft, available), "4");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) &&
                ReferenceEquals(editing.CurrentAddItem, draft) && draft.Requested == 0 && draft.Available == 5,
            "The invalid proposal must keep the new item pending and preserve its initialized values.");
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(draft)!;
        Require(row.BindingGroup.ValidationErrors?.Any(error => Equals(error.ErrorContent, AllocationRule.Excess)) == true,
            "The pending new row must expose the same cross-field validation error.");

        if (available.GetCellContent(draft) is not TextBox)
        {
            Require(grid.BeginEdit(), "The pending row's available quantity must be editable after rejection.");
            HeadlessWindow.Pump();
        }
        AppSmoke.SetText(ReadEditor(draft, available), "9");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && !editing.IsAddingNew &&
                rows.Count == 2 && ReferenceEquals(rows[1], draft) &&
                draft.Requested == 8 && draft.Available == 9 && initialized == 1,
            "Correcting the pending row must commit both proposals and add it exactly once.");
        HeadlessWindow.Pump();

        var (discard, discardEditor) = BeginNew();
        AppSmoke.SetText(discardEditor, "3");
        Require(grid.CancelEdit(DataGridEditingUnit.Row) && !editing.IsAddingNew, "The second pending item must cancel.");
        HeadlessWindow.Pump();
        Require(rows.Count == 2 && !rows.Contains(discard) && initialized == 2 &&
                ReferenceEquals(rows[0], original) && original.Requested == 2 && original.Available == 6 &&
                ReferenceEquals(rows[1], draft) && draft.Requested == 8 && draft.Available == 9 &&
                grid.Items.Contains(CollectionView.NewItemPlaceholder),
            "Cancel must remove only the transient item and restore the placeholder.");
        Console.WriteLine($"{variant}: allocation new row rejected an invalid pair, committed the corrected item once, and removed the canceled item.");

        (AllocationDraft Draft, TextBox Editor) BeginNew()
        {
            var placeholder = CollectionView.NewItemPlaceholder;
            Require(grid.CanUserAddRows && grid.Items.Contains(placeholder), "The editable collection must expose WPF's new row.");
            grid.ScrollIntoView(placeholder, requested);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            grid.CurrentCell = new DataGridCellInfo(placeholder, requested);
            Require(grid.BeginEdit(), "Editing the placeholder must start the native add transaction.");
            HeadlessWindow.Pump();
            var adding = editing.CurrentAddItem as AllocationDraft
                ?? throw new InvalidOperationException("WPF did not create an allocation draft.");
            var requestedEditor = ReadEditor(adding, requested);
            Require(adding.Available == 5 && requestedEditor.Text == "0", "The new editor must use the initialized draft.");
            return (adding, requestedEditor);
        }

        TextBox ReadEditor(AllocationDraft draft, DataGridTextColumn column)
        {
            var text = (TextBox)column.GetCellContent(draft);
            var expression = text.GetBindingExpression(TextBox.TextProperty);
            Require(expression is not null && ReferenceEquals(expression.DataItem, draft) &&
                    expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The generated new-row editor must bind to the actual model created from the placeholder.");
            return text;
        }
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var model = new AllocationDraft { Requested = 2, Available = 6 };
        view.DataContext = model;
        using var window = new HeadlessWindow(view, 320, 180);
        var owner = AppSmoke.Named<StackPanel>(view, "Allocation");
        var other = AppSmoke.Named<StackPanel>(view, "OtherGroup");
        var requested = AppSmoke.Named<TextBox>(view, "Requested");
        var available = AppSmoke.Named<TextBox>(view, "Available");
        var ambient = AppSmoke.Named<TextBox>(view, "Ambient");
        var independent = AppSmoke.Named<TextBox>(view, "Independent");
        var group = owner.BindingGroup;
        CheckMembership(model);

        group.BeginEdit();
        SetQuantities("8", "5");
        Require(!group.CommitEdit() && model.Requested == 2 && model.Available == 6,
            "Cross-field validation must block both writes.");
        Require(Validation.GetErrors(owner).Any(error => Equals(error.ErrorContent, AllocationRule.Excess)),
            "The owner must report the cross-field rule error.");

        SetQuantities("4", "5");
        Require(group.ValidateWithoutUpdate() && model.Requested == 2 && model.Available == 6,
            "Validating corrected proposals must leave both source values buffered.");
        Require(group.CommitEdit() && model.Requested == 4 && model.Available == 5 && !Validation.GetHasError(owner),
            "A valid commit writes both values and clears validation.");

        group.BeginEdit();
        SetQuantities("3", "10");
        Require(group.UpdateSources() && model.Requested == 3 && model.Available == 10,
            "The group must stage both new source values.");
        group.CancelEdit();
        HeadlessWindow.Pump();
        Require(model.Requested == 4 && model.Available == 5 && requested.Text == "4" && available.Text == "5",
            "Cancel restores both editors and their source values.");

        var replacement = new AllocationDraft { Requested = 1, Available = 12 };
        view.DataContext = replacement;
        CheckMembership(replacement);
        group.BeginEdit();
        SetQuantities("6", "8");
        Require(group.CommitEdit() && replacement.Requested == 6 && replacement.Available == 8 &&
            model.Requested == 4 && model.Available == 5,
            "The named group must write only to the current draft after context replacement.");
        Console.WriteLine($"{variant}: named BindingGroup validated both fields, then committed, rolled back, and followed draft replacement.");

        void CheckMembership(AllocationDraft expected)
        {
            HeadlessWindow.Pump();
            foreach (var editor in new[] { requested, available })
            {
                var binding = editor.GetBindingExpression(TextBox.TextProperty);
                Require(binding is { Status: BindingStatus.Active } && ReferenceEquals(binding.DataItem, expected) &&
                    binding.ParentBinding.BindingGroupName == "allocation, draft" &&
                    binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                    group.BindingExpressions.Contains(binding) && !other.BindingGroup.BindingExpressions.Contains(binding),
                    "Each binding must join the named group using the expected source and path.");
            }

            var implicitBinding = ambient.GetBindingExpression(TextBox.TextProperty);
            Require(implicitBinding is { Status: BindingStatus.Active } && ReferenceEquals(implicitBinding.DataItem, expected) &&
                implicitBinding.ParentBinding.BindingGroupName == string.Empty &&
                implicitBinding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                other.BindingGroup.BindingExpressions.Contains(implicitBinding) && !group.BindingExpressions.Contains(implicitBinding),
                "An empty name must join the nearest group by data context.");
            var ungrouped = independent.GetBindingExpression(TextBox.TextProperty);
            Require(ungrouped is { Status: BindingStatus.Active } && ReferenceEquals(ungrouped.DataItem, expected) &&
                ungrouped.ParentBinding.BindingGroupName is null &&
                ungrouped.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                !other.BindingGroup.BindingExpressions.Contains(ungrouped) && !group.BindingExpressions.Contains(ungrouped),
                "An explicit null must stay outside both groups.");
        }

        void SetQuantities(string requestedText, string availableText)
        {
            AppSmoke.SetText(requested, requestedText);
            AppSmoke.SetText(available, availableText);
            HeadlessWindow.Pump();
        }
    }

    private static AllocationMoveResult ExerciseMove(UserControl left, UserControl right, string variant, bool compiled)
    {
        var original = new AllocationDraft { Requested = 2, Available = 6 };
        var destination = new AllocationDraft { Requested = 3, Available = 12 };
        left.DataContext = original;
        right.DataContext = destination;
        var root = new StackPanel();
        root.Children.Add(left);
        root.Children.Add(right);
        using var window = new HeadlessWindow(root, 320, 360);

        var leftOwner = AppSmoke.Named<StackPanel>(left, "Allocation");
        var rightOwner = AppSmoke.Named<StackPanel>(right, "Allocation");
        var moved = AppSmoke.Named<TextBox>(left, "Requested");
        var parked = AppSmoke.Named<TextBox>(right, "Requested");
        var rightAvailable = AppSmoke.Named<TextBox>(right, "Available");
        rightOwner.Children.Remove(parked);
        CheckMembership(leftOwner.BindingGroup, rightOwner.BindingGroup, original);

        leftOwner.BindingGroup.BeginEdit();
        AppSmoke.SetText(moved, "9");
        Require(original.Requested == 2, "The original edit must still be pending before the move.");
        var bindingDefinition = moved.GetBindingExpression(TextBox.TextProperty)!.ParentBinding;
        Move(leftOwner, rightOwner);
        var arrival = ObserveMove();
        var oldCommit = leftOwner.BindingGroup.CommitEdit();
        Require(original.Requested == 2 && original.Available == 6 && destination.Requested == 3 && destination.Available == 12,
            "Committing the old group after the move must leave both drafts unchanged.");
        var afterOldCommit = ObserveMove();
        leftOwner.BindingGroup.CancelEdit();
        ReapplyBinding(rightOwner.BindingGroup, leftOwner.BindingGroup, destination);

        rightOwner.BindingGroup.BeginEdit();
        AppSmoke.SetText(moved, "4");
        AppSmoke.SetText(rightAvailable, "7");
        Require(rightOwner.BindingGroup.CommitEdit() && destination.Requested == 4 && destination.Available == 7 &&
            original.Requested == 2 && original.Available == 6,
            "The moved editor must commit through the destination group only.");

        rightOwner.BindingGroup.BeginEdit();
        AppSmoke.SetText(moved, "5");
        AppSmoke.SetText(rightAvailable, "8");
        Move(rightOwner, leftOwner);
        var returned = ObserveMove();
        rightOwner.BindingGroup.CancelEdit();
        ReapplyBinding(leftOwner.BindingGroup, rightOwner.BindingGroup, original);
        HeadlessWindow.Pump();
        Require(original.Requested == 2 && destination.Requested == 4 && destination.Available == 7 && rightAvailable.Text == "7",
            "Canceling the destination group after the return must leave the original draft untouched.");

        leftOwner.BindingGroup.BeginEdit();
        AppSmoke.SetText(moved, "5");
        Require(leftOwner.BindingGroup.CommitEdit() && original.Requested == 5 && destination.Requested == 4,
            "The returned editor must commit through its original group only.");
        Console.WriteLine($"{variant}: allocation editor moved between groups. Arrival {arrival}. Old commit={oldCommit}. " +
            $"After old commit {afterOldCommit}. Return {returned}. Explicit rebinding restored group membership.");
        return new AllocationMoveResult(arrival, oldCommit, afterOldCommit, returned);

        string ObserveMove()
        {
            HeadlessWindow.Pump();
            var binding = moved.GetBindingExpression(TextBox.TextProperty)
                ?? throw new InvalidOperationException("The editor lost its binding after moving.");
            Require(binding.ParentBinding.BindingGroupName == "allocation, draft" &&
                binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The editor must preserve its authored binding when moved.");
            var source = ReferenceEquals(binding.DataItem, original) ? "original" :
                ReferenceEquals(binding.DataItem, destination) ? "destination" : "unresolved";
            return $"text='{moved.Text}', source={source}, " +
                $"left={leftOwner.BindingGroup.BindingExpressions.Contains(binding)}, " +
                $"right={rightOwner.BindingGroup.BindingExpressions.Contains(binding)}";
        }

        void ReapplyBinding(BindingGroup current, BindingGroup previous, AllocationDraft model)
        {
            BindingOperations.ClearBinding(moved, TextBox.TextProperty);
            BindingOperations.SetBinding(moved, TextBox.TextProperty, bindingDefinition);
            CheckMembership(current, previous, model);
        }

        void Move(StackPanel from, StackPanel to)
        {
            from.Children.Remove(moved);
            to.Children.Insert(0, moved);
            HeadlessWindow.Pump();
        }

        void CheckMembership(BindingGroup current, BindingGroup previous, AllocationDraft model)
        {
            HeadlessWindow.Pump();
            var binding = moved.GetBindingExpression(TextBox.TextProperty);
            Require(binding is { Status: BindingStatus.Active } && ReferenceEquals(binding.DataItem, model) &&
                binding.ParentBinding.BindingGroupName == "allocation, draft" &&
                binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                current.BindingExpressions.Contains(binding) && !previous.BindingExpressions.Contains(binding),
                "A moved editor must join the new group and drop its membership in the old group.");
        }
    }

    private sealed record AllocationMoveResult(string Arrival, bool OldCommit, string AfterOldCommit, string Return);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
