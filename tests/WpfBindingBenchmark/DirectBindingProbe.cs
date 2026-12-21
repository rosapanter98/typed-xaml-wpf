using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WpfBindingBenchmark;

public partial class StockCard : StackPanel
{
    public StockCard() => InitializeComponent();
}

public partial class TypedCard : StackPanel
{
    public TypedCard() => InitializeComponent();
}

internal static class DirectBindingProbe
{
    private const int UpdateTicks = 50_000;
    private const int RowInstantiations = 1_000;

    // Build this same project with each package. Never substitute hand-written
    // property change handlers for the compiler output being measured.
    internal static int Run(bool direct, bool typedFirst, bool mountedUpdates)
    {
        var routes = new (string Name, Func<StackPanel> Create)[]
        {
            ("Stock", static () => new StockCard()),
            (direct ? "Direct" : "Typed", static () => new TypedCard())
        };
        if (typedFirst) Array.Reverse(routes);

        foreach (var route in routes)
        {
            VerifyRoute(route.Create(), route.Name);
            Measure(route, 2_000, 50, mountedUpdates);
        }

        var results = routes.Select(route => Measure(route, UpdateTicks, RowInstantiations, mountedUpdates)).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new { Runtime = Environment.Version.ToString(), UpdateTicks, RowInstantiations, MountedUpdates = mountedUpdates, Results = results }));
        return 0;
    }

    private static void VerifyRoute(StackPanel card, string name)
    {
        var model = new TelemetryModel { Name = "Probe", Progress = 37, CanRun = false, IsActive = false };
        card.DataContext = model;
        card.Dispatcher.Invoke(static () => { }, DispatcherPriority.DataBind);
        var text = BindingOperations.GetBinding(card.Children[0], TextBlock.TextProperty);
        if (name == "Stock" && text?.Path.Path != "Name" ||
            name == "Typed" && text?.Path.PathParameters.Count != 1 ||
            name == "Direct" && (BindingOperations.IsDataBound(card.Children[0], TextBlock.TextProperty) ||
                BindingOperations.IsDataBound(card.Children[1], ProgressBar.ValueProperty) ||
                BindingOperations.IsDataBound(card.Children[2], UIElement.VisibilityProperty) ||
                BindingOperations.IsDataBound(card.Children[3], UIElement.IsEnabledProperty)))
            throw new InvalidOperationException($"{name} used an unexpected binding route.");
        Check(card, model);
        model.CanRun = model.IsActive = true;
        Check(card, model);
        card.DataContext = null;
    }

    private static void Check(StackPanel card, TelemetryModel model)
    {
        if (((TextBlock)card.Children[0]).Text != model.Name ||
            ((ProgressBar)card.Children[1]).Value != model.Progress ||
            card.Children[2].Visibility != (model.IsActive ? Visibility.Visible : Visibility.Collapsed) ||
            card.Children[3].IsEnabled != model.CanRun)
            throw new InvalidOperationException($"{card.GetType().Name} failed to synchronize. Text={((TextBlock)card.Children[0]).Text}, progress={((ProgressBar)card.Children[1]).Value}, visibility={card.Children[2].Visibility}, enabled={card.Children[3].IsEnabled}.");
    }

    private static object Measure((string Name, Func<StackPanel> Create) route, int ticks, int rows, bool mountedUpdates)
    {
        var model = new TelemetryModel();
        var card = route.Create();
        card.DataContext = model;
        // Mount only the update workload. Constructing a card and showing it are distinct operations.
        using var host = mountedUpdates ? new HwndSource(new HwndSourceParameters("Binding update probe")
        {
            Width = 420, Height = 180, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = card } : null;
        card.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        if (card.IsLoaded != mountedUpdates)
            throw new InvalidOperationException("Unexpected binding probe attachment state.");
        Collect();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (var i = 0; i < ticks; i++)
        {
            model.Name = (i & 1) == 0 ? "ROV-04" : "ROV-07";
            model.Progress = i % 100;
            model.IsActive = (i & 1) == 0;
            model.CanRun = (i & 3) != 0;
        }
        var updates = Stopwatch.GetElapsedTime(start);
        var updateBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(card, model);
        card.DataContext = null;
        if (host is not null) host.RootVisual = null;
        card.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

        Collect();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (var i = 0; i < rows; i++)
        {
            var row = route.Create();
            row.DataContext = model;
            row.Dispatcher.Invoke(static () => { }, DispatcherPriority.DataBind);
            Check(row, model);
            row.DataContext = null;
        }
        var creation = Stopwatch.GetElapsedTime(start);
        var creationBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return new { route.Name, UpdateMs = updates.TotalMilliseconds, UpdateBytes = updateBytes,
            CreationMs = creation.TotalMilliseconds, CreationBytes = creationBytes };
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}

public sealed class TelemetryModel : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs NameArgs = new(nameof(Name));
    private static readonly PropertyChangedEventArgs ProgressArgs = new(nameof(Progress));
    private static readonly PropertyChangedEventArgs IsActiveArgs = new(nameof(IsActive));
    private static readonly PropertyChangedEventArgs CanRunArgs = new(nameof(CanRun));

    private string name = string.Empty;
    private double progress;
    private bool isActive;
    private bool canRun;

    public string Name
    {
        get => name;
        set { if (name != value) { name = value; PropertyChanged?.Invoke(this, NameArgs); } }
    }

    public double Progress
    {
        get => progress;
        set { if (progress != value) { progress = value; PropertyChanged?.Invoke(this, ProgressArgs); } }
    }

    public bool IsActive
    {
        get => isActive;
        set { if (isActive != value) { isActive = value; PropertyChanged?.Invoke(this, IsActiveArgs); } }
    }

    public bool CanRun
    {
        get => canRun;
        set { if (canRun != value) { canRun = value; PropertyChanged?.Invoke(this, CanRunArgs); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
