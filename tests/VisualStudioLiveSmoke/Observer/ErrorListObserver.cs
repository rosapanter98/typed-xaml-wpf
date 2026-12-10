using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Shell.TableManager;

namespace TypedXaml.VisualStudioLiveSmoke;

internal sealed class ErrorListObserver : ITableDataSink, IDisposable
{
    private readonly object gate = new();
    private readonly HashSet<ITableEntriesSnapshot> snapshots = new();
    private readonly IDisposable subscription;

    internal ErrorListObserver(ITableDataSource source) => subscription = source.Subscribe(this);

    public bool IsStable { get; set; }

    internal IEnumerable<Row> Find(string path, string code)
    {
        ITableEntriesSnapshot[] current;
        lock (gate) current = snapshots.ToArray();
        foreach (var snapshot in current)
            for (var index = 0; index < snapshot.Count; index++)
                if (Value(snapshot, index, StandardTableKeyNames.ErrorCode) == code &&
                    DiagnosticsObserver.PathsEqual(Value(snapshot, index, StandardTableKeyNames.DocumentName), path) &&
                    int.TryParse(Value(snapshot, index, StandardTableKeyNames.Line), out var line) &&
                    int.TryParse(Value(snapshot, index, StandardTableKeyNames.Column), out var column))
                    yield return new Row(line, column, Value(snapshot, index, StandardTableKeyNames.ErrorSeverity),
                        Value(snapshot, index, StandardTableKeyNames.Text),
                        snapshot.TryGetValue(index, StandardTableKeyNames.HelpLink, out var helpLink) &&
                        helpLink is string url ? url : "");
    }

    internal sealed class Row(int line, int column, string severity, string message, string helpLink)
    {
        internal int Line { get; } = line;
        internal int Column { get; } = column;
        internal string Severity { get; } = severity;
        internal string Message { get; } = message;
        internal string HelpLink { get; } = helpLink;
    }

    private static string Value(ITableEntriesSnapshot snapshot, int index, string key) =>
        snapshot.TryGetValue(index, key, out var result) ? Convert.ToString(result) ?? "" : "";

    public void AddSnapshot(ITableEntriesSnapshot snapshot, bool clear)
    {
        lock (gate)
        {
            if (clear) snapshots.Clear();
            snapshots.Add(snapshot);
        }
    }

    public void ReplaceSnapshot(ITableEntriesSnapshot oldSnapshot, ITableEntriesSnapshot newSnapshot)
    {
        lock (gate)
        {
            snapshots.Remove(oldSnapshot);
            snapshots.Add(newSnapshot);
        }
    }

    public void RemoveSnapshot(ITableEntriesSnapshot snapshot)
    {
        lock (gate) snapshots.Remove(snapshot);
    }

    public void RemoveAllSnapshots()
    {
        lock (gate) snapshots.Clear();
    }

    // The product diagnostic source publishes immutable snapshots.
    public void AddEntries(IReadOnlyList<ITableEntry> entries, bool clear) { }
    public void RemoveEntries(IReadOnlyList<ITableEntry> entries) { }
    public void ReplaceEntries(IReadOnlyList<ITableEntry> oldEntries, IReadOnlyList<ITableEntry> newEntries) { }
    public void RemoveAllEntries() { }
    public void AddFactory(ITableEntriesSnapshotFactory factory, bool clear) { }
    public void RemoveFactory(ITableEntriesSnapshotFactory factory) { }
    public void ReplaceFactory(ITableEntriesSnapshotFactory oldFactory, ITableEntriesSnapshotFactory newFactory) { }
    public void RemoveAllFactories() { }
    public void FactorySnapshotChanged(ITableEntriesSnapshotFactory factory) { }

    public void Dispose() => subscription.Dispose();
}
