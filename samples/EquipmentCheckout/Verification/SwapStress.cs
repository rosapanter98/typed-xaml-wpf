using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public partial class SwapStressProbe : UserControl
{
    public SwapStressProbe() => InitializeComponent();
}

public partial class SwapStressStock : UserControl
{
    public SwapStressStock() => InitializeComponent();
}

public sealed class SwapModel(SwapDraft initial) : ObservableObject
{
    private SwapDraft? draft = initial;
    public SwapDraft? Draft { get => draft; set => SetProperty(ref draft, value); }

    internal void NotifyDraft() => OnPropertyChanged(nameof(Draft));
}

public sealed class SwapDraft(int id) : ObservableObject
{
    // Count setter calls, including writes that assign the same value.
    public string Query { get; set { Writes++; SetProperty(ref field, value); } } = $"query {id}";
    public string Note { get; set { Writes++; SetProperty(ref field, value); } } = $"note {id}";
    public string Equipment { get; set { Writes++; SetProperty(ref field, value); } } = $"kit {id}";
    internal int Writes { get; private set; }
    internal void NotifyAll() => OnPropertyChanged(string.Empty);
}

internal static class SwapStress
{
    private const int Swaps = 2048;

    internal static async Task RunAsync()
    {
        (int Count, bool Note, bool Query) stockRefreshes = default;
        foreach (bool stock in new[] { true, false })
        {
            int refreshes = 0;
            string route = stock ? "stock" : "typed";
            UserControl view = stock ? new SwapStressStock() : new SwapStressProbe();
            var search = Named<TextBox>(view, "Search");
            var note = Named<TextBox>(view, "Note");
            var equipment = Named<TextBox>(view, "Equipment");
            var drafts = Enumerable.Range(0, Swaps + 1).Select(i => new SwapDraft(i)).ToArray();
            var model = new SwapModel(drafts[0]);
            var panel = new Grid { DataContext = model, Children = { view } };
            using var host = new HeadlessWindow(panel, 360, 160);

            var binding = search.GetBindingExpression(TextBox.TextProperty);
#if CHECKOUT_DIRECT_TWOWAY
            Require(stock ? binding?.ParentBinding.Delay == 100 : binding is null,
                $"{route} delayed editor should exercise the expected binding route.");
#else
            Require(binding?.ParentBinding.Delay == 100 && binding.ParentBinding.Path.Path ==
                (stock ? "Draft.Query" : "(0).(1)"), $"{route} delayed editor has the wrong path.");
#endif
            // Direct Debounce saves to the outgoing DataContext on replacement or unload.
            // A replacement within the same model cancels the timer. WPF Delay cancels both.
            var expectedQueries = new string?[drafts.Length];
            void CheckRetired(int index)
            {
                var draft = drafts[index];
                var saved = expectedQueries[index];
                Require(draft.Writes == (saved is null ? 0 : 1) && draft.Query == (saved ?? $"query {index}") &&
                    draft.Note == $"note {index}" && draft.Equipment == $"kit {index}",
                    $"{route} retired draft {index} expected {(saved ?? "no write")}, got {draft.Writes} writes, query '{draft.Query}'.");
            }

            // Burst without pumping. Leave both timers and lost-focus edits pending at replacement.
            for (int i = 1; i <= Swaps; i++)
            {
                var previous = drafts[i - 1];
                var current = drafts[i];
                search.SetCurrentValue(TextBox.TextProperty, $"pending query {i}");
                note.SetCurrentValue(TextBox.TextProperty, $"pending note {i}");
                if (i % 32 == 0)
                    QueueNotifications(model, previous);

                if (i % 2 == 0)
                {
                    if (binding is null) expectedQueries[i - 1] = $"pending query {i}";
                    if (i % 8 == 0)
                        panel.DataContext = null;
                    panel.DataContext = model = new SwapModel(current);
                }
                else
                {
                    if (i % 8 == 1)
                        model.Draft = null;
                    model.Draft = current;
                }
                LoseFocus(note);
                Require(search.Text == current.Query && note.Text == current.Note &&
                    equipment.Text == current.Equipment && current.Writes == 0,
                    $"{route} swap {i} leaked a value or wrote to the incoming draft.");
                CheckRetired(i - 1);

                if (i % 32 == 0)
                {
                    note.SetCurrentValue(TextBox.TextProperty, "new note");
                    HeadlessWindow.Pump();
                    // Stock WPF can transfer the current value again when the queue drains.
                    // Never accept a retired value or a write to either model.
                    Require((note.Text == "new note" || note.Text == current.Note) && current.Writes == 0,
                        $"{route} stale value or unexpected write at swap {i}.");
                    if (note.Text != "new note")
                        refreshes++;
                }
            }

            search.SetCurrentValue(TextBox.TextProperty, "unloaded query");
            note.SetCurrentValue(TextBox.TextProperty, "unloaded note");
            if (binding is null) expectedQueries[Swaps] = "unloaded query";
            panel.Children.Remove(view);
            HeadlessWindow.Pump();
            Require(!view.IsLoaded && view.DataContext is null, $"{route} editor did not detach.");
            CheckRetired(Swaps);
            equipment.SetCurrentValue(TextBox.TextProperty, "disconnected");
            LoseFocus(note);

            var active = new SwapDraft(-1);
            panel.DataContext = model = new SwapModel(active);
            panel.Children.Add(view);
            HeadlessWindow.Pump();
            Require(view.IsLoaded && search.Text == active.Query && note.Text == active.Note &&
                equipment.Text == active.Equipment, $"{route} editor did not refresh on reattach.");

            // Reuse the same objects before queued callbacks run. Sender identity alone
            // cannot distinguish the retired subscription from the current one.
            QueueNotifications(model, active);
            panel.DataContext = new SwapModel(drafts[0]);
            panel.DataContext = model;
            note.SetCurrentValue(TextBox.TextProperty, "keep note");
            search.SetCurrentValue(TextBox.TextProperty, "keep query");
            HeadlessWindow.Pump();
            Require((note.Text == "keep note" || note.Text == active.Note) &&
                (search.Text == "keep query" || search.Text == active.Query) && active.Writes == 0,
                $"{route} stale value or unexpected write after A-B-A.");
            bool restoredNote = note.Text != "keep note";
            bool restoredQuery = search.Text != "keep query";
            var observed = (refreshes, restoredNote, restoredQuery);
            Console.WriteLine($"{route} queued notifications refreshed {refreshes}/{Swaps / 32} fresh edits. " +
                $"A-B-A reset note={restoredNote}, query={restoredQuery}.");
            if (stock)
                stockRefreshes = observed;
            else
            {
#if CHECKOUT_DIRECT_TWOWAY
                Require(observed == (0, false, false),
                    $"A retired direct subscription erased a fresh edit. Stock observed {stockRefreshes}.");
#else
                Require(observed == stockRefreshes, "Typed WPF bindings differed from stock on queued source refreshes.");
#endif
            }

            var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            active.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SwapDraft.Query))
                    committed.TrySetResult();
            };
            note.SetCurrentValue(TextBox.TextProperty, "commit note");
            search.SetCurrentValue(TextBox.TextProperty, "commit query");
            LoseFocus(note);
            LoseFocus(note);
            equipment.SetCurrentValue(TextBox.TextProperty, "new kit");
            Require(active.Note == "commit note" && active.Equipment == "new kit" &&
                active.Query == "query -1" && active.Writes == 2,
                $"{route} focus and immediate edits should each write once, with the query still pending.");
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            HeadlessWindow.Pump();
            Require(active.Query == "commit query" && active.Writes == 3,
                $"{route} expected one delayed commit.");
            for (int i = 0; i < drafts.Length; i++) CheckRetired(i);
            Console.WriteLine($"PASS  {route} {Swaps} rapid root/draft swaps, queued notifications, detach and edit recovery.");
        }
    }

    private static void QueueNotifications(SwapModel model, SwapDraft draft)
    {
        // Hold the dispatcher only until the worker has posted its notifications.
        Task.Run(() =>
        {
            model.NotifyDraft();
            draft.NotifyAll();
        }).GetAwaiter().GetResult();
    }

    private static void LoseFocus(TextBox box) => box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
}
