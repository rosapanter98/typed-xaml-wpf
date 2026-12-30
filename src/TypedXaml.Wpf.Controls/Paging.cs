using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>Provider-backed sorting, search and find for read-only DataGrids displaying paged rows.</summary>
public static class Paging
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(Paging), new PropertyMetadata(false, EnabledChanged));
    public static bool GetEnabled(DataGrid grid) => (bool)grid.GetValue(EnabledProperty);
    public static void SetEnabled(DataGrid grid, bool value) => grid.SetValue(EnabledProperty, value);

    /// <summary>Changing this text replaces the provider query while retaining its sort.</summary>
    public static readonly DependencyProperty SearchProperty = DependencyProperty.RegisterAttached(
        "Search", typeof(string), typeof(Paging), new PropertyMetadata(null, SearchChanged));
    public static string? GetSearch(DataGrid grid) => (string?)grid.GetValue(SearchProperty);
    public static void SetSearch(DataGrid grid, string? value) => grid.SetValue(SearchProperty, value);

    /// <summary>Changing this text reveals the first match without moving focus or selection.</summary>
    public static readonly DependencyProperty FindProperty = DependencyProperty.RegisterAttached(
        "Find", typeof(string), typeof(Paging), new PropertyMetadata(null, FindChanged));
    public static string? GetFind(DataGrid grid) => (string?)grid.GetValue(FindProperty);
    public static void SetFind(DataGrid grid, string? value) => grid.SetValue(FindProperty, value);

    private static readonly DependencyPropertyKey MatchIndexKey = DependencyProperty.RegisterAttachedReadOnly(
        "MatchIndex", typeof(int), typeof(Paging), new PropertyMetadata(-1));
    public static readonly DependencyProperty MatchIndexProperty = MatchIndexKey.DependencyProperty;

    /// <summary>The zero-based index of the current match, or -1 when there is none.</summary>
    public static int GetMatchIndex(DataGrid grid) => (int)grid.GetValue(MatchIndexProperty);

    /// <summary>Reveal the next or previous match, wrapping once at the end of the query.</summary>
    public static Task<bool> FindAsync(DataGrid grid, bool backwards = false, CancellationToken cancellationToken = default) =>
        Current(grid)?.FindAsync(backwards, cancellationToken) ?? Task.FromResult(false);

    /// <summary>Sort by a provider member such as Name or its grid path Value.Name.</summary>
    public static Task SortAsync(DataGrid grid, string member, ListSortDirection direction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(member);
        member = Member(member);
        ArgumentException.ThrowIfNullOrWhiteSpace(member);
        if (direction is not (ListSortDirection.Ascending or ListSortDirection.Descending))
            throw new ArgumentOutOfRangeException(nameof(direction));
        return Current(grid)?.SortAsync(member, direction, cancellationToken) ?? Task.CompletedTask;
    }

    /// <summary>Reload the attached grid's current query and restore a selected row by key when available.</summary>
    public static Task RefreshAsync(DataGrid grid, CancellationToken cancellationToken = default) =>
        Current(grid)?.RefreshAsync(cancellationToken) ?? Task.CompletedTask;

    // A binding to the grid itself observes replacement of ItemsSource without
    // changing the application's binding or rooting the grid in a descriptor.
    private static readonly DependencyProperty ObservedSourceProperty = DependencyProperty.RegisterAttached(
        "ObservedSource", typeof(object), typeof(Paging), new PropertyMetadata(null, SourceChanged));
    private static readonly DependencyProperty SessionProperty = DependencyProperty.RegisterAttached(
        "Session", typeof(Session), typeof(Paging));

    private static Session? Current(DataGrid grid) => (Session?)grid.GetValue(SessionProperty);

    // A save handler can refresh PagedRows directly. In that case the query
    // completes before the grid has finished restoring its original selection.
    internal static Task SelectionRestored(DataGrid grid) => Current(grid)?.SelectionRestored ?? Task.CompletedTask;
    private static string Member(string path) => path.StartsWith("Value.", StringComparison.Ordinal) ? path[6..] : path;
    private static string? ColumnMember(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        var dot = path.IndexOf('.');
        var root = dot < 0 ? path : path[..dot];
        if (root is "Index" or "IsLoading" or "Error" || path == "Value") return null;
        var member = Member(path);
        return string.IsNullOrWhiteSpace(member) ? null : member;
    }

    private static void EnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not DataGrid grid) return;
        if ((bool)args.NewValue)
        {
            grid.Loaded += Loaded;
            grid.Unloaded += Unloaded;
            if (grid.IsLoaded) Observe(grid);
        }
        else
        {
            grid.Loaded -= Loaded;
            grid.Unloaded -= Unloaded;
            BindingOperations.ClearBinding(grid, ObservedSourceProperty);
        }
    }

    private static void Loaded(object sender, RoutedEventArgs args) => Observe((DataGrid)sender);
    private static void Unloaded(object sender, RoutedEventArgs args) =>
        BindingOperations.ClearBinding((DataGrid)sender, ObservedSourceProperty);

    private static void Observe(DataGrid grid) => grid.SetBinding(ObservedSourceProperty,
        new Binding { RelativeSource = RelativeSource.Self, Path = new PropertyPath(ItemsControl.ItemsSourceProperty) });

    private static void SourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (Current(grid) is { } old)
        {
            grid.ClearValue(SessionProperty);
            old.Detach();
        }
        if (args.NewValue is not IPagedRows rows || !ReferenceEquals(grid.ItemsSource, rows) ||
            !GetEnabled(grid) || !grid.IsLoaded || Current(grid) is not null) return;
        var session = new Session(grid, rows);
        grid.SetValue(SessionProperty, session);
        session.Attach();
    }

    private static void SearchChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is DataGrid grid && Current(grid) is { } session) _ = session.FilterAsync((string?)args.NewValue ?? "");
    }

    private static void FindChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is DataGrid grid && Current(grid) is { } session) _ = session.RestartFind();
    }

    private sealed class Session(DataGrid grid, IPagedRows rows)
    {
        private CancellationTokenSource? refresh, find, restore;
        private DispatcherOperation? viewport;
        private CancellationTokenSource? visibleRead;
        private DataGridRow? loading;
        private CancellationToken caller;
        private GridQuery? requested;
        private Task afterRefresh = Task.CompletedTask;
        internal Task SelectionRestored { get; private set; } = Task.CompletedTask;
        private object? selectedKey;
        private bool refreshing;
        private int navigation;
        private bool Active => ReferenceEquals(Current(grid), this) && ReferenceEquals(grid.ItemsSource, rows);
        private GridQuery Query
        {
            get
            {
                var query = requested ?? rows.Query;
                return GetSearch(grid) is { } text && text != query.Search ? query with { Search = text } : query;
            }
        }

        internal void Attach()
        {
            rows.Refreshing += Refreshing;
            rows.Resetting += Resetting;
            rows.Refreshed += Refreshed;
            if (rows is INotifyPropertyChanged changes) changes.PropertyChanged += SourceStateChanged;
            grid.Sorting += Sorting;
            grid.KeyDown += KeyDown;
            grid.SelectionChanged += SelectionChanged;
            grid.LoadingRow += LoadingRow;
            grid.UnloadingRow += UnloadingRow;
            grid.Columns.CollectionChanged += ColumnsChanged;
            UpdateArrows();
            CheckViewport();
            if (!rows.IsInitialized && !rows.IsRefreshing ||
                GetSearch(grid) is { } text && text != rows.Query.Search)
                _ = RefreshAsync(default);
            else if (!rows.IsRefreshing)
                _ = RestartFind();
        }

        internal void Detach()
        {
            rows.Refreshing -= Refreshing;
            rows.Resetting -= Resetting;
            rows.Refreshed -= Refreshed;
            if (rows is INotifyPropertyChanged changes) changes.PropertyChanged -= SourceStateChanged;
            grid.Sorting -= Sorting;
            grid.KeyDown -= KeyDown;
            grid.SelectionChanged -= SelectionChanged;
            grid.LoadingRow -= LoadingRow;
            grid.UnloadingRow -= UnloadingRow;
            grid.Columns.CollectionChanged -= ColumnsChanged;
            grid.SetValue(MatchIndexKey, -1);
            viewport?.Abort();
            visibleRead?.Cancel();
            refresh?.Cancel();
            find?.Cancel();
            restore?.Cancel();
        }

        // When the cache is smaller than the viewport, WPF can evict a
        // placeholder during the same layout pass that creates its row.
        // Visit only realized containers and resume one missed page at a time.
        private void LoadingRow(object? sender, DataGridRowEventArgs e) => CheckViewport();
        private void UnloadingRow(object? sender, DataGridRowEventArgs e)
        {
            if (e.Row == loading) visibleRead?.Cancel();
        }

        private void SourceStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            // A rejected query preserves the previous viewport and raises no Refreshed event.
            if (e.PropertyName == nameof(IPagedRows.IsRefreshing) && !rows.IsRefreshing) refreshing = false;
            if (e.PropertyName == nameof(IPagedRows.IsLoading) && !rows.IsLoading) CheckViewport();
        }

        private void CheckViewport()
        {
            if (viewport is null && visibleRead is null && Active && !rows.IsRefreshing)
                viewport = grid.Dispatcher.InvokeAsync(ResumeViewport, DispatcherPriority.ContextIdle);
        }

        private async void ResumeViewport()
        {
            viewport = null;
            if (!Active || rows.IsRefreshing) return;
            var generator = (IItemContainerGenerator)grid.ItemContainerGenerator;
            for (int position = 0, previous = -1; ; position++)
            {
                var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(position, 0));
                if (index <= previous || index >= rows.Count ||
                    grid.ItemContainerGenerator.ContainerFromIndex(index) is not DataGridRow row) break;
                previous = index;
                if (rows.GetMissedIndex(row.Item) is not int missing) continue;
                using var request = visibleRead = new CancellationTokenSource();
                loading = row;
                object? loaded = null;
                try { loaded = await rows.LoadAsync(missing, request.Token); }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { return; }
                finally
                {
                    visibleRead = null;
                    loading = null;
                }
                if (loaded != null) CheckViewport();
                break;
            }
        }

        private void Sorting(object sender, DataGridSortingEventArgs e)
        {
            if (e.Handled || !Active) return;
            e.Handled = true;
            if (ColumnMember(e.Column.SortMemberPath) is not { } member)
            {
                UpdateArrows();
                return;
            }
            var direction = Query.SortMember == member && Query.SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
            _ = SortAsync(member, direction, default);
        }

        private void ColumnsChanged(object? sender, NotifyCollectionChangedEventArgs args) => UpdateArrows();

        private void UpdateArrows()
        {
            var query = rows.Query;
            foreach (var column in grid.Columns.ToArray())
            {
                if (!Active || query != rows.Query) return;
                var direction = query.SortMember is not null && ColumnMember(column.SortMemberPath) == query.SortMember
                    ? query.SortDirection : null;
                if (column.SortDirection != direction)
                    column.SetCurrentValue(DataGridColumn.SortDirectionProperty, direction);
            }
        }

        internal Task SortAsync(string member, ListSortDirection direction, CancellationToken token) =>
            ReloadAsync(Query with { SortMember = member, SortDirection = direction }, token);

        internal Task FilterAsync(string search) => ReloadAsync(Query with { Search = search }, default);

        internal Task RefreshAsync(CancellationToken token) => ReloadAsync(Query, token);

        private async Task ReloadAsync(GridQuery query, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Active) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            var previous = refresh;
            refresh = request;
            caller = token;
            requested = query;
            previous?.Cancel();
            try
            {
                if (request.IsCancellationRequested) return;
                var prior = afterRefresh;
                await rows.RefreshAsync(query, request.Token).WaitAsync(request.Token);
                if (!request.IsCancellationRequested && !ReferenceEquals(afterRefresh, prior))
                    await afterRefresh.WaitAsync(request.Token);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (refresh == request)
                {
                    refresh = null;
                    caller = default;
                    requested = null;
                    if (Active) UpdateArrows();
                }
            }
        }

        private void Refreshing(object? sender, EventArgs args)
        {
            if (!Active) return;
            afterRefresh = Task.CompletedTask;
            if (grid.SelectedItems.Count > 0 || restore is null && !refreshing)
                selectedKey = grid.SelectedItems.Count == 1 ? rows.GetKey(grid.SelectedItem) : null;
            refreshing = true;
            navigation++;
            visibleRead?.Cancel();
            restore?.Cancel();
            find?.Cancel();
        }

        private void SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource != grid || !Active) return;
            // WPF drops the old wrapper during Reset. Preserve its key, but
            // respect a subsequent application or user selection immediately.
            if (refreshing && grid.SelectedItem is null && e.RemovedItems.Count == 1 &&
                grid.Items.IndexOf(e.RemovedItems[0]) < 0) return;
            restore?.Cancel();
            selectedKey = refreshing && grid.SelectedItems.Count == 1 ? rows.GetKey(grid.SelectedItem) : null;
        }

        private void Resetting(object? sender, EventArgs args)
        {
            // Selector searches the entire replacement for a selected item on
            // Reset. At this point the query has committed and the old wrapper
            // is obsolete. The retained key will locate its replacement.
            if (Active && grid.SelectedItem is { } selected && grid.Items.IndexOf(selected) < 0)
                grid.SetCurrentValue(DataGrid.SelectedItemProperty, null);
        }

        private void Refreshed(object? sender, EventArgs args)
        {
            if (!Active) return;
            refreshing = false;
            UpdateArrows();
            if (!Active || rows.IsRefreshing) return;
            // A caller can cancel after the result has committed but before
            // the selected key or first match has been located.
            var token = requested == rows.Query ? caller : default;
            afterRefresh = RestoreThenFindAsync(token);
        }

        private async Task RestoreThenFindAsync(CancellationToken token)
        {
            // A one-page cache cannot hold the selection and a distant match
            // together. Finish restoring the key before revealing the match.
            var version = ++navigation;
            grid.SetValue(MatchIndexKey, -1);
            SelectionRestored = RestoreAsync(token);
            await SelectionRestored;
            if (version == navigation && Active && !rows.IsRefreshing && !token.IsCancellationRequested)
                await FindAsync(false, token);
            CheckViewport();
        }

        private async Task RestoreAsync(CancellationToken cancellationToken)
        {
            if (selectedKey is not { } key || grid.SelectedItem is not null || rows.Count == 0) return;
            using var request = restore = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                var token = request.Token;
                var row = await rows.LoadByKeyAsync(key, token).WaitAsync(token);
                if (row is not null && Active && !token.IsCancellationRequested && grid.SelectedItem is null)
                    grid.SetCurrentValue(DataGrid.SelectedItemProperty, row);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (restore == request)
                {
                    restore = null;
                    if (!refreshing) selectedKey = null;
                }
            }
        }

        private void KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.F3 || e.KeyboardDevice.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift) ||
                string.IsNullOrWhiteSpace(GetFind(grid))) return;
            var source = e.OriginalSource as DependencyObject;
            while (source != grid)
            {
                if (source is DataGrid) return;
                if (source is Visual visual) source = VisualTreeHelper.GetParent(visual);
                else if (source is FrameworkContentElement content) source = content.Parent;
                else return;
            }
            e.Handled = true;
            _ = FindAsync(e.KeyboardDevice.Modifiers == ModifierKeys.Shift, default);
        }

        internal Task<bool> RestartFind() => FindAsync(false, default, restart: true);

        internal async Task<bool> FindAsync(bool backwards, CancellationToken cancellationToken, bool restart = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Active) return false;
            navigation++;
            var previous = find;
            using var request = find = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            previous?.Cancel();
            try
            {
                var token = request.Token;
                if (restart && !token.IsCancellationRequested) grid.SetValue(MatchIndexKey, -1);
                var term = GetFind(grid)?.Trim();
                if (string.IsNullOrEmpty(term) || rows.Count == 0 || rows.IsRefreshing || token.IsCancellationRequested)
                    return false;
                var current = GetMatchIndex(grid);
                var start = backwards ? (current <= 0 ? rows.Count - 1 : current - 1)
                    : (current >= rows.Count - 1 ? 0 : current + 1);
                var index = await rows.FindAsync(term, start, backwards, token).WaitAsync(token);
                cancellationToken.ThrowIfCancellationRequested();
                if (!Active || token.IsCancellationRequested) return false;
                var row = index is >= 0 && index < rows.Count
                    ? await rows.LoadAsync(index.Value, token).WaitAsync(token) : null;
                cancellationToken.ThrowIfCancellationRequested();
                if (!Active || token.IsCancellationRequested) return false;
                grid.SetValue(MatchIndexKey, row is null ? -1 : index!.Value);
                if (row is null || !Active || token.IsCancellationRequested) return false;
                grid.ScrollIntoView(row);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
            catch (ObjectDisposedException) { return false; }
            finally
            {
                if (find == request) find = null;
            }
        }
    }
}
