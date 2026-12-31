using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>The choice made when leaving a modified draft.</summary>
public enum FormSelectionChoice { KeepEditing, Discard, Save }

public sealed partial class Form
{
    /// <summary>Override the save, discard or keep editing prompt for guarded selections and commands.</summary>
    [DependencyProperty] public partial Func<FormSelectionChoice>? SelectionPrompt { get; set; }

    /// <summary>Confirm leaving this draft before writing a read-only grid's explicitly updated SelectedItem.</summary>
    public static readonly DependencyProperty GuardSelectionProperty = DependencyProperty.RegisterAttached(
        "GuardSelection", typeof(Form), typeof(Form), new PropertyMetadata(null, GuardChanged));

    public static Form? GetGuardSelection(DataGrid grid) => (Form?)grid.GetValue(GuardSelectionProperty);
    public static void SetGuardSelection(DataGrid grid, Form? form) => grid.SetValue(GuardSelectionProperty, form);

    /// <summary>Unique key in the visible rows, used to resolve a destination after the save reloads the list.</summary>
    public static readonly DependencyProperty SelectionKeyPathProperty = DependencyProperty.RegisterAttached(
        "SelectionKeyPath", typeof(string), typeof(Form), new PropertyMetadata(null));

    public static string? GetSelectionKeyPath(DataGrid grid) => (string?)grid.GetValue(SelectionKeyPathProperty);
    public static void SetSelectionKeyPath(DataGrid grid, string? path) => grid.SetValue(SelectionKeyPathProperty, path);

    // Generated XAML supplies a stateless comparison for the declared row type and key.
    // Null means the path or actual runtime type needs the ordinary property walk.
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static readonly DependencyProperty SelectionKeyMatcherProperty = DependencyProperty.RegisterAttached(
        "SelectionKeyMatcher", typeof(Func<string, object, object, bool?>), typeof(Form));

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static Func<string, object, object, bool?>? GetSelectionKeyMatcher(DataGrid grid) =>
        (Func<string, object, object, bool?>?)grid.GetValue(SelectionKeyMatcherProperty);

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static void SetSelectionKeyMatcher(DataGrid grid, Func<string, object, object, bool?>? match) =>
        grid.SetValue(SelectionKeyMatcherProperty, match);

    private static readonly DependencyProperty DecidingSelectionProperty = DependencyProperty.RegisterAttached(
        "DecidingSelection", typeof(bool), typeof(Form), new PropertyMetadata(false));

    private bool switching;

