using System.ComponentModel;

namespace TypedXaml.Wpf.Controls;

/// <summary>The search and ordering applied by a grid provider before paging.</summary>
public sealed record GridQuery(string Search = "", string? SortMember = null, ListSortDirection? SortDirection = null);

/// <summary>One contiguous range and the total number of rows matching the query.</summary>
public sealed record GridPage<T>(int TotalCount, IReadOnlyList<T> Items) where T : class;

/// <summary>
/// Provides a stable, uniquely keyed ordering for a read-only grid. Calls run on worker
/// threads and can overlap. Each call must use its own connection or equivalent state.
/// </summary>
public interface IGridPageSource<T, TKey> where T : class where TKey : notnull
{
    /// <summary>Return the requested range, shortened only at the end of the result set.</summary>
    ValueTask<GridPage<T>> ReadAsync(GridQuery query, int offset, int count, CancellationToken token);

    /// <summary>Find from the inclusive start index, wrapping once. Return null for no match.</summary>
    ValueTask<int?> FindAsync(GridQuery query, string text, int startIndex, bool backwards, CancellationToken token);

    /// <summary>Return the current index of a key in this query, or null when absent.</summary>
    ValueTask<int?> LocateAsync(GridQuery query, TKey key, CancellationToken token);
}

/// <summary>A stable grid item. Its value arrives when the containing page finishes loading.</summary>
public sealed class PagedRow<T> : INotifyPropertyChanged where T : class
{
    internal PagedRow(object revision, int index) => (Revision, Index) = (revision, index);
    internal object Revision { get; }
    internal object? Key { get; set; }
    public int Index { get; }
    public T? Value { get; private set; }
    public bool IsLoading { get; private set; }
    public Exception? Error { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(T? value, bool loading, Exception? error)
    {
        bool changed = !ReferenceEquals(Value, value), busy = loading != IsLoading, failed = !ReferenceEquals(Error, error);
        (Value, IsLoading, Error) = (value, loading, error);
        if (changed) PropertyChanged?.Invoke(this, new(nameof(Value)));
        if (busy) PropertyChanged?.Invoke(this, new(nameof(IsLoading)));
        if (failed) PropertyChanged?.Invoke(this, new(nameof(Error)));
    }
}

// The grid behavior can preserve a key through a query change without reflection.
internal interface IPagedRows
{
    GridQuery Query { get; }
    int Count { get; }
    bool IsInitialized { get; }
    bool IsRefreshing { get; }
    bool IsLoading { get; }
    Exception? Error { get; }
    event EventHandler? Refreshing;
    event EventHandler? Resetting;
    event EventHandler? Refreshed;
    Task RefreshAsync(GridQuery query, CancellationToken cancellationToken = default);
    Task<int?> FindAsync(string text, int startIndex, bool backwards, CancellationToken cancellationToken = default);
    Task<object?> LoadByKeyAsync(object key, CancellationToken cancellationToken = default);
    object? GetKey(object? row);
    bool HasKey(object? row, object key);
    int? GetMissedIndex(object? row);
    Task<object?> LoadAsync(int index, CancellationToken cancellationToken = default);
}
