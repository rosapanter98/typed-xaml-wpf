using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class PagingChecks
{
    private const int Count = 100_003, First = 32_001, Last = 84_500;
    private sealed record Loan(int Id, string Name)
    {
        public int Index => Id;
    }

    private sealed class Provider : IGridPageSource<Loan, int>
    {
        internal int Reads, Finds;
        internal int? DelayKey;
        internal readonly TaskCompletionSource ReadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FindStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource LocateStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource LocateCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseFind = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseLocate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static int Size(GridQuery query) => query.Search switch { "three" => 3, "none" => 0, _ => Count };
        private static int Position(GridQuery query, int index) =>
            query.SortDirection == ListSortDirection.Descending ? Size(query) - index - 1 : index;

        public async ValueTask<GridPage<Loan>> ReadAsync(GridQuery query, int offset, int count, CancellationToken token)
        {
            Interlocked.Increment(ref Reads);
            if (query.SortMember == "LoanId" && offset != 0) await Task.Delay(25, token);
            if (query.Search == "slow")
            {
                ReadStarted.TrySetResult();
                // Simulate a provider that delivers an obsolete result even after cancellation.
                await ReleaseRead.Task;
            }
            if (query.Search == "error") throw new InvalidOperationException("Unavailable");
            var size = Size(query);
            return new(size, Enumerable.Range(offset, Math.Min(count, size - offset))
                .Select(i => Position(query, i)).Select(id => new Loan(id, "Loan " + id)).ToArray());
        }

        public async ValueTask<int?> FindAsync(GridQuery query, string text, int startIndex, bool backwards, CancellationToken token)
        {
            Interlocked.Increment(ref Finds);
            if (text == "slow")
            {
                FindStarted.TrySetResult();
                await ReleaseFind.Task;
                return 1;
            }
            if (text != "loan" || Size(query) <= Last) return null;
            return backwards ? startIndex >= Last || startIndex < First ? Last : First
                : startIndex <= First || startIndex > Last ? First : Last;
        }

        public async ValueTask<int?> LocateAsync(GridQuery query, int key, CancellationToken token)
        {
            if (query.Search == "shifted") return 1;
            if (query.Search == "moving" || query.SortMember == "Id" || key == DelayKey)
            {
                using var registration = token.Register(() => LocateCancelled.TrySetResult());
                LocateStarted.TrySetResult();
                await ReleaseLocate.Task;
            }
            return key < Size(query) ? Position(query, key) : null;
        }

        internal void Release()
        {
            ReleaseRead.TrySetResult();
            ReleaseFind.TrySetResult();
            ReleaseLocate.TrySetResult();
        }
    }

    private sealed class GridProbe : DataGrid
    {
        public bool Sort(DataGridColumn column)
        {
            var args = new DataGridSortingEventArgs(column);
            OnSorting(args);
            return args.Handled;
        }
    }

    internal static async Task Run()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Loan, int>(provider, loan => loan.Id, 64, 1);
        var next = new Provider();
        using var replacement = new PagedRows<Loan, int>(next, loan => loan.Id, 64, 4);
        int cacheChanges = 0;
        ((INotifyPropertyChanged)rows).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(rows.CachedPageCount)) cacheChanges++;
        };
        var search = new TextBox();
        var find = new TextBox { Text = "loan" };
        var selection = new ContentControl();
        var grid = new GridProbe
        {
            IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, IsSynchronizedWithCurrentItem = false,
            AutoGenerateColumns = false, EnableRowVirtualization = true
        };
        // Observe the reset before Selector sees it. A stale selected item
        // makes WPF enumerate the replacement looking for the old wrapper.
        bool staleSelection = false;
        void BeforeReset(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (args.Action == NotifyCollectionChangedAction.Reset && grid.SelectedItem is { } item && rows.IndexOf(item) < 0)
                staleSelection = true;
        }
        ((INotifyCollectionChanged)rows).CollectionChanged += BeforeReset;
        grid.ItemsSource = rows;
        var column = new DataGridTextColumn { Header = "Loan", Binding = new Binding("Value.Name") };
        grid.Columns.Add(column);
        grid.SetBinding(Paging.SearchProperty, new Binding("Text") { Source = search });
        grid.SetBinding(Paging.FindProperty, new Binding("Text") { Source = find });
        grid.SetBinding(DataGrid.SelectedItemProperty, new Binding("Content") { Source = selection, Mode = BindingMode.TwoWay });
        Paging.SetEnabled(grid, true);
        var window = new Window { Content = grid, Width = 440, Height = 210, ShowActivated = false, ShowInTaskbar = false };
        int? Selected() => (grid.SelectedItem as PagedRow<Loan>)?.Value?.Id;
        try
        {
            window.Show();
            await Until(() => Paging.GetMatchIndex(grid) == First && grid.ItemContainerGenerator.ContainerFromIndex(First) != null,
                "Initial provider find did not reveal the first match.");
            Check(grid.SelectedItem is null && rows.Count == Count, "Find moved selection or filtered the result.");
            grid.SetCurrentValue(DataGrid.SelectedItemProperty, await rows.LoadAsync(2));
            var selected = grid.SelectedItem;
            var focus = Keyboard.FocusedElement;
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grid), 0, Key.F3)
                { RoutedEvent = Keyboard.KeyDownEvent };
            grid.RaiseEvent(key);
            Check(key.Handled, "F3 did not reach the attached grid.");
            await Until(() => Paging.GetMatchIndex(grid) == Last, "F3 did not advance to the next provider match.");
            Check(await Paging.FindAsync(grid) && Paging.GetMatchIndex(grid) == First &&
                await Paging.FindAsync(grid, backwards: true) && Paging.GetMatchIndex(grid) == Last,
                "Forward and reverse provider navigation must wrap.");
            Check(ReferenceEquals(grid.SelectedItem, selected) && ReferenceEquals(Keyboard.FocusedElement, focus) &&
                ReferenceEquals(selection.Content, selected) && provider.Reads < 32 && cacheChanges < 64 &&
                grid.ItemContainerGenerator.ContainerFromIndex(55_000) is null, "Find scanned rows, changed focus or changed selection.");

            await Paging.SortAsync(grid, "LoanId", ListSortDirection.Descending);
            Check(Selected() == 2 && grid.SelectedIndex == Count - 3 && Paging.GetMatchIndex(grid) == First &&
                rows.CachedPageCount == 1, "A distant match evicted the selected key during sorting.");
            selected = grid.SelectedItem;
            var before = provider.Finds;
            find.Text = "slow";
            await provider.FindStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            find.Text = "missing";
            await Until(() => provider.Finds >= before + 2, "The newer provider search did not run.");
            provider.ReleaseFind.TrySetResult();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Paging.GetMatchIndex(grid) == -1 && grid.SelectedItem == selected, "A stale match replaced the current result.");
            find.Clear();

            var slot = new DataGridTextColumn { Binding = new Binding("Index") };
            var model = new DataGridTextColumn { Binding = new Binding("Value.Index") };
            grid.Columns.Add(slot);
            grid.Columns.Add(model);
            Check(grid.Sort(model), "A colliding model property must still sort.");
            await Until(() => rows.Query.SortMember == "Index" && Selected() == 2, "Sort lost a colliding model key.");
            Check(model.SortDirection == ListSortDirection.Ascending && slot.SortDirection is null,
                "A provider sort arrow appeared on row numbers.");
            Check(grid.Sort(slot) && !rows.IsRefreshing && slot.SortDirection is null &&
                model.SortDirection == ListSortDirection.Ascending, "Slot state must not sort the model.");
            grid.Columns.Remove(slot);
            grid.Columns.Remove(model);

            Check(grid.CanUserSortColumns && column.CanUserSort && grid.Sort(column), "Provider did not intercept header sorting.");
            await Until(() => rows.Query.SortMember == "Name" && Selected() == 2, "Ascending sort lost selection.");
            Check(column.SortDirection == ListSortDirection.Ascending, "The active provider sort arrow is missing.");
            Check(grid.Sort(column), "Provider did not intercept the second header sort.");
            await Until(() => grid.SelectedIndex == Count - 3 && Selected() == 2, "Descending sort failed to relocate the selected key.");
            Check(column.SortDirection == ListSortDirection.Descending && ReferenceEquals(grid.SelectedItem, selection.Content) &&
                BindingOperations.IsDataBound(grid, DataGrid.SelectedItemProperty), "Restoring a key replaced the application's binding.");
            search.Text = "three";
            await Until(() => rows.Count == 3 && grid.SelectedIndex == 0 && Selected() == 2,
                "A smaller result lost the key selected beyond its end.");
            search.Clear();
            await Until(() => rows.Count == Count && grid.SelectedIndex == Count - 3 && Selected() == 2,
                "Clearing a filter did not restore the selected key.");
            await Paging.SortAsync(grid, "Value.Name", ListSortDirection.Ascending);
            Check(grid.SelectedIndex == 2 && Selected() == 2, "Programmatic sorting must await selection restoration.");
            await Paging.RefreshAsync(grid);
            Check(Selected() == 2 && !staleSelection, "Reload lost the selected key or left WPF searching for a retired row.");

            search.Text = "slow";
            await provider.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            search.Text = "three";
            await Until(() => rows.Count == 3 && Selected() == 2, "A slow search blocked a replacement query.");
            provider.ReleaseRead.TrySetResult();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(rows.Query.Search == "three" && rows.Query.SortMember == "Name", "A stale query won or the filter discarded sorting.");
            search.Text = "moving";
            await provider.LocateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            grid.SetCurrentValue(DataGrid.SelectedItemProperty, rows[4]);
            provider.ReleaseLocate.TrySetResult();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Selected() == 4, "A delayed key lookup replaced a newer selection.");
            int selectionChanges = 0;
            void OnSelection(object sender, SelectionChangedEventArgs args)
            {
                if (args.OriginalSource == grid) selectionChanges++;
            }
            grid.SelectionChanged += OnSelection;
            search.Text = "error";
            await Until(() => rows.Error != null, "The provider error was lost.");
            grid.SelectionChanged -= OnSelection;
            Check(selectionChanges == 0 && Selected() == 4 && rows.Count == Count, "A failed query disturbed the current selection.");
            search.Text = "shifted";
            await Until(() => rows.Query.Search == "shifted", "The recovered query did not commit.");
            await Paging.RefreshAsync(grid);
            Check(Selected() is null, "A row that moved between locating and loading stole selection.");
            search.Text = "none";
            await Until(() => rows.IsInitialized && rows.Count == 0, "The empty query did not commit.");
            Check(grid.SelectedItem is null && Paging.GetMatchIndex(grid) == -1, "An absent row survived an empty result.");

            search.Clear();
            grid.ItemsSource = replacement;
            await Until(() => replacement.Count == Count, "A replacement ItemsSource did not attach.");
            find.Text = "slow";
            await next.FindStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.Content = null;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            next.ReleaseFind.TrySetResult();
            find.Text = "loan";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Paging.GetMatchIndex(grid) == -1 && next.Finds == 1, "An unloaded grid continued processing provider replies.");
            window.Content = grid;
            await Until(() => Paging.GetMatchIndex(grid) == First, "A recycled grid failed to reattach.");
            Check(next.Finds == 2, "Reattaching installed duplicate handlers.");
            Paging.SetEnabled(grid, false);
            Check(Paging.GetMatchIndex(grid) == -1 && !grid.Sort(column) && !await Paging.FindAsync(grid) &&
                BindingOperations.IsDataBound(grid, Paging.SearchProperty) && BindingOperations.IsDataBound(grid, Paging.FindProperty),
                "Disabled paging retained an active handler or removed an application binding.");
            BindingOperations.ClearBinding(grid, Paging.SearchProperty);
            BindingOperations.ClearBinding(grid, Paging.FindProperty);
            await replacement.RefreshAsync(new GridQuery("three"));
            Paging.SetEnabled(grid, true);
            await Paging.SortAsync(grid, "Name", ListSortDirection.Descending);
            Check(replacement.Query.Search == "three" && replacement.Count == 3,
                "Sorting discarded a provider filter when no attached Search was supplied.");
            grid.SetCurrentValue(DataGrid.SelectedItemProperty, replacement[2]);
            await replacement.RefreshAsync(new GridQuery("three", "Name", ListSortDirection.Ascending));
            await Until(() => Selected() == 0 && grid.SelectedIndex == 0, "An external reload lost a selected zero key.");
            using var cancellation = new CancellationTokenSource();
            var sorting = Paging.SortAsync(grid, "Id", ListSortDirection.Descending, cancellation.Token);
            await next.LocateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try { await sorting; }
            catch (OperationCanceledException) { }
            await next.LocateCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            next.ReleaseLocate.TrySetResult();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(sorting.IsCanceled && Selected() is null, "A cancelled relocation rewrote selection.");
        }
        finally
        {
            ((INotifyCollectionChanged)rows).CollectionChanged -= BeforeReset;
            provider.Release();
            next.Release();
            window.Close();
            grid.ItemsSource = null;
        }
        // UI Automation can retain the last realized DataGridItem peers even
        // for a stock grid. Exercise the provider subscription independently.
        await replacement.RefreshAsync(new GridQuery("none"));
        var closed = ShowAndClose(replacement);
        LifetimeChecks.Collect();
        Check(!closed.TryGetTarget(out _), "A long-lived provider retained its closed grid.");
        GC.KeepAlive(replacement);
        await CheckSmallViewportCache();
        await CheckSaveAndSwitch(explicitKey: true, editDuringLookup: false);
        await CheckSaveAndSwitch(explicitKey: false, editDuringLookup: false);
        await CheckSaveAndSwitch(explicitKey: true, editDuringLookup: true);
    }

    private sealed class Draft
    {
        public string Name { get; set; } = "Loan 0";
    }

    private static async Task CheckSaveAndSwitch(bool explicitKey, bool editDuringLookup)
    {
        var provider = new Provider();
        using var rows = new PagedRows<Loan, int>(provider, loan => loan.Id, 128, 6);
        await rows.RefreshAsync();
        var selection = new ContentControl { Content = rows[0] };
        var grid = new DataGrid
        {
            ItemsSource = rows, AutoGenerateColumns = false, IsReadOnly = true, Height = 180,
            SelectionMode = DataGridSelectionMode.Single, IsSynchronizedWithCurrentItem = false,
            Columns = { new DataGridTextColumn { Binding = new Binding("Value.Name") } }
        };
        grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(ContentControl.Content))
        {
            Source = selection, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
        });
        var field = new Field { Bind = nameof(Draft.Name) };
        int saves = 0;
        var form = new Form
        {
            Edit = new Draft(), Children = { field }, ConfirmDiscard = true,
            SelectionPrompt = () => FormSelectionChoice.Save,
            SaveHandler = async (_, token) =>
            {
                if (++saves == 2)
                    await rows.RefreshAsync(new GridQuery("", "Name", ListSortDirection.Descending), token);
                return FormSaveResult.Saved();
            }
        };
        Form.SetGuardSelection(grid, form);
        if (explicitKey) Form.SetSelectionKeyPath(grid, "Value.Id");
        Paging.SetEnabled(grid, true);
        var window = new Window
        {
            Content = new StackPanel { Children = { grid, form } },
            Width = 440, Height = 320, ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = (TextBox)field.Editor!;
            editor.Text = "First change";
            grid.SelectedIndex = 1;
            await Until(() => form.SubmitCommand.CanExecute(null), "First guarded switch did not finish.");
            Check(saves == 1 && selection.Content == rows[1] && !form.IsDirty &&
                rows.CachedPageCount == 1 && provider.Reads == 1, "Saving to a loaded row scanned the paged view.");

            // Refreshing the collection finishes before the grid's original key is restored.
            // Hold either that restore or the subsequent lookup of the destination.
            provider.DelayKey = editDuringLookup ? 2 : 1;
            editor.Text = "Second change";
            grid.SelectedIndex = 2;
            await provider.LocateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (editDuringLookup) editor.Text = "Newer draft";
            provider.ReleaseLocate.TrySetResult();
            await Until(() => form.SubmitCommand.CanExecute(null), "Refreshed guarded switch did not finish.");
            if (editDuringLookup)
                Check(grid.SelectedIndex == Count - 2 && editor.Text == "Newer draft" && form.IsDirty,
                    "A delayed destination overwrote a newer edit.");
            else
            {
                Check(grid.SelectedIndex == Count - 3 && grid.SelectedItem == selection.Content &&
                    selection.Content is PagedRow<Loan> { Value.Id: 2 } && !form.IsDirty,
                    "Saving must locate the destination by key when it moves to an unloaded page.");
                await Until(() => grid.ItemContainerGenerator.ContainerFromIndex(Count - 3) is DataGridRow { IsSelected: true },
                    "A relocated selection stayed outside the viewport.");
            }
            Check(saves == 2 && provider.Reads <= 4, "The refreshed switch repeated the write or read unrelated pages.");
        }
        finally
        {
            provider.Release();
            form.ConfirmDiscard = false;
            window.Close();
            grid.ItemsSource = null;
        }
    }

    private static async Task CheckSmallViewportCache()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Loan, int>(provider, loan => loan.Id, pageSize: 4, cachePages: 1);
        await rows.RefreshAsync();
        var grid = new DataGrid { ItemsSource = rows, AutoGenerateColumns = false, RowHeight = 20, IsReadOnly = true };
        grid.Columns.Add(new DataGridTextColumn { Binding = new Binding("Value.Name") });
        Paging.SetEnabled(grid, true);
        var window = new Window { Content = grid, Width = 340, Height = 260, ShowInTaskbar = false, ShowActivated = false };
        bool Ready(int target)
        {
            if (grid.ItemContainerGenerator.ContainerFromIndex(target) is null) return false;
            int realized = 0;
            for (int i = Math.Max(0, target - 16); i <= target + 16; i++)
            {
                if (grid.ItemContainerGenerator.ContainerFromIndex(i) is not DataGridRow row) continue;
                if (row.Item is not PagedRow<Loan> item || item.Value?.Id != i) return false;
                realized++;
            }
            return realized > 4;
        }
        try
        {
            window.Show();
            await Until(() => Ready(0), "A viewport larger than the page cache contained blank rows.");
            grid.ScrollIntoView(rows[90_000]);
            await Until(() => Ready(90_000), "Recycled rows missed their values after a distant jump.");
            Check(rows.CachedPageCount == 1 && provider.Reads < 40, "Viewport recovery exceeded bounded provider demand.");
        }
        finally
        {
            window.Close();
            grid.ItemsSource = null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<DataGrid> ShowAndClose(PagedRows<Loan, int> source)
    {
        var grid = new DataGrid { ItemsSource = source, IsReadOnly = true, AutoGenerateColumns = false };
        Paging.SetEnabled(grid, true);
        var window = new Window { Content = grid, Width = 300, Height = 180, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        Check(grid.IsLoaded, "The provider lifetime probe did not mount.");
        window.Close();
        return new(grid);
    }

    private static async Task Until(Func<bool> condition, string failure)
    {
        var started = Stopwatch.StartNew();
        while (!condition())
        {
            if (started.Elapsed > TimeSpan.FromSeconds(5)) throw new InvalidOperationException(failure);
            await Task.Delay(10);
        }
    }

    private static void Check(bool result, string failure)
    {
        if (!result) throw new InvalidOperationException(failure);
    }
}
