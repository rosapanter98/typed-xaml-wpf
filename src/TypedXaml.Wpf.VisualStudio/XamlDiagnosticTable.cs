using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.TableManager;
using Microsoft.VisualStudio.Text;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(XamlDiagnosticTable))]
[PartCreationPolicy(CreationPolicy.Shared)]
internal sealed class XamlDiagnosticTable : ITableDataSource, IDisposable
{
    private static readonly ImmutableArray<string> Columns = ImmutableArray.Create(
        StandardTableKeyNames.ErrorCode, StandardTableKeyNames.Text, StandardTableKeyNames.ErrorSeverity,
        StandardTableKeyNames.DocumentName, StandardTableKeyNames.Line, StandardTableKeyNames.Column,
        StandardTableKeyNames.ErrorSource);

    private readonly ITableManager manager;
    private readonly object gate = new();
    private readonly Dictionary<ITextBuffer, Snapshot> snapshots = new();
    private readonly List<Subscription> subscriptions = new();
    private int version;
    private bool disposed;

    [ImportingConstructor]
    public XamlDiagnosticTable(ITableManagerProvider tables)
    {
        manager = tables.GetTableManager(StandardTables.ErrorsTable);
        manager.AddSource(this, Columns);
    }

    public string Identifier => "TypedXaml.Wpf.VisualStudio.XamlDiagnostics";
    public string SourceTypeIdentifier => StandardTableDataSources.ErrorTableDataSource;
    public string DisplayName => "Typed XAML for WPF";

    internal void Publish(ITextBuffer buffer, string filePath, ImmutableArray<XamlEditorDiagnostic> diagnostics)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var rows = ImmutableArray.CreateBuilder<Row>();
        if (!diagnostics.IsDefaultOrEmpty)
        {
            foreach (var result in diagnostics)
            {
                var diagnostic = result.Diagnostic;
                if (diagnostic.IsSuppressed || diagnostic.Severity == DiagnosticSeverity.Hidden) continue;
                var location = diagnostic.Location.GetLineSpan();
                if (!location.IsValid ||
                    !XamlEditorDiagnostics.PathsEqual(location.Path, filePath))
                    continue;

                var severity = diagnostic.Severity switch
                {
                    DiagnosticSeverity.Error => __VSERRORCATEGORY.EC_ERROR,
                    DiagnosticSeverity.Warning => __VSERRORCATEGORY.EC_WARNING,
                    _ => __VSERRORCATEGORY.EC_MESSAGE
                };
                rows.Add(new Row(diagnostic.Id, result.Message, severity,
                    location.StartLinePosition.Line, location.StartLinePosition.Character, diagnostic.Descriptor.HelpLinkUri));
            }
        }

        if (rows.Count == 0)
        {
            Remove(buffer);
            return;
        }

        var entries = rows.Distinct().OrderBy(row => row.Line).ThenBy(row => row.Column)
            .ThenBy(row => row.Code, StringComparer.Ordinal).ThenBy(row => row.Text, StringComparer.Ordinal)
            .ThenBy(row => row.Severity).ToImmutableArray();
        Snapshot? prior;
        Snapshot snapshot;
        Subscription[] targets;
        lock (gate)
        {
            if (disposed) return;
            snapshots.TryGetValue(buffer, out prior);
            if (prior is not null && string.Equals(prior.FilePath, filePath, StringComparison.OrdinalIgnoreCase) &&
                prior.Entries.SequenceEqual(entries))
                return;

            snapshot = new Snapshot(++version, filePath, entries);
            snapshots[buffer] = snapshot;
            targets = subscriptions.ToArray();
        }
        foreach (var subscription in targets)
        {
            lock (subscription.DeliveryGate)
            {
                if (prior is null) subscription.Sink.AddSnapshot(snapshot, false);
                else subscription.Sink.ReplaceSnapshot(prior, snapshot);
            }
        }
    }

    internal void Remove(ITextBuffer buffer)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Snapshot? snapshot;
        Subscription[] targets;
        lock (gate)
        {
            if (!snapshots.TryGetValue(buffer, out snapshot)) return;
            snapshots.Remove(buffer);
            targets = subscriptions.ToArray();
        }
        foreach (var subscription in targets)
        {
            lock (subscription.DeliveryGate)
                subscription.Sink.RemoveSnapshot(snapshot);
        }
    }

    public IDisposable Subscribe(ITableDataSink sink)
    {
        var subscription = new Subscription(this, sink);
        lock (subscription.DeliveryGate)
        {
            Snapshot[] initial;
            lock (gate)
            {
                if (disposed) return subscription;
                subscriptions.Add(subscription);
                initial = snapshots.Values.ToArray();
            }
            foreach (var snapshot in initial)
                sink.AddSnapshot(snapshot, false);
            sink.IsStable = true;
        }
        return subscription;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            snapshots.Clear();
            subscriptions.Clear();
        }

        manager.RemoveSource(this);
    }

    private sealed class Subscription(XamlDiagnosticTable owner, ITableDataSink sink) : IDisposable
    {
        internal object DeliveryGate { get; } = new();
        internal ITableDataSink Sink { get; } = sink;

        public void Dispose()
        {
            lock (owner.gate)
                owner.subscriptions.Remove(this);
        }
    }

    private readonly struct Row(string code, string text, __VSERRORCATEGORY severity, int line, int column, string helpLink)
    {
        internal string Code { get; } = code;
        internal string Text { get; } = text;
        internal __VSERRORCATEGORY Severity { get; } = severity;
        internal int Line { get; } = line;
        internal int Column { get; } = column;
        internal string HelpLink { get; } = helpLink;
    }

    private sealed class Snapshot(int version, string filePath, ImmutableArray<Row> entries) : ITableEntriesSnapshot
    {
        internal string FilePath { get; } = filePath;
        internal ImmutableArray<Row> Entries { get; } = entries;

        public int Count => Entries.Length;
        public int VersionNumber { get; } = version;

        public bool TryGetValue(int index, string keyName, out object? content)
        {
            content = null;
            if ((uint)index >= (uint)Count) return false;

            var entry = Entries[index];
            content = keyName switch
            {
                StandardTableKeyNames.ErrorCode => entry.Code,
                StandardTableKeyNames.HelpLink => string.IsNullOrEmpty(entry.HelpLink) ? null : entry.HelpLink,
                StandardTableKeyNames.Text => entry.Text,
                StandardTableKeyNames.ErrorSeverity => entry.Severity,
                StandardTableKeyNames.DocumentName => FilePath,
                StandardTableKeyNames.Line => entry.Line,
                StandardTableKeyNames.Column => entry.Column,
                StandardTableKeyNames.ErrorSource => ErrorSource.Other,
                _ => null
            };
            return content is not null;
        }

        public int IndexOf(int currentIndex, ITableEntriesSnapshot newSnapshot)
            => (uint)currentIndex < (uint)Count && newSnapshot is Snapshot next &&
               string.Equals(FilePath, next.FilePath, StringComparison.OrdinalIgnoreCase)
                ? next.Entries.IndexOf(Entries[currentIndex])
                : -1;

        public void StartCaching() { }
        public void StopCaching() { }
        public void Dispose() { }
    }
}
