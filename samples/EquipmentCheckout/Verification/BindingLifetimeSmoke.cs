using System.Runtime.CompilerServices;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

internal static class BindingLifetimeSmoke
{
    private const int DraftSwaps = 12;
    private const int EditorRuns = 8;

    internal static async Task RunAsync()
    {
        var failures = new List<string>();
        foreach (bool stock in new[] { true, false })
        {
            string variant = stock ? "stock" : "compiled";
            try
            {
                await CheckRetiredSourcesAsync(stock);
                await CheckClosedViewsAsync(stock);
                Console.WriteLine($"{variant}: collected {DraftSwaps} replaced drafts on a live root, " +
                    $"{DraftSwaps} retired roots with their drafts, and {EditorRuns} views and editors closed with pending edits.");
            }
            catch (Exception error)
            {
                failures.Add($"{variant}: {error.Message}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static async Task CheckRetiredSourcesAsync(bool stock)
    {
        var view = CreateView(stock);
        var stableModel = new ProbeModel();
        view.DataContext = stableModel;
        using var host = new HeadlessWindow(view, 460, 320);

        await RequireCollectedAsync(RetireDrafts(view, stableModel));
        GC.KeepAlive(stableModel);

        view.DataContext = new ProbeModel();
        HeadlessWindow.Pump();
        await RequireCollectedAsync(RetireRoots(view));

        var active = (ProbeModel)view.DataContext;
        var number = AppSmoke.Named<TextBox>(view, "Number");
        AppSmoke.SetText(number, "26");
        Require(active.Leaf!.Number == 26 && !Validation.GetHasError(number),
            "The active editor remains loaded and writes to its replacement draft.");
        GC.KeepAlive(view);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> RetireDrafts(UserControl view, ProbeModel model)
    {
        var retired = new List<(string, WeakReference)>();
        var number = AppSmoke.Named<TextBox>(view, "Number");
        var delayed = AppSmoke.Named<TextBox>(view, "Delayed");

        for (int i = 0; i < DraftSwaps; i++)
        {
            var leaf = model.Leaf!;
            StageEdits(leaf, number, delayed);
            retired.Add(($"replaced draft on live root {i}", new WeakReference(leaf)));
            model.Leaf = new ProbeLeaf();
            CheckReplacedEditor(model.Leaf, number, delayed);
        }

        return retired;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> RetireRoots(UserControl view)
    {
        var retired = new List<(string, WeakReference)>();
        var number = AppSmoke.Named<TextBox>(view, "Number");
        var delayed = AppSmoke.Named<TextBox>(view, "Delayed");

        for (int i = 0; i < DraftSwaps; i++)
        {
            var model = (ProbeModel)view.DataContext;
            StageEdits(model.Leaf!, number, delayed);
            retired.Add(($"retired root {i}", new WeakReference(model)));
            retired.Add(($"draft on retired root {i}", new WeakReference(model.Leaf)));
            var replacement = new ProbeModel();
            view.DataContext = replacement;
            CheckReplacedEditor(replacement.Leaf!, number, delayed);
        }

        return retired;
    }

    private static void StageEdits(ProbeLeaf draft, TextBox number, TextBox delayed, string pendingText = "Pending on the retired draft")
    {
        draft.SetExternalError("Old draft rejected");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(number), "The old draft has a live validation subscription.");
        // Observe the pending write before letting the delayed timer run.
        delayed.SetCurrentValue(TextBox.TextProperty, pendingText);
        Require(delayed.GetBindingExpression(TextBox.TextProperty)?.IsDirty == true &&
            delayed.Text == pendingText && draft.Query != pendingText,
            "The old draft has a pending delayed write.");
    }

    private static void CheckReplacedEditor(ProbeLeaf draft, TextBox number, TextBox delayed)
    {
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(number) && delayed.Text == draft.Query,
            "Replacing the draft removes the old validation and pending editor text.");
    }

    private static async Task CheckClosedViewsAsync(bool stock)
    {
        var retainedModel = new ProbeModel();
        var closed = new List<(string Label, WeakReference Reference)>();
        for (int i = 0; i < EditorRuns; i++)
        {
            var (view, editor) = OpenAndCloseView(stock, retainedModel, i);
            closed.Add(($"closed view {i}", view));
            closed.Add(($"closed editor {i}", editor));
        }

        await RequireCollectedAsync(closed);
        var activeDraft = retainedModel.Leaf!;
        activeDraft.SetExternalError("Validation after editor close");
        HeadlessWindow.Pump();
        GC.KeepAlive(retainedModel);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference View, WeakReference Editor) OpenAndCloseView(bool stock, ProbeModel model, int sequence)
    {
        var view = CreateView(stock);
        view.DataContext = model;
        var editor = AppSmoke.Named<TextBox>(view, "Delayed");
        using (var host = new HeadlessWindow(view, 460, 320))
        {
            var draft = model.Leaf!;
            Require(editor.IsLoaded && editor.Text == draft.Query, "The editor is loaded with its active binding.");
            StageEdits(draft, AppSmoke.Named<TextBox>(view, "Number"), editor, $"Pending on closing editor {sequence}");
        }

        Require(!editor.IsLoaded, "Disposing the host unloads the editor.");
        return (new WeakReference(view), new WeakReference(editor));
    }

    private static async Task RequireCollectedAsync(List<(string Label, WeakReference Reference)> candidates)
    {
        // Let delayed writes, image/layout queues and weak-event cleanup drain before checking GC roots.
        for (int pass = 0; pass < 8; pass++)
        {
            await Task.Delay(pass == 0 ? 150 : 100);
            HeadlessWindow.Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            if (candidates.All(candidate => !candidate.Reference.IsAlive))
                return;
        }

        var survivors = candidates.Where(candidate => candidate.Reference.IsAlive).Select(candidate => candidate.Label);
        throw new InvalidOperationException($"Still retained after unloading or source replacement: {string.Join(", ", survivors)}.");
    }

    private static UserControl CreateView(bool stock) => stock ? new StockProbes() : new CompiledProbes();

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
