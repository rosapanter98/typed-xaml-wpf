using System.Text;

namespace XamlToCSharpGenerator.WPF.Emission;

internal static class CollectionCountSignalEmitter
{
    internal const string HelperName = "__WXSG_CollectionCountSignal";

    internal static void EmitHelpers(StringBuilder builder, string indent)
    {
        foreach (var line in """
            private sealed class __WXSG_CollectionCountSignal : global::System.ComponentModel.INotifyPropertyChanged
            {
                private static readonly __WXSG_CollectionCountSignal Inert = new __WXSG_CollectionCountSignal(null);
                private static readonly global::System.ComponentModel.PropertyChangedEventArgs VersionChanged =
                    new global::System.ComponentModel.PropertyChangedEventArgs(nameof(Version));

                // WPF weak-event tables belong to the subscribing thread.
                [global::System.ThreadStatic]
                private static global::System.Runtime.CompilerServices.ConditionalWeakTable<
                    global::System.Collections.Specialized.INotifyCollectionChanged, __WXSG_CollectionCountSignal> signals;

                private readonly global::System.WeakReference<global::System.Collections.Specialized.INotifyCollectionChanged> source;
                private global::System.ComponentModel.PropertyChangedEventHandler listeners;
                private long version;

                private __WXSG_CollectionCountSignal(global::System.Collections.Specialized.INotifyCollectionChanged collection)
                {
                    if (collection is not null)
                        source = new global::System.WeakReference<global::System.Collections.Specialized.INotifyCollectionChanged>(collection);
                }

                internal static __WXSG_CollectionCountSignal For(object candidate)
                {
                    if (candidate is not global::System.Collections.Specialized.INotifyCollectionChanged collection)
                        return Inert;

                    signals ??= new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Collections.Specialized.INotifyCollectionChanged, __WXSG_CollectionCountSignal>();
                    return signals.GetValue(collection, key => new __WXSG_CollectionCountSignal(key));
                }

                public long Version => global::System.Threading.Interlocked.Read(ref version);

                public event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged
                {
                    add
                    {
                        if (value is null || source is null || !source.TryGetTarget(out var collection)) return;

                        var previous = listeners;
                        if (previous is null)
                            global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(collection, OnCollectionChanged);
                        global::System.Threading.Volatile.Write(ref listeners, previous + value);
                    }
                    remove
                    {
                        var previous = listeners;
                        if (previous is null || value is null) return;

                        var remaining = previous - value;
                        global::System.Threading.Volatile.Write(ref listeners, remaining);
                        if (remaining is null && source.TryGetTarget(out var collection))
                            global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(collection, OnCollectionChanged);
                    }
                }

                private void OnCollectionChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    global::System.Threading.Interlocked.Increment(ref version);
                    global::System.Threading.Volatile.Read(ref listeners)?.Invoke(this, VersionChanged);
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
