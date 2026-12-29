using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A typed proposal. Indices are zero-based in the current view and column display order.</summary>
public sealed record GridPasteCell(object Item, string Member, object? Value, int RowIndex, int DisplayIndex);

/// <summary>The first problem found while preparing or validating a paste.</summary>
public sealed record GridPasteError(string Message, int? RowIndex = null, int? DisplayIndex = null, string? Member = null)
{
    public GridPasteError(GridPasteCell cell, string message)
        : this(message, cell.RowIndex, cell.DisplayIndex, cell.Member) { }

    public string Description => (RowIndex is { } row ? $"Row {row + 1}. " : "") +
        (DisplayIndex is { } column ? $"Column {column + 1}. " : "") + Message;
}

/// <summary>
/// Validate the whole proposal, then commit it atomically and return null.
/// Return an error without changing the model if any cell fails validation.
/// </summary>
public delegate GridPasteError? GridPasteHandler(IReadOnlyList<GridPasteCell> cells);

/// <summary>Opt-in tabular paste for existing DataGrid rows. The application owns the transaction.</summary>
public static partial class GridPaste
{
    public static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
        "Handler", typeof(GridPasteHandler), typeof(GridPaste), new PropertyMetadata(null, HandlerChanged),
        value => value is null || value is GridPasteHandler handler && handler.GetInvocationList().Length == 1);

    public static void SetHandler(DataGrid grid, GridPasteHandler? value) => grid.SetValue(HandlerProperty, value);
    public static GridPasteHandler? GetHandler(DataGrid grid) => (GridPasteHandler?)grid.GetValue(HandlerProperty);

    /// <summary>Enable Ctrl+D to fill a selected rectangle through the paste handler.</summary>
    public static readonly DependencyProperty FillDownProperty = DependencyProperty.RegisterAttached(
        "FillDown", typeof(bool), typeof(GridPaste), new PropertyMetadata(false, (sender, _) => UpdateFillCommand((DataGrid)sender)));

    public static void SetFillDown(DataGrid grid, bool value) => grid.SetValue(FillDownProperty, value);
    public static bool GetFillDown(DataGrid grid) => (bool)grid.GetValue(FillDownProperty);

    private static readonly DependencyPropertyKey ErrorKey = DependencyProperty.RegisterAttachedReadOnly(
        "Error", typeof(GridPasteError), typeof(GridPaste), new PropertyMetadata(null));
    public static readonly DependencyProperty ErrorProperty = ErrorKey.DependencyProperty;
    public static GridPasteError? GetError(DataGrid grid) => (GridPasteError?)grid.GetValue(ErrorProperty);

    private static readonly DependencyProperty BusyProperty = DependencyProperty.RegisterAttached(
        "Busy", typeof(bool), typeof(GridPaste), new PropertyMetadata(false));
    private static readonly CommandBinding PasteCommand = new(ApplicationCommands.Paste, Execute, CanExecute);

    private static void HandlerChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (args.OldValue is null) grid.CommandBindings.Add(PasteCommand);
        if (args.NewValue is null) grid.CommandBindings.Remove(PasteCommand);
        UpdateFillCommand(grid);
        grid.ClearValue(ErrorKey);
    }

    // Let text editors, filter headers, nested grids and other child controls own their paste commands.
    private static bool OwnsInput(DataGrid grid, object source)
    {
        if (!ReferenceEquals(source, grid))
        {
            var anchor = grid.CurrentCell;
            if (source is not DataGridCell { IsEditing: false } cell || !anchor.IsValid ||
                !ReferenceEquals(cell.Column, anchor.Column) || !ReferenceEquals(cell.DataContext, anchor.Item) ||
                anchor != new DataGridCellInfo(cell) && anchor != new DataGridCellInfo(anchor.Item, anchor.Column))
                return false;
        }
        return !Editing(grid) && !(bool)grid.GetValue(BusyProperty);
    }

    private static bool Editing(DataGrid grid) =>
        grid.Items is IEditableCollectionView { IsEditingItem: true } or IEditableCollectionView { IsAddingNew: true } ||
        grid.ItemContainerGenerator.ContainerFromItem(grid.CurrentItem) is DataGridRow { IsEditing: true };

    private static void CanExecute(object sender, CanExecuteRoutedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (!OwnsInput(grid, args.OriginalSource)) return;
        args.CanExecute = grid.IsEnabled && !grid.IsReadOnly && grid.CurrentCell.IsValid;
        args.Handled = true;
    }

    private static void Execute(object sender, ExecutedRoutedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (!OwnsInput(grid, args.OriginalSource)) return;
        args.Handled = true;
        var anchor = grid.CurrentCell;
        var handler = GetHandler(grid);
        string text;
        try { text = args.Parameter as string ?? Clipboard.GetText(); }
        catch (ExternalException)
        {
            Report(grid, handler, new GridPasteError("The clipboard is busy. Try again."));
            return;
        }
        // The clipboard can pump the dispatcher while another process supplies text.
        if (!ReferenceEquals(handler, GetHandler(grid)) || !ReferenceEquals(anchor.Item, grid.CurrentItem) ||
            grid.CurrentCell != anchor)
        {
            Report(grid, handler, new GridPasteError("The starting cell changed. Select it again."));
            return;
        }
        try { TryPaste(grid, text); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A handler may have failed after writing. Never imply a rollback.
            Report(grid, handler, new GridPasteError("Paste failed. Check the current values before retrying."));
        }
    }

    /// <summary>Prepare tab-separated text at the current cell and invoke the handler once, without accessing the clipboard.</summary>
    public static bool TryPaste(DataGrid grid, string text)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(text);
        return TryApply(grid, text);
    }

    /// <summary>Propose the top selected row's values for the rows below, without accessing the clipboard.</summary>
    public static bool TryFillDown(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        return TryApply(grid, null);
    }

    private static bool TryApply(DataGrid grid, string? text)
    {
        if (GetHandler(grid) is not { } handler || (bool)grid.GetValue(BusyProperty)) return false;
        grid.SetValue(BusyProperty, true);
        try
        {
            var changed = false;
            void Changed(object? sender, NotifyCollectionChangedEventArgs args) => changed = true;
            var items = (INotifyCollectionChanged)grid.Items;
            items.CollectionChanged += Changed;
            GridPasteError? error;
            List<GridPasteCell> cells;
            try
            {
                error = text is null ? PrepareFill(grid, handler, out cells) : Prepare(grid, text, handler, out cells);
            }
            finally { items.CollectionChanged -= Changed; }
            if (changed) error = new GridPasteError(text is null
                ? "The rows changed. Select the block again." : "The rows changed. Select the starting cell again.");
            if (error is null) error = handler(cells.AsReadOnly());
            Report(grid, handler, error);
            return error is null;
        }
        finally { grid.ClearValue(BusyProperty); }
    }

    private static void Report(DataGrid grid, GridPasteHandler? handler, GridPasteError? error)
    {
        if (handler is null || !ReferenceEquals(handler, GetHandler(grid))) return;
        grid.SetValue(ErrorKey, error);
        if (error is not null && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(grid)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.ImportantMostRecent,
                error.Description, "GridPaste");
    }
}
