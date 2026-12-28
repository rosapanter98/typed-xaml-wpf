namespace TypedXaml.Wpf.Core.Emission;

// Nested in the generated column/trigger class. Keep this compatible with C# 7.3.
internal static class WpfPropertyLinkEmitter
{
    internal static string Emit(string indent, string targetType) =>
        indent + Source(targetType).Replace("\n", "\n" + indent);

    private static string Source(string targetType) => $$"""
        // One reusable link per observed path position. Each link knows only
        // its own model. The links share a weak target, never a model or a
        // subscription, so a retained child cannot keep an old parent alive.
        private sealed class PropertyLink
        {
            private readonly Cleanup cleanup = Cleanup.Current;
            private readonly global::System.WeakReference<{{targetType}}> target;
            private readonly global::System.ComponentModel.PropertyChangedEventHandler forward;
            private global::System.ComponentModel.INotifyPropertyChanged source;
            private int attachmentId;
            private bool purged;

            internal PropertyLink(global::System.WeakReference<{{targetType}}> target)
            {
                this.target = target;
                forward = Forward;
                cleanup.Track(this);
            }

            internal void Attach(global::System.ComponentModel.INotifyPropertyChanged next)
            {
                var id = ++attachmentId;
                source = next;
                var added = false;
                try
                {
                    next.PropertyChanged += forward;
                    added = true;
                }
                finally
                {
                    if (!added && attachmentId == id) source = null;
                }
                // A custom add accessor can synchronously replace or detach the row.
                if (attachmentId != id) next.PropertyChanged -= forward;
            }

            internal void Detach()
            {
                attachmentId++;
                var previous = source;
                source = null;
                if (previous != null) previous.PropertyChanged -= forward;
            }

            private void Forward(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (target.TryGetTarget(out var owner)) owner.OnSourcePropertyChanged(sender, args);
                else cleanup.RequestSweep(); // A worker must not call a UI-only remove accessor.
            }

            // Forward directly while live. Let WPF detach abandoned listeners
            // even if their controls never loaded and their models stay silent.
            private sealed class Cleanup : global::System.Windows.WeakEventManager
            {
                private global::System.Collections.Generic.List<PropertyLink> pendingRemovals;
                private bool removalScheduled;

                internal static Cleanup Current
                {
                    get
                    {
                        if (GetCurrentManager(typeof(Cleanup)) is Cleanup existing) return existing;
                        var manager = new Cleanup();
                        SetCurrentManager(typeof(Cleanup), manager);
                        return manager;
                    }
                }

                internal void Track(PropertyLink link)
                {
                    // WPF holds the key weakly. This link has a single target,
                    // so there is no need for another listener list per hop.
                    using (WriteLock)
                    {
                        this[link] = this;
                        ScheduleCleanup();
                    }
                }

                protected override bool Purge(object source, object data, bool purgeAll)
                {
                    var link = source as PropertyLink;
                    if (link == null) return true;
                    // Process teardown can purge the table on a different
                    // thread after the owning dispatcher has stopped pumping.
                    // Never run application remove accessors on that thread.
                    if (purgeAll && Dispatcher?.CheckAccess() != true) return true;
                    if (purgeAll) ClearPendingRemovals();
                    else if (link.purged || link.target.TryGetTarget(out _)) return false;
                    link.purged = true;
                    if (!purgeAll)
                    {
                        // WPF issue #6452: mutating WeakEventTable._dataTable inside Purge
                        // throws InvalidOperationException when EnableWeakEventMemoryImprovements is enabled.
                        if (global::System.AppContext.TryGetSwitch("Switch.MS.Internal.EnableWeakEventMemoryImprovements", out var enabled) && enabled)
                            ScheduleRemove(link);
                        else
                            Remove(link);
                    }
                    StopListening(link);
                    return true;
                }

                private void ScheduleRemove(PropertyLink link)
                {
                    var dispatcher = Dispatcher;
                    if (dispatcher == null || dispatcher.HasShutdownStarted) return;
                    if (pendingRemovals == null) pendingRemovals = new global::System.Collections.Generic.List<PropertyLink>();
                    pendingRemovals.Add(link);
                    if (removalScheduled) return;
                    removalScheduled = true;
                    global::System.Windows.Threading.DispatcherOperation op;
                    try
                    {
                        op = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.ContextIdle,
                            new global::System.Action(FlushRemovals));
                    }
                    catch
                    {
                        ClearPendingRemovals();
                        throw;
                    }
                    op.Aborted += (_, __) => ClearPendingRemovals();
                    if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                        ClearPendingRemovals();
                }

                private void ClearPendingRemovals()
                {
                    removalScheduled = false;
                    pendingRemovals?.Clear();
                }

                private void FlushRemovals()
                {
                    removalScheduled = false;
                    if (pendingRemovals == null || pendingRemovals.Count == 0) return;
                    try
                    {
                        using (WriteLock)
                        {
                            for (var i = 0; i < pendingRemovals.Count; i++)
                                Remove(pendingRemovals[i]);
                        }
                    }
                    finally
                    {
                        pendingRemovals.Clear();
                    }
                }

                internal void RequestSweep() => ScheduleCleanup();
                protected override void StartListening(object link) { }
                protected override void StopListening(object link) => ((PropertyLink)link).Detach();
            }
        }
        """;
}
