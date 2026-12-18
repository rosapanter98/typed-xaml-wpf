using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

public sealed class ControlFlowRow(string label) : INotifyPropertyChanged
{
    private string labelValue = label;
    public string Label
    {
        get => labelValue;
        set { labelValue = value; PropertyChanged?.Invoke(this, new(nameof(Label))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public enum ControlFlowPhase { Idle, Running, Done }

public sealed class ControlFlowModel : INotifyPropertyChanged
{
    private bool showMain;
    private bool showExtra;
    private string title = "Loaded";
    private string emptyText = "Empty";
    private ControlFlowPhase phase = ControlFlowPhase.Idle;
    private Task<ControlFlowRow>? pendingRow;

    public bool ShowMain { get => showMain; set => Set(ref showMain, value); }
    public bool ShowExtra { get => showExtra; set => Set(ref showExtra, value); }
    public string Title { get => title; set => Set(ref title, value); }
    public string EmptyText { get => emptyText; set => Set(ref emptyText, value); }
    public ControlFlowPhase Phase { get => phase; set => Set(ref phase, value); }
    public Task<ControlFlowRow>? PendingRow { get => pendingRow; set => Set(ref pendingRow, value); }
    public ObservableCollection<ControlFlowRow> Items { get; } = [new("First"), new("Second")];

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

public partial class TypedControlFlowView : UserControl
{
    public TypedControlFlowView() => InitializeComponent();

    internal static void Verify()
    {
        var model = new ControlFlowModel();
        var retired = Exercise(model);
        for (int i = 0; i < 8 && retired.IsAlive; i++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Check(!retired.IsAlive, "tx:If/tx:Else/tx:Load/tx:For must not leak the view when the model outlives it.");
        GC.KeepAlive(model);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Exercise(ControlFlowModel model)
    {
        var view = new TypedControlFlowView { DataContext = model };
        using var host = new HwndSource(new HwndSourceParameters("Control flow lifetime")
        {
            Width = 320, Height = 240, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = view };
        Layout(view);

        // Initially ShowMain=false -> Else branch visible; ShowExtra=false -> no loaded border
        var elseBlock = FindByTag<TextBlock>(view.IfElseHost, "else");
        Check(elseBlock is not null && elseBlock.Text == "Empty", "tx:Else branch should render when When is false.");
        Check(FindByTag<TextBlock>(view.IfElseHost, "then") is null, "Then branch must not exist while When is false.");
        Check(FindByTag<Border>(view, "loaded") is null, "tx:Load visual must not exist while false.");

        // Flip ShowMain=true -> Then branch replaces Else branch
        model.ShowMain = true;
        model.Title = "Active";
        Layout(view);
        var thenBlock = FindByTag<TextBlock>(view.IfElseHost, "then");
        Check(thenBlock is not null && thenBlock.Text == "Active", "Then branch should mount and bind when When becomes true.");
        Check(FindByTag<TextBlock>(view.IfElseHost, "else") is null, "Else branch should unmount when When becomes true.");

        // Flip ShowExtra=true and update tx:For collection
        model.ShowExtra = true;
        model.Items.Add(new("Third"));
        Layout(view);
        Check(FindByTag<Border>(view, "loaded") is not null, "tx:Load visual should mount when true.");
        var rows = FindAllByTag<TextBlock>(view.ForHost, "row");
        Check(rows.Count == 3 && rows[2].Text == "Third", "tx:For should render and update bound rows.");

        // Flip back to false
        model.ShowMain = false;
        model.EmptyText = "Reset";
        Layout(view);
        var resetElse = FindByTag<TextBlock>(view.IfElseHost, "else");
        Check(resetElse is not null && resetElse.Text == "Reset", "tx:Else should remount cleanly when When returns to false.");

        // Verify tx:Switch swaps from Default -> Running -> Default
        var defaultCase = FindByTag<TextBlock>(view.SwitchHost, "case-default");
        Check(defaultCase is not null && defaultCase.Text == "Reset", "tx:Switch should render tx:Default when unmatched.");
        model.Phase = ControlFlowPhase.Running;
        Layout(view);
        var runningCase = FindByTag<TextBlock>(view.SwitchHost, "case-running");
        Check(runningCase is not null && runningCase.Text == "Active", "tx:Switch should mount matching tx:Case.");
        model.Phase = ControlFlowPhase.Done;
        Layout(view);
        Check(FindByTag<TextBlock>(view.SwitchHost, "case-default") is not null, "tx:Switch should return to tx:Default for unmatched enum value.");

        // Verify tx:For + tx:Empty when Items is cleared and repopulated
        model.Items.Clear();
        Layout(view);
        var emptyList = FindByTag<TextBlock>(view.ForHost, "empty-list");
        Check(emptyList is not null && emptyList.Text == "Reset", "tx:For should show tx:Empty when collection becomes empty.");
        model.Items.Add(new("Back"));
        Layout(view);
        var restoredRows = FindAllByTag<TextBlock>(view.ForHost, "row");
        Check(restoredRows.Count == 1 && restoredRows[0].Text == "Back", "tx:For should restore item rows when collection is repopulated.");

        // Verify tx:Await transitions Loading -> Loaded -> Error
        var tcs = new TaskCompletionSource<ControlFlowRow>();
        model.PendingRow = tcs.Task;
        Layout(view);
        Check(FindByTag<TextBlock>(view.AwaitHost, "await-loading") is not null, "tx:Await should render tx:Loading while pending.");
        tcs.SetResult(new("ResolvedRow"));
        Layout(view);
        var loadedBlock = FindByTag<TextBlock>(view.AwaitHost, "await-loaded");
        Check(loadedBlock is not null && loadedBlock.Text == "ResolvedRow", "tx:Await should render tx:Loaded with inferred result DataContext.");
        var faulted = Task.FromException<ControlFlowRow>(new InvalidOperationException("boom"));
        _ = faulted.Exception;
        model.PendingRow = faulted;
        Layout(view);
        Check(FindByTag<TextBlock>(view.AwaitHost, "await-error") is not null, "tx:Await should render tx:Error when task faults.");

        host.RootVisual = null;
        return new WeakReference(view);
    }

    private static void Layout(UIElement root)
    {
        root.Measure(new Size(320, 240));
        root.Arrange(new Rect(0, 0, 320, 240));
        root.UpdateLayout();
        Pump();
    }

    private static T? FindByTag<T>(DependencyObject root, string tag) where T : FrameworkElement =>
        FindAllByTag<T>(root, tag).FirstOrDefault();

    private static List<T> FindAllByTag<T>(DependencyObject root, string tag) where T : FrameworkElement
    {
        var result = new List<T>();
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is T match && Equals(match.Tag, tag)) result.Add(match);
            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }
        return result;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
}