    private static void GuardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not DataGrid grid) return;
        grid.SelectionChanged -= OnSelectionChanged;
        if (args.NewValue != null) grid.SelectionChanged += OnSelectionChanged;
    }

    private static bool CanChoose(DataGrid grid, Form form) => grid is
    {
        IsLoaded: true, IsEnabled: true, IsReadOnly: true, SelectionMode: DataGridSelectionMode.Single,
        SelectionUnit: DataGridSelectionUnit.FullRow, IsSynchronizedWithCurrentItem: false
    } && form.IsEnabled && !form.Busy && GetGuardSelection(grid) == form;

    private FormSelectionChoice AskToSwitch()
    {
        if (SelectionPrompt != null) return SelectionPrompt();
        if (Window.GetWindow(this) is not { IsVisible: true } owner) return FormSelectionChoice.KeepEditing;
        var dialog = new ContentDialog
        {
            Title = ControlText.Get(this, "UnsavedChanges", "Unsaved changes"),
            Body = ControlText.Get(this, "SaveBeforeSwitch", "Save this record before switching?"),
            PrimaryText = ControlText.Get(this, "Save", "Save"),
            SecondaryText = ControlText.Get(this, "Discard", "Discard"),
            CloseText = ControlText.Get(this, "KeepEditing", "Keep editing")
        };
        if (dialog.ShowDialog(owner)) return FormSelectionChoice.Save;
        return dialog.SecondaryChosen ? FormSelectionChoice.Discard : FormSelectionChoice.KeepEditing;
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
        bool CanCommit() => CanChoose(grid, form) && ReferenceEquals(draft, form.Edit) &&
            ReferenceEquals(row, grid.SelectedItem) && selection == grid.GetBindingExpression(DataGrid.SelectedItemProperty) &&
            selection is { IsDirty: true, Status: BindingStatus.Active } && model != null && ReferenceEquals(model, selection.DataItem);

        bool CanLeave()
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
        bool save = false;
        try
        {
            // Check availability both before asking and after the modal prompt pumps the dispatcher.
            if (form.switching || form.Busy) return;
            form.CheckPendingTemplates();
            if (!form.IsDirty)
            {
                if (CanCommit()) selection.UpdateSource();
            }
            else if (row != null && CanLeave())
            {
                var handler = form.SaveHandler;
                if (handler != null && (form.SelectionPrompt != null || form.DiscardPrompt == null))
                {
                    var keyPath = GetSelectionKeyPath(grid);
                    var choice = form.PromptChanges(form.AskToSwitch);
                    if (handler != form.SaveHandler || keyPath != GetSelectionKeyPath(grid) || !CanLeave()) return;
                    if (choice == FormSelectionChoice.Save) save = true;
                    else if (choice == FormSelectionChoice.Discard)
                    {
                        form.Cancel();
                        if (!form.IsDirty && CanCommit()) selection.UpdateSource();
                    }
                }
                else if (form.TryDiscard(CanLeave) && CanCommit()) selection.UpdateSource();
            }
            completed = true;
        }
        finally
        {
            try
            {
                RestoreSelection(grid, selection);
            }
            catch (Exception error) when (!completed && error is not OutOfMemoryException)
            {
                // A failing target converter must not mask the original prompt or rollback exception.
            }
            finally { grid.ClearValue(DecidingSelectionProperty); }
        }
        // The original record stays selected throughout the write, even if validation takes time.
        if (save && ReferenceEquals(draft, form.Edit)) form.SaveAndSwitch(grid, selection, row!);
    }

    private static void RestoreSelection(DataGrid grid, BindingExpression selection)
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

    private static object? ReadKey(object? row, string[] path)
    {
        foreach (var segment in path)
        {
            if (row == null || Field.ResolveProperty(row.GetType(), segment) is not { GetMethod.IsPublic: true } property ||
                property.GetIndexParameters().Length != 0) return null;
            row = property.GetValue(row);
        }
        return row is ValueType or string { Length: > 0 } ? row : null;
    }

    private static object? ResolveLocalRow(DataGrid grid, object key, string[]? path)
    {
        var match = path is { Length: 1 } ? GetSelectionKeyMatcher(grid) : null;
        object? found = null;
        foreach (var row in grid.Items)
        {
            if (row == null || row == CollectionView.NewItemPlaceholder) continue;
            var matches = path == null ? ReferenceEquals(row, key) :
                match?.Invoke(path[0], row, key) ?? Equals(key, ReadKey(row, path));
            if (!matches) continue;
            if (found != null) return null;
            found = row;
        }
        return found;
    }

    private async void SaveAndSwitch(DataGrid grid, BindingExpression selection, object row)
    {
        var owner = Window.GetWindow(this);
        var model = selection.DataItem;
        var handler = SaveHandler;
        var revision = editRevision;
        var path = GetSelectionKeyPath(grid);
        var members = path?.Trim().Split('.');
        var original = grid.SelectedItem;
        var pages = grid.ItemsSource as IPagedRows;
        CancellationTokenSource? lookup = null;
        bool unloaded = false;
        void OnUnload(object sender, RoutedEventArgs e)
        {
            unloaded = true;
            lookup?.Cancel();
        }
        bool Current() => !unloaded && IsLoaded && ConfirmDiscard && handler != null && handler == SaveHandler &&
            Window.GetWindow(this) == owner && CanChoose(grid, this) && GetSelectionKeyPath(grid) == path &&
            ReferenceEquals(pages, grid.ItemsSource as IPagedRows) &&
            grid.GetBindingExpression(DataGrid.SelectedItemProperty) == selection &&
            selection.Status == BindingStatus.Active && ReferenceEquals(selection.DataItem, model);
        object? Key(object? item)
        {
            if (pages != null) return pages.GetKey(item);
            return members == null ? item : ReadKey(item, members);
        }
        bool OriginalSelected(object? originalKey)
        {
            var selected = grid.SelectedItem;
            if (original == null || ReferenceEquals(selected, original)) return true;
            if (originalKey == null) return false;
            return pages != null ? pages.HasKey(selected, originalKey)
                : members != null && Equals(ReadKey(selected, members), originalKey);
        }

        switching = true;
        grid.Unloaded += OnUnload;
        Unloaded += OnUnload;
        try
        {
            RefreshActions();
            var key = Key(row);
            var originalKey = Key(original);
            // PagedRows already has a unique provider key. An explicit path adds
            // a consistency check, never a reason to enumerate the virtual view.
            var pathKey = pages != null && members != null ? ReadKey(row, members) : key;
            // A synchronous save can replace ItemsSource. Leave SelectionChanged before calling it.
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            if (!Current() || !ReferenceEquals(grid.SelectedItem, original) || revision != editRevision) return;
            if (pages == null && (key == null || !ReferenceEquals(ResolveLocalRow(grid, key, members), row)))
            {
                ReportSaveError(ControlText.Get(this, "UniqueSelectionKey", "The destination row needs a unique, non-empty selection key."));
                return;
            }
            if (key == null || pathKey == null || pages != null && !pages.HasKey(row, key))
            {
                ReportSaveError(ControlText.Get(this, "ValidSelectionKey", "The destination row must be loaded and have a valid selection key."));
                return;
            }
            bool BeforeSave() => Current() && ReferenceEquals(grid.SelectedItem, original) &&
                (pages == null || !pages.IsRefreshing && pages.HasKey(row, key));
            if (!await TrySaveAsync(default, BeforeSave)) return;
            var savedDraft = Edit;
            var savedRevision = editRevision;
            bool Ready() => Current() && ReferenceEquals(Edit, savedDraft) && !IsDirty &&
                (pages == null || savedRevision == editRevision && !pages.IsRefreshing && !HasChanges());
            // Let bindings remove the application's busy state and republish any refreshed rows.
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            await StateOverlay.WaitForDismissal(grid);
            await StateOverlay.WaitForDismissal(this);
            if (pages != null && !unloaded && Paging.SelectionRestored(grid) is { IsCompleted: false } restoring)
            {
                lookup = new CancellationTokenSource();
                await restoring.WaitAsync(lookup.Token);
            }
            if (!Ready() || !OriginalSelected(originalKey)) return;
            object? destination;
            if (pages == null) destination = ResolveLocalRow(grid, key, members);
            else
            {
                var selected = grid.SelectedItem;
                destination = row;
                if (!pages.HasKey(row, key))
                {
                    lookup ??= new CancellationTokenSource();
                    destination = await pages.LoadByKeyAsync(key, lookup.Token);
                }
                if (!ReferenceEquals(selected, grid.SelectedItem) || !pages.HasKey(destination, key) ||
                    members != null && !Equals(pathKey, ReadKey(destination, members))) return;
            }
            if (destination == null || !Ready()) return;
            grid.SetValue(DecidingSelectionProperty, true);
            try
            {
                grid.SetCurrentValue(DataGrid.SelectedItemProperty, destination);
                if (selection.IsDirty && selection.ValidateWithoutUpdate() && Ready() &&
                    ReferenceEquals(grid.SelectedItem, destination))
                    selection.UpdateSource();
            }
            finally
            {
                try { RestoreSelection(grid, selection); }
                finally { grid.ClearValue(DecidingSelectionProperty); }
            }
            // A refreshed provider can put the selected row far outside the old viewport.
            if (pages != null && !ReferenceEquals(row, destination) && Current() && !selection.HasError &&
                ReferenceEquals(grid.SelectedItem, destination) && pages.HasKey(destination, key))
                grid.ScrollIntoView(destination);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Current()) ReportSaveError(error.GetBaseException().Message);
        }
        finally
        {
            Unloaded -= OnUnload;
            grid.Unloaded -= OnUnload;
            lookup?.Dispose();
            switching = false;
            RefreshActions();
        }
    }
}
