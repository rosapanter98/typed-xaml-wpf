using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

internal static class AsyncLifetimeProbe
{
    private const string PendingCaption = "Loading";
    private static readonly AsyncLocal<object?> AmbientMarker = new();

    internal static bool HasAmbientMarker => AmbientMarker.Value is not null;

    internal static void Run()
    {
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        VerifyLiveCompletion(watchdog.Token);

        // Create the task before installing the marker so the registration, and
        // not task creation, is the only operation that could capture it.
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancelOnTimeout(watchdog.Token, pending);
        var model = new AsyncLifetimeModel();
        var (view, caption, converter, marker) = BindPendingTaskAndAbandonView(model, pending.Task);
        try
        {
            for (var attempt = 0; attempt < 8 && (view.IsAlive || caption.IsAlive || converter.IsAlive || marker.IsAlive); attempt++)
            {
                Pump();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            Require(!view.IsAlive && !caption.IsAlive, "The pending task retained the abandoned bound view.");
            Require(!converter.IsAlive, "The abandoned view's async binding converter remained alive.");
            Require(!marker.IsAlive, "The pending task captured the binding's ambient ExecutionContext.");
            Require(!pending.Task.IsCompleted && ReferenceEquals(model.Lookup, pending.Task),
                "The view and marker must be collected while the long-lived model still holds the pending task.");
        }
        finally
        {
            GC.KeepAlive(model);
            GC.KeepAlive(pending);
        }
    }

    private static void VerifyLiveCompletion(CancellationToken timeout)
    {
        var source = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancelOnTimeout(timeout, source);
        var model = new AsyncLifetimeModel { Lookup = source.Task };
        var view = new TypedAsyncLifetimeView { DataContext = model };
        var caption = FindCaption(view);
        RequirePendingBinding(caption, source.Task);

        const string result = "Lookup finished";
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, caption.GetType());
        descriptor.AddValueChanged(caption, OnTextChanged);
        timer.Tick += OnTimeout;
        timer.Start();
        try
        {
            _ = Task.Run(() => source.TrySetResult(result));
            Dispatcher.PushFrame(frame);
            Require(caption.Text == result, "A live packaged async binding did not refresh on background task completion.");
        }
        finally
        {
            timer.Stop();
            timer.Tick -= OnTimeout;
            descriptor.RemoveValueChanged(caption, OnTextChanged);
        }

        void OnTextChanged(object? sender, EventArgs args)
        {
            if (caption.Text == result)
                frame.Continue = false;
        }

        void OnTimeout(object? sender, EventArgs args) => frame.Continue = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference View, WeakReference Caption, WeakReference Converter, WeakReference Marker)
        BindPendingTaskAndAbandonView(AsyncLifetimeModel model, Task<string> task)
    {
        var view = new TypedAsyncLifetimeView { DataContext = model };
        var caption = FindCaption(view);
        Pump();
        var binding = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)
            ?? throw new InvalidOperationException("The package did not attach a WPF MultiBinding to the caption.");
        var converter = binding.ParentMultiBinding.Converter
            ?? throw new InvalidOperationException("The packaged async binding does not have a converter.");

        var marker = new object();
        var previous = AmbientMarker.Value;
        AmbientMarker.Value = marker;
        try
        {
            model.Lookup = task;
            binding.UpdateTarget();
            Require(model.SawTaskReadWithMarker, "WPF did not read the pending task inside the marked ExecutionContext.");
        }
        finally
        {
            AmbientMarker.Value = previous;
        }

        RequirePendingBinding(caption, task);
        return (new WeakReference(view), new WeakReference(caption), new WeakReference(converter), new WeakReference(marker));
    }

    private static void RequirePendingBinding(TextBlock caption, Task task)
    {
        Pump();
        var binding = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty);
        Require(binding?.Status == BindingStatus.Active && !task.IsCompleted && caption.Text == PendingCaption,
            "The fixture must exercise an active packaged async binding displaying its pending fallback.");
    }

    private static CancellationTokenRegistration CancelOnTimeout(CancellationToken timeout, TaskCompletionSource<string> task) =>
        timeout.Register(static source => ((TaskCompletionSource<string>)source!).TrySetCanceled(), task);

    private static TextBlock FindCaption(TypedAsyncLifetimeView view) => (TextBlock)view.FindName("Caption");

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public partial class TypedAsyncLifetimeView : UserControl
{
    public TypedAsyncLifetimeView() => InitializeComponent();
}

public sealed class AsyncLifetimeModel : INotifyPropertyChanged
{
    private Task<string>? lookup;

    public Task<string>? Lookup
    {
        get
        {
            if (lookup is not null && AsyncLifetimeProbe.HasAmbientMarker)
                SawTaskReadWithMarker = true;
            return lookup;
        }
        set
        {
            lookup = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Lookup)));
        }
    }

    internal bool SawTaskReadWithMarker { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}
