using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunTypedShortcuts(RoadmapView view)
    {
        var typedModel = new RoadmapShortcutModel();
        var stockModel = new RoadmapShortcutModel();
        var typedHost = view.TypedShortcutHost;
        var stockHost = view.StockShortcutHost;
        typedHost.DataContext = typedModel;
        stockHost.DataContext = stockModel;
        Pump();

        var typed = (KeyBinding)typedHost.InputBindings[0];
        var stock = (KeyBinding)stockHost.InputBindings[0];
        var command = typed.Command;
        var stockCommand = stock.Command;
        Require(command is not null && stockCommand is not null &&
                typed.GetType() == typeof(KeyBinding) && stock.GetType() == typeof(KeyBinding) &&
                typed.Gesture is KeyGesture { Key: Key.S, Modifiers: ModifierKeys.Control } &&
                stock.Gesture is KeyGesture { Key: Key.S, Modifiers: ModifierKeys.Control } &&
                BindingOperations.GetMultiBinding(typed, InputBinding.CommandProperty) is not null,
            "The packaged shortcut must retain the ordinary WPF KeyBinding and gesture.");

        var notifications = 0;
        command!.CanExecuteChanged += (_, _) => notifications++;
        CompareCanExecute(false);
        command.Execute(null);
        Require(typedModel.SaveStarts == 0, "Direct command invocation must respect a false guard.");
        typedModel.CanSave = stockModel.CanSave = true;
        CompareCanExecute(false);
        var beforeNestedChange = notifications;
        typedModel.Selection.IsReady = stockModel.Selection.IsReady = true;
        CompareCanExecute(true);
        Require(notifications > beforeNestedChange && ReferenceEquals(command, typed.Command),
            "Nested guard changes must requery the same command.");

        var typedSelection = typedModel.Selection;
        var stockSelection = stockModel.Selection;
        typedModel.Selection = stockModel.Selection = null!;
        CompareCanExecute(false);
        typedModel.Selection = typedSelection;
        stockModel.Selection = stockSelection;
        CompareCanExecute(true);

        typedModel.Name = stockModel.Name = "latest";
        Dispatcher.CurrentDispatcher.Invoke(() =>
        {
            command.Execute(null);
            stockCommand!.Execute(null);
        }, DispatcherPriority.Normal);
        CompareCanExecute(false);
        command.Execute(null);
        Require(typedModel.SaveStarts == 1 && stockModel.SaveStarts == 1 &&
                typedModel.LastSaved == stockModel.LastSaved && typedModel.LastSaved == "latest",
            "An in-flight shortcut must run once with arguments read at invocation.");
        typedModel.FinishSave();
        stockModel.FinishSave();
        var timeout = Stopwatch.StartNew();
        while ((!command.CanExecute(null) || !stockCommand!.CanExecute(null)) && timeout.Elapsed < TimeSpan.FromSeconds(2))
        {
            Pump();
            Thread.Yield();
        }
        CompareCanExecute(true);

        var record = (KeyBinding)typedHost.InputBindings[1];
        var stockRecord = (KeyBinding)stockHost.InputBindings[1];
        var modifiers = Keyboard.Modifiers;
        record.Gesture = new KeyGesture(Key.F7, modifiers);
        stockRecord.Gesture = new KeyGesture(Key.F7, modifiers);
        Require(RaiseShortcut(typedHost) && RaiseShortcut(stockHost) &&
                typedModel.LastRecorded == "latest" && stockModel.LastRecorded == "latest",
            "A synthetic WPF key event must route the same way through typed and stock shortcuts.");

        var value = (KeyBinding)typedHost.InputBindings[2];
        value.Command.Execute(null);
        Require(typedModel.LastValueRecorded == "latest", "A ValueTask shortcut method must run through its stock input binding.");

        var secondModel = new RoadmapShortcutModel { Name = "second", CanSave = true };
        secondModel.Selection.IsReady = true;
        var secondHost = new RoadmapView().TypedShortcutHost;
        secondHost.DataContext = secondModel;
        Pump();
        var secondCommand = ((KeyBinding)secondHost.InputBindings[0]).Command;
        Require(secondCommand.CanExecute(null) && !ReferenceEquals(secondCommand, command),
            "Separately instantiated views must have independent shortcut commands.");
        typedHost.DataContext = new object();
        Pump();
        Require(!command.CanExecute(null) && typed.Command?.CanExecute(null) != true && secondCommand.CanExecute(null),
            "A mismatched data context must disable only its own shortcut.");

        var movedModel = new RoadmapShortcutModel { Name = "moved", CanSave = true };
        movedModel.Selection.IsReady = true;
        var movedStockModel = new RoadmapShortcutModel { Name = "moved", CanSave = true };
        movedStockModel.Selection.IsReady = true;
        var movedHost = new Border { DataContext = movedModel };
        var movedStockHost = new Border { DataContext = movedStockModel };
        typedHost.InputBindings.Remove(typed);
        stockHost.InputBindings.Remove(stock);
        movedHost.InputBindings.Add(typed);
        movedStockHost.InputBindings.Add(stock);
        Pump();
        var movedCommand = typed.Command ?? throw new InvalidOperationException("The typed binding lost its command after moving.");
        var movedStockCommand = stock.Command ?? throw new InvalidOperationException("The stock binding lost its command after moving.");
        Require(movedCommand.CanExecute(null) && movedStockCommand.CanExecute(null),
            "Both bindings must pick up their new owners' data contexts.");
        Dispatcher.CurrentDispatcher.Invoke(() =>
        {
            movedCommand.Execute(null);
            movedStockCommand.Execute(null);
        }, DispatcherPriority.Normal);
        Require(movedModel.SaveStarts == 1 && movedStockModel.SaveStarts == 1 &&
                movedModel.LastSaved == movedStockModel.LastSaved && movedModel.LastSaved == "moved" &&
                typedModel.SaveStarts == 1 && stockModel.SaveStarts == 1 && secondModel.SaveStarts == 0 &&
                PresentationSource.FromVisual(movedHost) is null && !movedHost.IsKeyboardFocusWithin,
            "Execution must use each binding's current owner while the WPF fixture stays detached.");
        movedModel.FinishSave();
        movedStockModel.FinishSave();
        Pump();

        void CompareCanExecute(bool expected)
        {
            Pump();
            Require(command.CanExecute(null) == expected && stockCommand!.CanExecute(null) == expected,
                $"The typed shortcut must match the stock command's CanExecute state of {expected}.");
        }

        static bool RaiseShortcut(Border host)
        {
            var source = new RoadmapShortcutInputSource { RootVisual = host };
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.F7)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            };
            host.RaiseEvent(args);
            return args.Handled;
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

