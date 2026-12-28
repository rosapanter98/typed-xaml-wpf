using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TypedXaml.Wpf.Controls;

public sealed partial class Form
{
    /// <summary>Confirm leaving this draft before writing a read-only grid's explicitly updated SelectedItem.</summary>
    public static readonly DependencyProperty GuardSelectionProperty = DependencyProperty.RegisterAttached(
        "GuardSelection", typeof(Form), typeof(Form), new PropertyMetadata(null, GuardChanged));

    public static Form? GetGuardSelection(DataGrid grid) => (Form?)grid.GetValue(GuardSelectionProperty);
    public static void SetGuardSelection(DataGrid grid, Form? form) => grid.SetValue(GuardSelectionProperty, form);

    private static readonly DependencyProperty DecidingSelectionProperty = DependencyProperty.RegisterAttached(
        "DecidingSelection", typeof(bool), typeof(Form), new PropertyMetadata(false));

    private static void GuardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not DataGrid grid) return;
        grid.SelectionChanged -= OnSelectionChanged;
        if (args.NewValue != null) grid.SelectionChanged += OnSelectionChanged;
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (sender is not DataGrid grid || args.OriginalSource != grid ||
            (bool)grid.GetValue(DecidingSelectionProperty) || GetGuardSelection(grid) is not { } form ||
            grid.GetBindingExpression(DataGrid.SelectedItemProperty) is not
            {
                IsDirty: true,
                ParentBinding: { Mode: BindingMode.TwoWay, UpdateSourceTrigger: UpdateSourceTrigger.Explicit }
            } selection) return;

        // Source-to-target changes have no pending write. An explicit binding keeps the
        // original draft alive during the decision, including rejected editor text.
        var row = grid.SelectedItem;
        var model = selection.DataItem;
        var draft = form.Edit;
        bool CanCommit() => grid is
            {
                IsLoaded: true, IsEnabled: true, IsReadOnly: true, SelectionMode: DataGridSelectionMode.Single,
                SelectionUnit: DataGridSelectionUnit.FullRow, IsSynchronizedWithCurrentItem: false
            } && form.IsEnabled && GetGuardSelection(grid) == form && ReferenceEquals(draft, form.Edit) &&
            ReferenceEquals(row, grid.SelectedItem) && selection == grid.GetBindingExpression(DataGrid.SelectedItemProperty) &&
            selection is { IsDirty: true, Status: BindingStatus.Active } && model != null && ReferenceEquals(model, selection.DataItem);

        bool CanDiscard()
        {
            if (!CanCommit() || !form.ConfirmDiscard) return false;
            if (selection.ParentBinding.Converter == null && selection.ParentBinding.ValidationRules.Count == 0) return true;
            var revision = form.editRevision;
            var owner = Window.GetWindow(form);
            return selection.ValidateWithoutUpdate() && form.editRevision == revision &&
                Window.GetWindow(form) == owner && form.ConfirmDiscard && CanCommit();
        }

        grid.SetValue(DecidingSelectionProperty, true);
        bool completed = false;
        try
        {
            // Check availability both before asking and after the modal prompt pumps the dispatcher.
            if ((!form.IsDirty || row != null && CanDiscard() && form.TryDiscard(CanDiscard)) && CanCommit())
                selection.UpdateSource();
            completed = true;
        }
        finally
        {
            try
            {
                // DoNothing clears IsDirty without writing. Keep post-write validation errors intact.
                if (selection == grid.GetBindingExpression(DataGrid.SelectedItemProperty) &&
                    (selection.IsDirty || selection.Status == BindingStatus.UpdateSourceError ||
                     selection.ParentBinding.Converter != null && !selection.HasError))
                {
                    selection.UpdateTarget();
                    if (grid.IsKeyboardFocusWithin && grid.SelectedItem is { } original && grid.CurrentColumn is { } column)
                        grid.SetCurrentValue(DataGrid.CurrentCellProperty, new DataGridCellInfo(original, column));
                }
            }
            catch (Exception error) when (!completed && error is not OutOfMemoryException)
            {
                // A failing target converter must not mask the original prompt or rollback exception.
            }
            finally { grid.ClearValue(DecidingSelectionProperty); }
        }
    }
}
