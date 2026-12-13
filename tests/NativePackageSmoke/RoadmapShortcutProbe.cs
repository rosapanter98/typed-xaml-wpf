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
    private static void RunTypedCommandSources(RoadmapView view)
    {
        var model = new RoadmapShortcutModel();
        view.CommandScope.DataContext = model;
        Pump();

        var mouse = (MouseBinding)view.CommandScope.InputBindings[0];
        ICommandSource[] sources = [view.RecordMenuItem, view.RecordLink, mouse];
        Require(mouse.MouseAction == MouseAction.LeftDoubleClick &&
                !view.RecordMenuItem.IsEnabled && !view.RecordLink.IsEnabled &&
                sources.All(source => source.Command?.CanExecute(null) == false),
            "WPF must keep the mouse gesture and disable each guarded command.");

        model.CanSave = true;
        Pump();
        Require(view.RecordMenuItem.IsEnabled && view.RecordLink.IsEnabled,
            "MenuItem and Hyperlink must observe changes to the command guard.");
        foreach (var source in sources)
        {
            model.Name = source.GetType().Name;
            Require(source.Command.CanExecute(null), $"{model.Name} must enable its command.");
            source.Command.Execute(null);
            Require(model.LastRecorded == model.Name, $"{model.Name} must read its argument at execution.");
        }

        var lastRecorded = model.LastRecorded;
        var retained = view.RecordLink.Command;
        view.RecordLink.Command = model.RecordCommand;
        model.Name = "retired";
        retained.Execute(null);
        Require(!retained.CanExecute(null) && model.LastRecorded == lastRecorded &&
                view.RecordMenuItem.Command.CanExecute(null),
            "Replacing a Hyperlink command must retire only its old command.");

        var row = new RoadmapShortcutModel { Name = "first", CanSave = true };
        var peer = new RoadmapShortcutModel { Name = "peer", CanSave = true };
        var host = view.CommandRow;
        var template = host.ContentTemplate;
        var button = Realize(host, row);
        var other = Realize(new ContentPresenter { ContentTemplate = template }, peer);
        button.Command.Execute(null);
        Require(row.SaveStarts == 1 && row.LastSaved == "first" && peer.SaveStarts == 0 &&
                !button.IsEnabled && other.IsEnabled && other.Command.CanExecute(null) &&
                !ReferenceEquals(button.Command, other.Command),
            "Only the invoking template button must be busy.");
        row.FinishSave();
        Pump();
        Require(button.IsEnabled, "Completing a save must enable the template button again.");

        // A virtualizing panel can disconnect a row before reusing its visual.
        var retired = button.Command;
        button.DataContext = BindingOperations.DisconnectedSource;
        Pump();
        retired.Execute(null);
        Require(!retired.CanExecute(null) && row.SaveStarts == 1,
            "A disconnected template button must not invoke the previous row.");
        button.ClearValue(FrameworkElement.DataContextProperty);
        Pump();

        var next = new RoadmapShortcutModel { Name = "next" };
        Require(ReferenceEquals(button, Realize(host, next)) && !button.IsEnabled && other.IsEnabled,
            "Reusing a button must adopt the new row's guard without affecting the peer.");
        next.CanSave = true;
        Pump();
        Require(button.IsEnabled, "The reused button must observe its new row.");
        button.Command.Execute(null);
        Require(next.SaveStarts == 1 && next.LastSaved == "next" && row.SaveStarts == 1 && peer.SaveStarts == 0,
            "The reused button must execute only on the current row.");
        next.FinishSave();
        Pump();
        RunParentCommands(view.CommandRows);

        Button Realize(ContentPresenter presenter, RoadmapShortcutModel item)
        {
            presenter.Content = item;
            presenter.Measure(new Size(200, 100));
            presenter.ApplyTemplate();
            Pump();
            return (Button)template.FindName("SaveRow", presenter);
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private static void RunParentCommands(ItemsControl host)
    {
        var parent = new RoadmapShortcutModel { Rows = [new() { IsReady = true }, new KeyedRow(2)] };
        host.DataContext = parent;
        Pump();
        host.Measure(new Size(300, 200));
        host.Arrange(new Rect(host.DesiredSize));
        Pump();

        var first = ButtonAt(0);
        var second = ButtonAt(1);
        first.Command.Execute(null);
        Require(!first.IsEnabled && !second.IsEnabled && parent.SavedRows.Count == 0,
            "The parent guard must block saves even for a ready row.");
        parent.CanSave = true;
        Pump();
        Require(first.IsEnabled && !second.IsEnabled, "Only the ready row must enable its save button.");
        parent.Rows[1].IsReady = true;
        Pump();
        Require(second.IsEnabled, "A row change must update its own command.");

        first.Command.Execute(null);
        first.Command.Execute(null);
        Require(parent.SavedRows.SequenceEqual([parent.Rows[0]]) && !first.IsEnabled && second.IsEnabled,
            "The first button must pass its own row once and leave the second button available.");

        var replacement = new RoadmapShortcutModel { Rows = parent.Rows };
        host.DataContext = replacement;
        Pump();
        Require(ReferenceEquals(first, ButtonAt(0)) && ReferenceEquals(second, ButtonAt(1)) && !second.IsEnabled,
            "Changing only the parent must update the guard on existing row buttons.");
        replacement.CanSave = true;
        Pump();
        Require(!first.IsEnabled && second.IsEnabled, "A parent change must keep the first button busy.");
        second.Command.Execute(null);
        Require(replacement.SavedRows.SequenceEqual([parent.Rows[1]]) && parent.SavedRows.Count == 1,
            "The second button must pass its row to the replacement parent.");
        parent.FinishSave();
        Pump();
        Require(first.IsEnabled && !second.IsEnabled, "Completing the old save must release only its button.");
        replacement.FinishSave();
        Pump();
        Require(second.IsEnabled, "Completing the new save must release the second button.");

        // An entity refreshed from the database may be equal by key but have new state.
        var previous = replacement.Rows[1];
        var refreshed = new KeyedRow(2);
        replacement.Rows[1] = refreshed;
        Pump();
        Require(ReferenceEquals(second, ButtonAt(1)) && ReferenceEquals(second.DataContext, refreshed) && !second.IsEnabled,
            "A reused button must observe the guard of an equal-by-key replacement row.");
        refreshed.IsReady = true;
        Pump();
        Require(second.IsEnabled, "Changes to the refreshed row must enable the button.");
        second.Command.Execute(null);
        Require(replacement.SavedRows.Count == 2 && ReferenceEquals(replacement.SavedRows[1], refreshed),
            "Execution must pass the replacement instance, even when it compares equal to the old one.");
        replacement.FinishSave();
        Pump();

        host.Measure(new Size(300, 200));
        host.Arrange(new Rect(host.DesiredSize));
        Pump();
        var outer = (ContentPresenter)host.ItemContainerGenerator.ContainerFromIndex(1);
        var details = (ItemsControl)host.ItemTemplate.FindName("Details", outer);
        var inner = (ContentPresenter)details.ItemContainerGenerator.ContainerFromIndex(0);
        var pick = (Button)details.ItemTemplate.FindName("PickDetail", inner);
        pick.Command.Execute(null);
        Require(ReferenceEquals(refreshed.Picked, refreshed.Details[0]) && previous.Picked is null,
            "A nested list must pass the refreshed child to its immediate parent.");

        // A late fault belongs to the old request. The button now belongs to another row.
        second.Command.Execute(null);
        var latest = new KeyedRow(2);
        replacement.Rows[1] = latest;
        Pump();
        Require(ReferenceEquals(second, ButtonAt(1)) && ReferenceEquals(second.DataContext, latest),
            "The failed-save scenario must reuse the same button for a new row.");
        var failure = new InvalidOperationException("The previous save failed.");
        var failures = 0;
        void OnFailure(object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            if (!ReferenceEquals(args.Exception, failure)) return;
            failures++;
            args.Handled = true;
        }

        host.Dispatcher.UnhandledException += OnFailure;
        try
        {
            replacement.FailSave(failure);
            Pump();
            Require(failures == 1 && first.IsEnabled && !second.IsEnabled,
                "WPF must receive the failure once and keep the replacement row's guard.");
            latest.IsReady = true;
            Pump();
            Require(second.IsEnabled, "A failed save must release the button for its current row.");
            second.Command.Execute(null);
            Require(replacement.SavedRows.Count == 4 && ReferenceEquals(replacement.SavedRows[^1], latest),
                "Retrying a failed save must pass the current item.");
        }
        finally
        {
            host.Dispatcher.UnhandledException -= OnFailure;
        }

        var retained = second.Command;
        host.ItemsSource = null;
        Pump();
        replacement.FinishSave();
        Pump();
        retained.Execute(null);
        Require(!retained.CanExecute(null) && replacement.SavedRows.Count == 4 && parent.SavedRows.Count == 1 &&
                PresentationSource.FromVisual(host) is null && !host.IsKeyboardFocusWithin,
            "A removed row must not call either parent through a retained command.");

        Button ButtonAt(int index)
        {
            var presenter = (ContentPresenter)host.ItemContainerGenerator.ContainerFromIndex(index);
            return (Button)host.ItemTemplate.FindName("SaveItem", presenter);
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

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
    public System.Collections.ObjectModel.ObservableCollection<RoadmapShortcutSelection> Rows { get; init; } = [];
    internal List<RoadmapShortcutSelection> SavedRows { get; } = [];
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

    public Task SaveAsync(RoadmapShortcutSelection row)
    {
        SavedRows.Add(row);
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
    internal void FailSave(Exception failure) => pendingSave!.SetException(failure);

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

internal sealed class KeyedRow(int key) : RoadmapShortcutSelection
{
    private int Key { get; } = key;
    public override bool Equals(object? obj) => obj is KeyedRow other && Key == other.Key;
    public override int GetHashCode() => Key;
}

public sealed class RoadmapDetail { }

public class RoadmapShortcutSelection : INotifyPropertyChanged
{
    private bool isReady;

    // A public setter must not change how Default-mode ItemsSource follows the parent row.
    public RoadmapDetail[] Details { get; set; } = [new()];
    public RoadmapDetail? Picked { get; private set; }
    public void Pick(RoadmapDetail detail) => Picked = detail;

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