internal sealed class RoadmapShortcutInputSource : PresentationSource
{
    public override Visual RootVisual { get; set; } = null!;
    public override bool IsDisposed => false;
    protected override CompositionTarget GetCompositionTargetCore() => null!;
}

public sealed class RoadmapShortcutModel : INotifyPropertyChanged
{
    private bool canSave;
    private TaskCompletionSource? pendingSave;
    private RoadmapShortcutSelection selection = new();

    public RoadmapShortcutModel()
    {
        SaveCommand = new StockSaveCommand(this);
        RecordCommand = new StockRecordCommand(this);
    }

    public string Name { get; set; } = "";
    public RoadmapShortcutSelection Selection
    {
        get => selection;
        set
        {
            if (ReferenceEquals(selection, value)) return;
            selection = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selection)));
        }
    }
    public ICommand SaveCommand { get; }
    public ICommand RecordCommand { get; }
    public int SaveStarts { get; private set; }
    public string? LastSaved { get; private set; }
    public string? LastRecorded { get; private set; }
    public string? LastValueRecorded { get; private set; }

    public bool CanSave
    {
        get => canSave;
        set
        {
            if (canSave == value) return;
            canSave = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSave)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Task SaveAsync(string name)
    {
        SaveStarts++;
        LastSaved = name;
        pendingSave = new TaskCompletionSource();
        return pendingSave.Task;
    }

    public void Record(string name) => LastRecorded = name;

    public ValueTask RecordValueAsync(string name)
    {
        LastValueRecorded = name;
        return ValueTask.CompletedTask;
    }

    internal void FinishSave() => pendingSave!.SetResult();

    private sealed class StockRecordCommand(RoadmapShortcutModel model) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => model.Record(model.Name);
    }

    private sealed class StockSaveCommand(RoadmapShortcutModel model) : ICommand
    {
        private bool busy;

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => model.CanSave && model.Selection?.IsReady == true && !busy;

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter)) return;
            busy = true;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                await model.SaveAsync(model.Name);
            }
            finally
            {
                busy = false;
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}

public sealed class RoadmapShortcutSelection : INotifyPropertyChanged
{
    private bool isReady;

    public bool IsReady
    {
        get => isReady;
        set
        {
            if (isReady == value) return;
            isReady = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsReady)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
