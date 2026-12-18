using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using EquipmentCheckout.Data;

namespace EquipmentCheckout.Verification;

public enum CheckoutPhase { Standby, CheckingOut, Returned }

public sealed partial class Syntax210Model : ObservableObject
{
    [ObservableProperty] public partial bool IsOnline { get; set; }
    [ObservableProperty] public partial CheckoutPhase Phase { get; set; }
    [ObservableProperty] public partial Task<EditableLoan>? PendingLoan { get; set; }

    public ObservableCollection<EditableLoan> Loans { get; } =
    [
        new(new Checkout(10, "Laser Level", "Liv", 1, false))
    ];
}

public partial class Syntax210Probe : UserControl
{
    public Syntax210Probe() => InitializeComponent();

    internal static void Verify()
    {
        var model = new Syntax210Model();
        var view = new Syntax210Probe { DataContext = model };
        using var host = new HeadlessWindow(view, 480, 420);

        Pump(view);
        Require(view.StateCard.Style is { Triggers.Count: 1 }, "Inline state setter with Transition must emit a Style trigger.");
        Require(FindByTag<TextBlock>(view.IfElseHost, "else")?.Text == "Offline", "tx:Else renders while IsOnline is false.");
        Require(FindByTag<TextBlock>(view.SwitchHost, "case-default")?.Text == "Standby", "tx:Switch renders tx:Default.");
        Require(FindAllByTag<TextBlock>(view.ForHost, "row").Count == 1, "tx:For renders initial row.");

        model.IsOnline = true;
        model.Phase = CheckoutPhase.CheckingOut;
        model.Loans.Clear();
        Pump(view);
        Require(FindByTag<TextBlock>(view.IfElseHost, "then")?.Text == "Online", "tx:If mounts Then branch.");
        Require(FindByTag<TextBlock>(view.SwitchHost, "case-checkout")?.Text == "Checking out", "tx:Switch mounts matching tx:Case.");
        Require(FindByTag<TextBlock>(view.ForHost, "empty-list")?.Text == "No loans", "tx:For mounts tx:Empty when Loans is cleared.");

        var tcs = new TaskCompletionSource<EditableLoan>();
        model.PendingLoan = tcs.Task;
        Pump(view);
        Require(FindByTag<TextBlock>(view.AwaitHost, "await-loading") is not null, "tx:Await renders tx:Loading while pending.");

        tcs.SetResult(new(new Checkout(11, "Thermal Camera", "Jon", 1, false)));
        Pump(view);
        Require(FindByTag<TextBlock>(view.AwaitHost, "await-loaded")?.Text == "Thermal Camera", "tx:Await renders tx:Loaded with inferred EditableLoan.");

        var faulted = Task.FromException<EditableLoan>(new InvalidOperationException("offline"));
        _ = faulted.Exception;
        model.PendingLoan = faulted;
        Pump(view);
        Require(FindByTag<TextBlock>(view.AwaitHost, "await-error") is not null, "tx:Await renders tx:Error when faulted.");

        Console.WriteLine("PASS  2.10 syntax probe (Hover+Transition, tx:If/Else, tx:Switch, tx:For/Empty, tx:Await).");
    }

    private static void Pump(FrameworkElement view)
    {
        HeadlessWindow.Pump();
        view.UpdateLayout();
        HeadlessWindow.Pump();
    }

    private static T? FindByTag<T>(DependencyObject root, string tag) where T : FrameworkElement =>
        FindAllByTag<T>(root, tag).FirstOrDefault();

    private static List<T> FindAllByTag<T>(DependencyObject root, string tag) where T : FrameworkElement
    {
        var matches = new List<T>();
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is T typed && Equals(typed.Tag, tag)) matches.Add(typed);
            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
        }
        return matches;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
