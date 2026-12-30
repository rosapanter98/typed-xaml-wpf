using System.ComponentModel;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>Publication and delivery counts for a latest-only snapshot feed.</summary>
/// <param name="Published">Snapshots accepted after the initial value.</param>
/// <param name="Delivered">Snapshots made current on the dispatcher.</param>
/// <param name="Superseded">Pending snapshots replaced by newer publications.</param>
/// <param name="DispatcherPosts">Dispatcher deliveries requested, including canceled ones.</param>
/// <param name="Discarded">Pending snapshots dropped on close or repeated dispatcher cancellation.</param>
public readonly record struct LatestSnapshotStatistics(
    long Published, long Delivered, long Superseded, long DispatcherPosts, long Discarded);

/// <summary>Delivers the newest immutable snapshot on a WPF dispatcher.</summary>
/// <remarks>
/// Publish whole, immutable reference values from any thread. Intermediate values can be
/// skipped. Use this for live displays, never for edits, commands or event streams.
/// A publication made during a notification waits until that notification has finished,
/// even if a handler runs a nested dispatcher loop.
/// </remarks>
public sealed class LatestSnapshot<T> : INotifyPropertyChanged, IDisposable where T : class
{
    private static readonly PropertyChangedEventArgs CurrentChanged = new(nameof(Current));
    private static readonly PropertyChangedEventArgs RevisionChanged = new(nameof(Revision));
    private readonly Dispatcher dispatcher;
    private readonly object gate = new();
    private T current;
    private long revision;
    private PropertyChangedEventHandler? changed;
    private T? pending;
    private Delivery? delivery;
    private long published, delivered, superseded, posts, discarded;
    private bool disposed;

    /// <summary>Starts at revision zero. The default dispatcher belongs to the constructing thread.</summary>
    public LatestSnapshot(T initial, Dispatcher? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(initial);
        this.dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        ObjectDisposedException.ThrowIf(this.dispatcher.HasShutdownStarted, this);
        current = initial;
    }

    /// <summary>The last delivered snapshot, read on the owning dispatcher.</summary>
    public T Current
    {
        get { dispatcher.VerifyAccess(); return current; }
    }

    /// <summary>The publication number belonging to Current, read on the owning dispatcher.</summary>
    public long Revision
    {
        get { dispatcher.VerifyAccess(); return revision; }
    }

    /// <summary>Raised for Current and Revision after each delivery on the owning dispatcher.</summary>
    public event PropertyChangedEventHandler? PropertyChanged
    {
        add { lock (gate) if (!disposed) changed += value; }
        remove { lock (gate) changed -= value; }
    }

    /// <summary>Queues a snapshot and returns its publication number. Concurrent calls are serialized by arrival.</summary>
    /// <exception cref="ObjectDisposedException">The feed is closed or its dispatcher is shutting down.</exception>
    public long Publish(T next)
    {
        ArgumentNullException.ThrowIfNull(next);
        long number;
        Delivery? request = null;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed || dispatcher.HasShutdownStarted, this);
            number = checked(++published);
            if (pending != null) superseded++;
            pending = next;
            if (delivery == null) request = Reserve();
        }
        if (request != null) Post(request);
        return number;
    }

    /// <summary>Returns coherent counts from any thread. At most one accepted snapshot is pending.</summary>
    public LatestSnapshotStatistics GetStatistics()
    {
        lock (gate) return new(published, delivered, superseded, posts, discarded);
    }

    private Delivery Reserve(int retries = 2)
    {
        posts++;
        return delivery = new Delivery(this, retries);
    }

    private void Post(Delivery request)
    {
        // Dispatcher hooks can reenter or pump before BeginInvoke returns.
        // Never post or cancel under the producer lock.
        DispatcherOperation operation;
        try
        {
            operation = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(request.Run));
        }
        catch
        {
            Close(request);
            throw;
        }

        operation.Aborted += request.Aborted;
        if (operation.Status == DispatcherOperationStatus.Aborted) Retry(request);
        lock (gate)
        {
            if (delivery == request)
            {
                request.Operation = operation;
                return;
            }
        }
        if (operation.Status == DispatcherOperationStatus.Pending) operation.Abort();
    }

    private void Retry(Delivery request)
    {
        if (dispatcher.HasShutdownStarted)
        {
            Close(request);
            return;
        }

        Delivery next;
        lock (gate)
        {
            // The event and the status check in Post can observe the same abort.
            if (delivery != request) return;
            if (request.Retries == 0)
            {
                // A dispatcher hook can cancel every post synchronously. Give up
                // on this snapshot, while leaving later publications possible.
                discarded++;
                pending = null;
                delivery = null;
                return;
            }
            next = Reserve(request.Retries - 1);
        }
        Post(next);
    }

    private void Deliver(Delivery request)
    {
        PropertyChangedEventHandler? handlers;
        lock (gate)
        {
            if (request != delivery) return;
            current = pending!;
            pending = null;
            revision = published;
            delivered++;
            handlers = changed;
        }

        try
        {
            handlers?.Invoke(this, CurrentChanged);
            // A Current listener can unbind the view or dispose this feed.
            Volatile.Read(ref changed)?.Invoke(this, RevisionChanged);
        }
        finally
        {
            // Keep the reservation through both notifications. Only now can
            // another callback advance Current, even if a producer raced us.
            Delivery? next = null;
            lock (gate)
            {
                if (delivery == request)
                {
                    delivery = null;
                    if (pending != null) next = Reserve();
                }
            }
            if (next != null) Post(next);
        }
    }

    /// <summary>Stops new publications, releases subscribers and discards any pending snapshot.
    /// A delivery already notifying its listeners may finish.</summary>
    public void Dispose() => Close(null);

    private void Close(Delivery? request)
    {
        DispatcherOperation? cancel;
        lock (gate)
        {
            if (disposed || request != null && request != delivery) return;
            disposed = true;
            changed = null;
            if (pending != null) discarded++;
            pending = null;
            cancel = delivery?.Operation;
            delivery = null;
        }
        if (cancel?.Status == DispatcherOperationStatus.Pending) cancel.Abort();
    }

    private sealed class Delivery(LatestSnapshot<T> owner, int retries)
    {
        internal readonly int Retries = retries;
        internal DispatcherOperation? Operation;
        internal void Run() => owner.Deliver(this);
        internal void Aborted(object? sender, EventArgs args) => owner.Retry(this);
    }
}
