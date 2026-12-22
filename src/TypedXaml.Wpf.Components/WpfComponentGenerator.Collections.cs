using System.Text;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private sealed class CollectionFeatures
    {
        public bool Batch;
        public bool Items;
    }

    // One weak listener per distinct row. Item equality is a domain concern:
    // equal instances can raise different events, and one row may occur twice.
    private const string ItemsSource = Header + """
        namespace TypedXaml.Wpf
        {
            using global::System;
            using global::System.Collections;
            using global::System.Collections.Generic;
            using global::System.Collections.Specialized;
            using global::System.ComponentModel;

            internal sealed class __TxItems
            {
                private sealed class Identity : IEqualityComparer<INotifyPropertyChanged>
                {
                    public bool Equals(INotifyPropertyChanged? x, INotifyPropertyChanged? y) => ReferenceEquals(x, y);
                    public int GetHashCode(INotifyPropertyChanged item) => global::System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item);
                }

                // Each row forwards directly to one weak owner. WPF's weak manager
                // only removes abandoned subscriptions, including silent rows.
                private sealed class Link
                {
                    internal readonly INotifyPropertyChanged Row;
                    internal int Count = 1;
                    private readonly WeakReference<__TxItems> _owner;

                    internal Link(INotifyPropertyChanged row, WeakReference<__TxItems> owner)
                    {
                        Row = row;
                        _owner = owner;
                    }

                    internal void Forward(object? sender, PropertyChangedEventArgs args)
                    {
                        if (Count != 0 && _owner.TryGetTarget(out var target))
                            target._changed(args.PropertyName ?? string.Empty);
                    }
                }

                private sealed class Cleanup : global::System.Windows.WeakEventManager
                {
                    internal static Cleanup Current
                    {
                        get
                        {
                            if (GetCurrentManager(typeof(Cleanup)) is Cleanup manager) return manager;
                            manager = new Cleanup();
                            SetCurrentManager(typeof(Cleanup), manager);
                            return manager;
                        }
                    }

                    internal void Add(Link link, Delegate callback) => ProtectedAddHandler(link, callback);
                    internal void Remove(Link link, Delegate callback)
                    {
                        link.Count = 0;
                        ProtectedRemoveHandler(link, callback);
                    }
                    protected override void StartListening(object source)
                    {
                        var link = (Link)source;
                        link.Row.PropertyChanged += link.Forward;
                    }
                    protected override void StopListening(object source)
                    {
                        var link = (Link)source;
                        link.Row.PropertyChanged -= link.Forward;
                    }
                }

                private readonly Dictionary<INotifyPropertyChanged, Link> _links = new(new Identity());
                private readonly WeakReference<__TxItems> _self;
                private readonly Action<string> _changed;
                private IEnumerable? _source;

                internal __TxItems(Action<string> changed)
                {
                    _changed = changed;
                    _self = new WeakReference<__TxItems>(this);
                }

                internal void Reset(IEnumerable? source)
                {
                    foreach (var link in _links.Values) Cleanup.Current.Remove(link, _changed);
                    _links.Clear();
                    _source = source;
                    if (source != null) Add(source);
                }

                internal void Update(NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action == NotifyCollectionChangedAction.Move) return;
                    if (e.Action == NotifyCollectionChangedAction.Reset) { Reset(_source); return; }
                    if (e.OldItems != null)
                        foreach (var value in e.OldItems)
                        {
                            if (value is not INotifyPropertyChanged item || !_links.TryGetValue(item, out var link)) continue;
                            if (--link.Count != 0) continue;
                            _links.Remove(item);
                            Cleanup.Current.Remove(link, _changed);
                        }
                    if (e.NewItems != null) Add(e.NewItems);
                }

                private void Add(IEnumerable items)
                {
                    foreach (var value in items)
                    {
                        if (value is not INotifyPropertyChanged item) continue;
                        if (_links.TryGetValue(item, out var link)) link.Count++;
                        else
                        {
                            link = new Link(item, _self);
                            _links.Add(item, link);
                            Cleanup.Current.Add(link, _changed);
                        }
                    }
                }
            }
        }
        """;

    // A null key represents membership changes. An empty key means all item
    // properties changed. Queue keys, not delegates, and flush once per target.
    private const string BatchSource = Header + """
        namespace TypedXaml.Wpf
        {
            using global::System;
            using global::System.Collections.Generic;

            internal sealed class __TxBatch
            {
                private readonly Action<string?, HashSet<string?>?> _flush;
                private string? _first;
                private bool _pending;
                private HashSet<string?>? _keys;
                private int _depth;

                internal __TxBatch(Action<string?, HashSet<string?>?> flush) => _flush = flush;
                internal IDisposable Begin() { _depth++; return new Scope(this); }
                internal void Discard() { _pending = false; _first = null; _keys = null; }
                internal bool Queue(string? key)
                {
                    if (_depth == 0) return false;
                    if (!_pending || key is null)
                    {
                        _pending = true;
                        _first = key;
                        _keys = null;
                    }
                    else if (_first != null && key != _first)
                        (_keys ??= new HashSet<string?> { _first }).Add(key);
                    return true;
                }

                private void End()
                {
                    if (--_depth != 0 || !_pending) return;
                    var first = _first;
                    var keys = _keys;
                    Discard();
                    _flush(first, keys);
                }

                private sealed class Scope : IDisposable
                {
                    private __TxBatch? _owner;
                    internal Scope(__TxBatch owner) => _owner = owner;
                    public void Dispose()
                    {
                        var owner = _owner;
                        _owner = null;
                        owner?.End();
                    }
                }
            }
        }
        """;

    private static void EmitCollectionHandler(StringBuilder sb, string name, string member, bool batch,
        Dictionary<string, HashSet<string>> itemMembers,
        Dictionary<string, List<string>> dependents, Dictionary<string, List<CommandInfo>> commands)
    {
        itemMembers.TryGetValue(name, out var items);
        var enhanced = batch || items != null;
        if (batch)
        {
            sb.AppendLine($"    private global::TypedXaml.Wpf.__TxBatch? __batch{name};");
            sb.AppendLine($"    public global::System.IDisposable Defer{name}Notifications() =>");
            sb.AppendLine($"        (__batch{name} ??= new global::TypedXaml.Wpf.__TxBatch(__Publish{name})).Begin();");
        }
        if (items != null)
            sb.AppendLine($"    private global::TypedXaml.Wpf.__TxItems? __items{name};");

        sb.AppendLine($"    private void __On{name}CollectionChanged(object? sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs e)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if (!global::System.Object.ReferenceEquals(sender, this.@{member}) && sender is global::System.Collections.Specialized.INotifyCollectionChanged) return;");
        if (items != null) sb.AppendLine($"        __items{name}?.Update(e);");
        if (enhanced)
        {
            sb.AppendLine($"        __Publish{name}(null);");
            sb.AppendLine("    }");
            sb.AppendLine($"    private void __Publish{name}(string? key, global::System.Collections.Generic.HashSet<string?>? keys = null)");
            sb.AppendLine("    {");
            if (batch) sb.AppendLine($"        if (keys is null && __batch{name}?.Queue(key) == true) return;");
            if (items != null)
                sb.AppendLine("        bool Affects(string member) => key == member || keys?.Contains(member) == true;");
        }
        foreach (var prop in dependents[name])
            Notify(p => dependents[p].Contains(prop), $"OnPropertyChanged(nameof(@{prop}));");
        foreach (var cmd in commands[name])
            Notify(p => commands[p].Contains(cmd), $"__cmd_{cmd.PropertyName}?.RaiseCanExecuteChanged();");
        sb.AppendLine("    }");

        void Notify(Func<string, bool> matches, string call)
        {
            sb.Append("        ");
            if (items != null)
            {
                sb.Append("if (key is null");
                var names = items.Where(i => matches(name + "[]." + i)).ToArray();
                if (names.Length != 0) sb.Append(" || Affects(\"\")");
                foreach (var item in names) sb.Append($" || Affects(\"{item}\")");
                sb.Append(") ");
            }
            sb.AppendLine(call);
        }
    }
}
