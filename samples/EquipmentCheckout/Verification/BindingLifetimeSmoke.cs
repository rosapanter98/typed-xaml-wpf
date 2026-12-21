using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace EquipmentCheckout.Verification;

internal static class BindingLifetimeSmoke
{
    private const int DraftSwaps = 12;
    private const int EditorRuns = 8;
    private const int RecycledRows = 8;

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
                await CheckRecycledRowsAsync(stock);
                Console.WriteLine($"{variant}: collected {DraftSwaps} replaced drafts on a live root, " +
                    $"{DraftSwaps} retired roots with their drafts, {EditorRuns} unloaded views and editors with pending edits, " +
                    $"and {RecycledRows} retired virtualized rows plus a replaced ItemsSource.");
            }
            catch (Exception error)
            {
                failures.Add($"{variant}: {error.Message}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    internal static int RunWindowProbe()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.InvokeAsync(async () =>
        {
            var failures = new List<string>();
            // Keep the same model alive across every window in both variants.
            var retainedModel = new ProbeModel();
            foreach (bool stock in new[] { true, false })
            {
                string variant = stock ? "stock" : "compiled";
                try
                {
                    var closed = new List<(string Label, WeakReference Reference)>();
                    for (int i = 0; i < EditorRuns; i++)
                        closed.AddRange(ShowAndCloseWindow(stock, retainedModel, i));

                    await RequireCollectedAsync(closed);
                    retainedModel.Leaf!.SetExternalError("Validation after closing windows");
                    HeadlessWindow.Pump();
                    Console.WriteLine($"{variant}: collected {EditorRuns} closed WPF windows, their views, " +
                        "and their editors with the shared model alive.");
                }
                catch (Exception error)
                {
                    failures.Add($"{variant}: {error}");
                }
            }

            GC.KeepAlive(retainedModel);
            foreach (string failure in failures)
                Console.Error.WriteLine(failure);
            app.Shutdown(failures.Count == 0 ? 0 : 1);
        });
        return app.Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Label, WeakReference Reference)[] ShowAndCloseWindow(bool stock, ProbeModel model, int sequence)
    {
        var view = CreateView(stock);
        var editor = AppSmoke.Named<TextBox>(view, "Delayed");
        var window = new Window
        {
            Width = 460,
            Height = 320,
            ShowActivated = false,
            ShowInTaskbar = false,
            DataContext = model,
            Content = view
        };
        bool closed = false;
        window.Closed += (_, _) => closed = true;

        try
        {
            window.Show();
            HeadlessWindow.Pump();
            var handle = new WindowInteropHelper(window).Handle;
            var draft = model.Leaf!;
            var binding = editor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
            Require(window.IsVisible && view.IsLoaded && editor.IsLoaded && handle != IntPtr.Zero &&
                ReferenceEquals(PresentationSource.FromVisual(view), HwndSource.FromHwnd(handle)),
                "The view and editor are loaded in the real WPF Window's HWND.");
            Require(ReferenceEquals(view.DataContext, model) && editor.Text == draft.Query &&
#if CHECKOUT_DIRECT
                (stock ? binding?.Path.Path == "Leaf.Query" : binding is null),
#else
                binding?.Path.Path == (stock ? "Leaf.Query" : "(0).(1)"),
#endif
                "The loaded editor uses the expected binding to the retained model.");

            var variant = stock ? "stock" : "compiled";
            StageEdits(draft, AppSmoke.Named<TextBox>(view, "Number"), editor, $"Pending on {variant} window {sequence}");
            Require(!window.IsActive && !view.IsKeyboardFocusWithin,
                "The private window stays nonactivating during the probe.");
        }
        finally
        {
            window.Close();
            HeadlessWindow.Pump();
        }

        Require(closed && !window.IsVisible && !editor.IsLoaded && PresentationSource.FromVisual(view) is null,
            "Closing the actual window unloads its editor and disconnects the presentation source.");
        return [($"closed WPF window {sequence}", new WeakReference(window)),
            ($"view on closed window {sequence}", new WeakReference(view)),
            ($"editor on closed window {sequence}", new WeakReference(editor))];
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
        var sourceBefore = draft.Query;
        delayed.SetCurrentValue(TextBox.TextProperty, pendingText);
        var expression = delayed.GetBindingExpression(TextBox.TextProperty);
        bool pending = expression?.IsDirty == true;
#if CHECKOUT_DIRECT
        // Generated debounce handlers have no BindingExpression. The check above verifies the route.
        pending |= expression is null;
#endif
        Require(pending && delayed.Text == pendingText && draft.Query == sourceBefore &&
            sourceBefore != pendingText,
            $"Expected delayed write '{pendingText}'. Dirty={expression?.IsDirty}, status={expression?.Status}, " +
            $"delay={expression?.ParentBinding.Delay}, editor='{delayed.Text}', source before='{sourceBefore}', after='{draft.Query}'.");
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

    private static async Task CheckRecycledRowsAsync(bool stock)
    {
        var view = CreateView(stock);
        view.DataContext = new ProbeModel();
        var list = AppSmoke.Named<ListBox>(view, "RecycledRows");
        list.Height = 96;
        VirtualizingPanel.SetCacheLength(list, new VirtualizationCacheLength(0));
        using var host = new HeadlessWindow(view, 460, 600);

        Require(VirtualizingPanel.GetIsVirtualizing(list) &&
            VirtualizingPanel.GetVirtualizationMode(list) == VirtualizationMode.Recycling,
            "The list must use recycling virtualization.");
        var items = list.GetBindingExpression(ItemsControl.ItemsSourceProperty);
#if CHECKOUT_DIRECT
        Require(stock ? items?.ParentBinding.Path.Path == "Rows" : items is null,
            "ItemsSource uses the expected stock or direct route.");
#else
        Require(items?.ParentBinding.Path.Path == (stock ? "Rows" : "(0)"),
            "ItemsSource uses the expected stock or compiled binding.");
#endif
        await RequireCollectedAsync(RetireRecycledRows(list, (ProbeModel)view.DataContext, stock));
        Require(list.IsLoaded && ReferenceEquals(list.ItemsSource, ((ProbeModel)view.DataContext).Rows),
            "The same list and ItemsSource stay live while the removed rows are collected.");

        await RequireCollectedAsync(RetireRowSource(view, list));
        GC.KeepAlive(view);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> RetireRecycledRows(ListBox list, ProbeModel model, bool stock)
    {
        var retired = new List<(string, WeakReference)>();
        for (int i = 0; i < RecycledRows; i++)
        {
            var leaving = model.Rows[0];
            ScrollTo(list, leaving);
            var originalEditors = model.Rows.Select(row => list.ItemContainerGenerator.ContainerFromItem(row))
                .OfType<ListBoxItem>()
                .ToDictionary(item => item, item => BindingSmoke.FindChild<TextBox>(item));
            Require(originalEditors.Count > 0 && originalEditors.Count < model.Rows.Count &&
                list.ItemContainerGenerator.ContainerFromItem(leaving) is ListBoxItem leavingContainer &&
                originalEditors[leavingContainer]?.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path ==
                (stock ? "Number" : "(0)"), "The retired row starts with a realized editor on the expected binding path.");

            ProbeLeaf? current = null;
            TextBox? editor = null;
            foreach (int distanceFromEnd in new[] { 1, 14, 6 })
            {
                ScrollTo(list, model.Rows[model.Rows.Count - distanceFromEnd]);
                Require(list.ItemContainerGenerator.ContainerFromItem(leaving) is null,
                    "The original row leaves the realized range when the list scrolls.");
                foreach (var (container, originalEditor) in originalEditors)
                {
                    if (originalEditor is not null && container.DataContext is ProbeLeaf row &&
                        ReferenceEquals(list.ItemContainerGenerator.ContainerFromItem(row), container) &&
                        ReferenceEquals(BindingSmoke.FindChild<TextBox>(container), originalEditor))
                    {
                        current = row;
                        editor = originalEditor;
                        break;
                    }
                }
                if (editor is not null)
                    break;
            }

            if (current is null || editor is null)
                throw new InvalidOperationException("The virtualized list did not reuse a realized row container and its template editor.");
            string currentText = current.Number.ToString();
            leaving.Number = 1000 + i;
            HeadlessWindow.Pump();
            Require(editor.Text == currentText, "PropertyChanged on the retired row cannot update the recycled editor.");
            current.Number = 2000 + i;
            HeadlessWindow.Pump();
            Require(editor.Text == current.Number.ToString(), "The recycled editor receives PropertyChanged from its new row.");

            retired.Add(($"retired virtualized row {i}", new WeakReference(leaving)));
            model.Rows.RemoveAt(0);
            HeadlessWindow.Pump();
        }

        return retired;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> RetireRowSource(UserControl view, ListBox list)
    {
        var previous = (ProbeModel)view.DataContext;
        var replacement = new ProbeModel();
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        previous.Rows.Add(new ProbeLeaf());
        HeadlessWindow.Pump();
        Require(ReferenceEquals(list.ItemsSource, replacement.Rows) && list.Items.Count == replacement.Rows.Count,
            "CollectionChanged on the old ItemsSource cannot change the replacement list.");

        replacement.Rows.Add(new ProbeLeaf());
        HeadlessWindow.Pump();
        Require(list.Items.Count == replacement.Rows.Count,
            "The live list receives CollectionChanged from the replacement collection.");
        return [("previous ListBox DataContext", new WeakReference(previous)),
            ("previous ObservableCollection ItemsSource", new WeakReference(previous.Rows))];
    }

    private static void ScrollTo(ListBox list, ProbeLeaf row)
    {
        list.ScrollIntoView(row);
        list.UpdateLayout();
        HeadlessWindow.Pump();
    }

    internal static async Task RequireCollectedAsync(List<(string Label, WeakReference Reference)> candidates)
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
        throw new InvalidOperationException($"Still retained after unloading, item removal, or source replacement: {string.Join(", ", survivors)}.");
    }

    private static UserControl CreateView(bool stock) => stock ? new StockProbes() : new CompiledProbes();

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
