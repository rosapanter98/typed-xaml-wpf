using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

internal static class ViewLifetimeProbe
{
    internal static void Run()
    {
        RunRoute("stock", static () => new StockLifetimeView(), bindingPath: "Name", collectionPath: "Rows");
        RunRoute("typed", static () => new TypedLifetimeView(), bindingPath: "(0)", collectionPath: "(0)");
    }

    private static void RunRoute(string route, Func<UserControl> createView, string bindingPath, string collectionPath)
    {
        var model = new ViewLifetimeModel("long-lived", "entry");
        var host = new ContentControl { DataContext = model };
        var removed = CreateAndRemoveView(host, createView, model, collectionPath, bindingPath);
        RequireCollected(route, "removed UserControl", removed);
        GC.KeepAlive(host);
        GC.KeepAlive(model);

        var (window, content) = OpenHiddenAndClose(createView, model, collectionPath, bindingPath);
        RequireCollected(route, "closed Window and its bound view", window, content);
        GC.KeepAlive(model);

        CheckContextSwap(route, createView, collectionPath, bindingPath);
        Console.WriteLine($"{route}: removed view and closed window collected; old property and collection handlers detached.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndRemoveView(ContentControl host, Func<UserControl> createView,
        ViewLifetimeModel model, string collectionPath, string bindingPath)
    {
        var view = createView();
        host.Content = view;
        RequireBound(view, model, collectionPath, bindingPath);
        host.Content = null;
        return new WeakReference(view);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Window, WeakReference View) OpenHiddenAndClose(Func<UserControl> createView,
        ViewLifetimeModel model, string collectionPath, string bindingPath)
    {
        var focused = Keyboard.FocusedElement;
        var view = createView();
        var window = new Window { Content = view, DataContext = model, ShowActivated = false };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            Require(handle != IntPtr.Zero && !window.IsVisible && !window.IsActive,
                "The lifetime probe needs a real, hidden, inactive Window.");
            RequireBound(view, model, collectionPath, bindingPath);
        }
        finally
        {
            window.Close();
        }

        Require(closed && ReferenceEquals(focused, Keyboard.FocusedElement),
            "The hidden window must close without changing keyboard focus.");
        return (new WeakReference(window), new WeakReference(view));
    }

    private static void CheckContextSwap(string route, Func<UserControl> createView, string collectionPath, string bindingPath)
    {
        var retired = new ViewLifetimeModel("retired", "old entry");
        var current = new ViewLifetimeModel("current", "new entry");
        var view = createView();
        var oldPropertyHandlers = retired.PropertySubscribers;
        var oldCollectionHandlers = retired.Rows.CollectionSubscribers;

        view.DataContext = retired;
        RequireBound(view, retired, collectionPath, bindingPath);
        Require(retired.PropertySubscribers > oldPropertyHandlers &&
                retired.Rows.CollectionSubscribers > oldCollectionHandlers,
            $"{route}: the test must observe real property and collection subscriptions before swapping.");

        view.DataContext = current;
        RequireBound(view, current, collectionPath, bindingPath);

        retired.Name = "stale update";
        retired.Rows.Add("stale entry");
        Pump();
        var caption = (TextBlock)view.FindName("Caption");
        var entries = (ItemsControl)view.FindName("EntryList");
        Require(caption.Text == "current" && entries.Items.Count == 1 && Equals(entries.Items[0], "new entry"),
            $"{route}: a retired source must not update the live view.");
        Require(retired.PropertySubscribers == oldPropertyHandlers &&
                retired.Rows.CollectionSubscribers == oldCollectionHandlers,
            $"{route}: source swap must retire old handlers. Property={retired.PropertySubscribers}, " +
            $"collection={retired.Rows.CollectionSubscribers}.");

        current.Name = "updated";
        current.Rows.Add("new notification");
        Pump();
        Require(caption.Text == "updated" && entries.Items.Count == 2 && Equals(entries.Items[1], "new notification"),
            $"{route}: the replacement source must still deliver property and collection updates.");
    }

    private static void RequireBound(UserControl view, ViewLifetimeModel model, string collectionPath, string bindingPath)
    {
        Pump();
        var caption = (TextBlock)view.FindName("Caption");
        var entries = (ItemsControl)view.FindName("EntryList");
        var captionBinding = BindingOperations.GetBinding(caption, TextBlock.TextProperty);
        var itemsBinding = BindingOperations.GetBinding(entries, ItemsControl.ItemsSourceProperty);
        Require(captionBinding?.Path.Path == bindingPath && caption.Text == model.Name &&
                itemsBinding?.Path.Path == collectionPath && ReferenceEquals(entries.ItemsSource, model.Rows) &&
                entries.Items.Count == 1,
            "The lifetime scenario must exercise working packaged BAML bindings.");
    }

    private static void RequireCollected(string route, string target, params WeakReference[] references)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (references.All(reference => !reference.IsAlive))
                return;
        }

        throw new InvalidOperationException($"{route}: the {target} was still retained with the model alive.");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public partial class StockLifetimeView : UserControl
{
    public StockLifetimeView() => InitializeComponent();
}

public partial class TypedLifetimeView : UserControl
{
    public TypedLifetimeView() => InitializeComponent();
}

public sealed class ViewLifetimeModel : INotifyPropertyChanged
{
    private string name;

    internal ViewLifetimeModel(string name, string entry)
    {
        this.name = name;
        Rows = new ViewLifetimeRows(new ObservableCollection<string> { entry });
    }

    public string Name
    {
        get => name;
        set
        {
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public ViewLifetimeRows Rows { get; }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal int PropertySubscribers => PropertyChanged?.GetInvocationList().Length ?? 0;
}

public sealed class ViewLifetimeRows : ListCollectionView
{
    private readonly ObservableCollection<string> values;
    private NotifyCollectionChangedEventHandler? subscribers;

    internal ViewLifetimeRows(ObservableCollection<string> values) : base(values) => this.values = values;

    internal int CollectionSubscribers => subscribers?.GetInvocationList().Length ?? 0;
    internal void Add(string value) => values.Add(value);

    // Count the ItemsControl's connection to the collection view. WPF may cache
    // other subscriptions on the underlying source collection independently.
    protected override event NotifyCollectionChangedEventHandler CollectionChanged
    {
        add
        {
            base.CollectionChanged += value;
            subscribers += value;
        }
        remove
        {
            base.CollectionChanged -= value;
            subscribers -= value;
        }
    }
}
