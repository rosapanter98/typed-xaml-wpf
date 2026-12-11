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
        VerifySameElementCompletionsBeforeDispatch();
        VerifySharedBindingRefresh();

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
        var alternate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancelOnTimeout(timeout, source);
        using var cancelAlternate = CancelOnTimeout(timeout, alternate);
        var model = new AsyncLifetimeModel { Lookup = source.Task, AlternateLookup = alternate.Task };
        var view = new TypedAsyncLifetimeView { DataContext = model };
        var caption = FindCaption(view);
        RequirePendingBinding(caption, source.Task);
        Require(BindingOperations.GetMultiBindingExpression(caption, FrameworkElement.TagProperty)?.Status == BindingStatus.Active &&
            Equals(caption.Tag, "Waiting"), "The same element must also show its second binding's pending fallback.");

        const string result = "Lookup finished";
        CompleteAndWait(caption, TextBlock.TextProperty, source, result);
        Require(Equals(caption.Tag, "Waiting"), "Completing the first task replaced the other binding's fallback.");
        CompleteAndWait(caption, FrameworkElement.TagProperty, alternate, "Alternate lookup finished");
        Require(caption.Text == result, "Completing the second task replaced the first binding's result.");
    }

    private static void VerifySameElementCompletionsBeforeDispatch()
    {
        var source = new TaskCompletionSource<string>();
        var alternate = new TaskCompletionSource<string>();
        var model = new AsyncLifetimeModel { Lookup = source.Task, AlternateLookup = alternate.Task };
        var caption = FindCaption(new TypedAsyncLifetimeView { DataContext = model });
        RequirePendingBinding(caption, source.Task);
        Require(Equals(caption.Tag, "Waiting"), "Both same-element bindings must be pending before completion.");

        source.SetResult("First");
        alternate.SetResult("Second");
        Require(caption.Text == PendingCaption && Equals(caption.Tag, "Waiting"),
            "Completion must not change a target before its dispatcher processes the queued work.");

        Pump();
        Require(caption.Text == "First" && Equals(caption.Tag, "Second"),
            "The queued completions on one element must both reach their own bound properties.");
    }

    private static void VerifySharedBindingRefresh()
    {
        var source = new TaskCompletionSource<AsyncLifetimeResult>();
        var view = new TypedAsyncLifetimeView { DataContext = new AsyncLifetimeModel { CountedLookup = source.Task } };
        var caption = (TextBlock)view.FindName("CountedCaption");
        RequirePendingBinding(caption, source.Task);

        var binding = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)!.ParentMultiBinding;
        var siblingResult = new AsyncLifetimeResult("Sibling");
        var sibling = new TextBlock
        {
            DataContext = new AsyncLifetimeModel { CountedLookup = Task.FromResult(siblingResult) }
        };
        BindingOperations.SetBinding(sibling, TextBlock.TextProperty, binding);
        Pump();
        Require(ReferenceEquals(BindingOperations.GetMultiBindingExpression(sibling, TextBlock.TextProperty)?.ParentMultiBinding, binding) &&
            sibling.Text == "Sibling" && siblingResult.ReadCount > 0, "The sibling must consume the same active MultiBinding and read its own task.");
        var readsBefore = siblingResult.ReadCount;

        source.SetResult(new AsyncLifetimeResult("First finished"));
        Pump();
        Require(caption.Text == "First finished", "The target of the completed task did not refresh.");
        Require(sibling.Text == "Sibling" && siblingResult.ReadCount == readsBefore,
            "Completing a task refreshed an unrelated target that shares its WPF MultiBinding.");
    }

    private static void CompleteAndWait(TextBlock caption, DependencyProperty property,
        TaskCompletionSource<string> task, string result)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        var descriptor = DependencyPropertyDescriptor.FromProperty(property, caption.GetType());
        descriptor.AddValueChanged(caption, OnTextChanged);
        timer.Tick += OnTimeout;
        timer.Start();
        try
        {
            _ = Task.Run(() => task.TrySetResult(result));
            Dispatcher.PushFrame(frame);
            Require(Equals(caption.GetValue(property), result), $"{property.Name} did not refresh on background task completion.");
        }
        finally
        {
            timer.Stop();
            timer.Tick -= OnTimeout;
            descriptor.RemoveValueChanged(caption, OnTextChanged);
        }

        void OnTextChanged(object? sender, EventArgs args)
        {
            if (Equals(caption.GetValue(property), result))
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

    public Task<string>? AlternateLookup { get; init; }
    public Task<AsyncLifetimeResult>? CountedLookup { get; init; }

    internal bool SawTaskReadWithMarker { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class AsyncLifetimeResult(string text)
{
    internal int ReadCount { get; private set; }

    public override string ToString()
    {
        ReadCount++;
        return text;
    }
}
