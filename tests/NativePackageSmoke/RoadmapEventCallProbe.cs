using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunGuardedEventCalls(RoadmapView view)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var originalFocus = Keyboard.FocusedElement;
        var model = new RoadmapEventCallModel();
        var stockModel = new RoadmapEventCallModel();
        view.EventCallScope.DataContext = model;
        var stock = new Button { DataContext = stockModel };
        var stockBusy = false;
        stock.Click += async (_, _) =>
        {
            if (!stockModel.CanSend || stockBusy) return;
            stockBusy = true;
            try { await stockModel.SendAsync(); }
            finally { stockBusy = false; }
        };
        Pump();

        var guarded = view.GuardedEventTask;
        var value = view.GuardedEventValueTask;
        Raise(guarded, 2);
        Raise(stock, 2);
        Require(model.TaskStarts == 1 && stockModel.TaskStarts == 1 &&
                model.CanSend && guarded.IsEnabled,
            "A guarded Task handler must suppress a second routed click while the guard remains true.");
        var firstTask = model.TakeTask();
        var firstStockTask = stockModel.TakeTask();

        Raise(value, 2);
        Require(model.ValueTaskStarts == 1 && model.TaskStarts == 1,
            "A guarded ValueTask handler must suppress its own repeat while another event is in flight.");
        var firstValueTask = model.TakeValueTask();
        firstValueTask.SetResult();
        Pump();
        Raise(value);
        Require(model.ValueTaskStarts == 2, "A completed ValueTask handler must accept another click.");
        model.TakeValueTask().SetResult();
        Pump();

        var peerModel = new RoadmapEventCallModel();
        var peer = new RoadmapView();
        peer.EventCallScope.DataContext = peerModel;
        Pump();
        Raise(peer.GuardedEventTask);
        Require(peerModel.TaskStarts == 1 && model.TaskStarts == 1,
            "Another receiver of the same authored event must have independent execution state.");
        peerModel.TakeTask().SetResult();
        Pump();

        var replacement = new RoadmapEventCallModel();
        view.EventCallScope.DataContext = replacement;
        Pump();
        Raise(guarded);
        Require(replacement.TaskStarts == 0,
            "Replacing a DataContext must not release an invocation on the same receiver.");
        firstTask.SetResult();
        firstStockTask.SetResult();
        Pump();

        Raise(stock);
        Raise(guarded);
        Require(stockModel.TaskStarts == 2 && replacement.TaskStarts == 1,
            "Both handlers must accept another click after completion and read their current sources.");
        stockModel.TakeTask().SetResult();
        var faultedTask = replacement.TakeTask();
        var fault = new InvalidOperationException("Guarded event task fault.");
        var synchronousFault = new InvalidOperationException("Guarded event failed before returning a task.");
        var guardFault = new ApplicationException("Unexpected guard failure.");
        Task? expectedCancellation = null;
        var observed = new List<Exception>();
        DispatcherUnhandledExceptionEventHandler handleError = (_, args) =>
        {
            if (ReferenceEquals(args.Exception, fault) || ReferenceEquals(args.Exception, synchronousFault) ||
                ReferenceEquals(args.Exception, guardFault) ||
                args.Exception is TaskCanceledException cancellation &&
                ReferenceEquals(cancellation.Task, expectedCancellation))
            {
                observed.Add(args.Exception);
                args.Handled = true;
            }
        };

        dispatcher.UnhandledException += handleError;
        try
        {
            faultedTask.SetException(fault);
            Pump();
            Require(observed.Count == 1 && ReferenceEquals(observed[0], fault),
                "The WPF dispatcher must receive the asynchronous failure.");
            Raise(guarded);
            Require(replacement.TaskStarts == 2, "An asynchronous failure must release the receiver.");

            var canceled = replacement.TakeTask();
            expectedCancellation = canceled.Task;
            canceled.SetCanceled();
            Pump();
            Require(observed.Count == 2 && observed[1] is TaskCanceledException,
                "Cancellation must follow the existing WPF dispatcher path.");

            replacement.ThrowOnStart = synchronousFault;
            Raise(guarded);
            Pump();
            Require(replacement.TaskStarts == 3 && observed.Count == 3 &&
                    ReferenceEquals(observed[2], synchronousFault),
                "Cancellation must release the receiver and a throw before returning a task must reach WPF.");
            replacement.ThrowOnStart = null;
            Raise(guarded);
            Require(replacement.TaskStarts == 4, "A throw before returning a task must release the receiver.");
            replacement.TakeTask().SetResult();
            Pump();

            replacement.GuardFault = guardFault;
            Raise(guarded);
            Pump();
            Require(observed.Count == 4 && ReferenceEquals(observed[3], guardFault) && replacement.TaskStarts == 4,
                "Unexpected async guard failures must reach the dispatcher without starting the method.");
            replacement.GuardFault = null;

            Raise(view.UnguardedEventTask, 2);
            Require(replacement.TaskStarts == 6,
                "An async handler without When must keep admitting separate routed clicks.");
            replacement.TakeTask().SetResult();
            replacement.TakeTask().SetResult();
            Pump();
        }
        finally
        {
            dispatcher.UnhandledException -= handleError;
        }

        var pendingModel = new RoadmapEventCallModel();
        var retired = StartPendingEventCalls(pendingModel);
        for (var attempt = 0; attempt < 5 && retired.IsAlive; attempt++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Require(!retired.IsAlive, "A pending event method retained its detached view.");
        pendingModel.TakeTask().SetResult();
        pendingModel.TakeValueTask().SetResult();
        Pump();

        Require(view.GuardedSelection.IsEnabled, "The initial selection must allow the click.");
        replacement.Selection = null; // Raise the event before IsEnabled receives an update.
        Raise(view.GuardedSelection);
        Require(replacement.Records == 0, "A missing guard operand must prevent the click.");
        replacement.Selection = "Ready";
        Raise(view.GuardedSelection);
        Require(replacement.Records == 1, "A valid selection must restore the click.");

        Require(PresentationSource.FromVisual(view) is null && ReferenceEquals(originalFocus, Keyboard.FocusedElement),
            "The WPF event verification must stay detached and preserve keyboard focus.");

        void Raise(Button button, int count = 1) =>
            dispatcher.Invoke(() =>
            {
                for (var index = 0; index < count; index++)
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }, DispatcherPriority.Normal);

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference StartPendingEventCalls(RoadmapEventCallModel model)
    {
        var view = new RoadmapView();
        view.EventCallScope.DataContext = model;
        Pump();
        view.GuardedEventTask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.GuardedEventValueTask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (model.TaskStarts != 1 || model.ValueTaskStarts != 1)
            throw new InvalidOperationException("Both guarded event methods must still be pending.");
        return new WeakReference(view);
    }
}

public sealed class RoadmapEventCallModel : INotifyPropertyChanged
{
    private readonly Queue<TaskCompletionSource> tasks = new();
    private readonly Queue<TaskCompletionSource> valueTasks = new();

    internal Exception? GuardFault { get; set; }
    public bool CanSend => GuardFault is null ? true : throw GuardFault;
    public string? Selection { get; set; } = "Ready";
    public int Records { get; private set; }
    public void Record() => Records++;
    public int TaskStarts { get; private set; }
    public int ValueTaskStarts { get; private set; }
    internal Exception? ThrowOnStart { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

    public Task SendAsync()
    {
        TaskStarts++;
        if (ThrowOnStart is { } error) throw error;
        var pending = new TaskCompletionSource();
        tasks.Enqueue(pending);
        return pending.Task;
    }

    public ValueTask SendValueAsync()
    {
        ValueTaskStarts++;
        var pending = new TaskCompletionSource();
        valueTasks.Enqueue(pending);
        return new ValueTask(pending.Task);
    }

    internal TaskCompletionSource TakeTask() => tasks.Dequeue();
    internal TaskCompletionSource TakeValueTask() => valueTasks.Dequeue();
}
