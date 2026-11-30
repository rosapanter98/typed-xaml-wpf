using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class SupplierInspection : ObservableObject
{
    private bool cleared;

    public bool Cleared
    {
        get => cleared;
        set => SetProperty(ref cleared, value);
    }
}

public sealed class AsyncSupplierDraft(string depot, string warehouse) : ObservableObject
{
    private readonly int dispatcherThread = Environment.CurrentManagedThreadId;
    private readonly TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> readsStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> readsReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> contactWriteStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> releaseContactWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> contactWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int readCount;
    private int returnCount;
    private string contact = "Supplier desk";

    private SupplierInspection? warehouseInspection;

    public SupplierInspection DepotInspection { get; } = new();

    public SupplierInspection? WarehouseInspection
    {
        get => warehouseInspection;
        set => SetProperty(ref warehouseInspection, value);
    }

    public string Depot { get; } = depot;

    public string Warehouse
    {
        get
        {
            if (Environment.CurrentManagedThreadId == dispatcherThread)
                throw new InvalidOperationException("The asynchronous supplier was read on the UI thread.");
            if (Interlocked.Increment(ref readCount) == 2)
                readsStarted.SetResult(true);
            if (!release.Task.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("The test did not release the supplier reads.");
            if (Interlocked.Increment(ref returnCount) == 2)
                readsReturned.SetResult(true);
            return warehouse;
        }
    }

    public string Contact
    {
        get => contact;
        set
        {
            var thread = Environment.CurrentManagedThreadId;
            contactWriteStarted.TrySetResult(thread);
            if (!releaseContactWrite.Task.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException("The test did not release the contact write.");
            SetProperty(ref contact, value);
            contactWritten.TrySetResult(thread);
        }
    }

    internal Task ReadsStarted => readsStarted.Task;
    internal Task ReadsReturned => readsReturned.Task;
    internal Task<int> ContactWriteStarted => contactWriteStarted.Task;
    internal Task<int> ContactWritten => contactWritten.Task;
    internal void ReleaseContactWrite() => releaseContactWrite.TrySetResult(true);
    internal void Release() => release.TrySetResult(true);
}

public partial class StockAsyncSupplierProbe : UserControl
{
    public StockAsyncSupplierProbe() => InitializeComponent();
}

public partial class CompiledAsyncSupplierProbe : UserControl
{
    public CompiledAsyncSupplierProbe() => InitializeComponent();
}

internal static class CheckoutAsyncSupplierSmoke
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static async Task RunAsync(bool stockOnly = false)
    {
        await RunVariantAsync(new StockAsyncSupplierProbe(), "stock", compiled: false);
        if (!stockOnly)
            await RunVariantAsync(new CompiledAsyncSupplierProbe(), "compiled", compiled: true);
    }

    private static async Task RunVariantAsync(UserControl view, string variant, bool compiled)
    {
        var original = new AsyncSupplierDraft("Original depot", "Original warehouse");
        var retired = new AsyncSupplierDraft("Retired depot", "Retired warehouse");
        var replacement = new AsyncSupplierDraft("Current depot", "Current warehouse");
        var successor = new AsyncSupplierDraft("Next depot", "Next warehouse");
        successor.Release();
        var priority = AppSmoke.Named<TextBlock>(view, "Supplier");
        var direct = AppSmoke.Named<TextBlock>(view, "DirectSupplier");
        var contact = AppSmoke.Named<TextBox>(view, "ContactEditor");
        var dispatcherThread = Environment.CurrentManagedThreadId;
        var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            ?? throw new InvalidOperationException("TextBlock.Text has no descriptor.");
        var staleValueAppeared = false;
        EventHandler track = (_, _) =>
            staleValueAppeared |= priority.Text == "Retired warehouse" || direct.Text == "Retired warehouse";
        descriptor.AddValueChanged(priority, track);
        descriptor.AddValueChanged(direct, track);
        try
        {
            view.DataContext = original;
            using var window = new HeadlessWindow(view, 300, 120);

            ExerciseInspectionEditor(AppSmoke.Named<CheckBox>(view, "Inspection"), original, compiled);
            Console.WriteLine($"{variant}: a default-mode PriorityBinding preserves explicit save, automatic fallback writes, and source isolation.");

            await ExerciseDelayedInspectionEditorAsync(AppSmoke.Named<CheckBox>(view, "DelayedInspection"), original, compiled);
            Console.WriteLine($"{variant}: queued inspection edits stay isolated across PriorityBinding promotion and demotion.");

            var priorityExpression = BindingOperations.GetPriorityBindingExpression(priority, TextBlock.TextProperty)
                ?? throw new InvalidOperationException("The primary target must have a native PriorityBinding.");
            var primary = (BindingExpression)priorityExpression.BindingExpressions[0];
            var directExpression = direct.GetBindingExpression(TextBlock.TextProperty)
                ?? throw new InvalidOperationException("The direct target must have a native Binding.");
            Require(primary.ParentBinding.IsAsync && directExpression.ParentBinding.IsAsync &&
                    primary.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                    directExpression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "Both warehouse paths must use native asynchronous reads and the expected path kind.");
            await original.ReadsStarted.WaitAsync(Timeout);
            Require(priority.Text == "Original depot" && direct.Text == "Checking supplier",
                "The backup and fallback must stay visible while both primary reads are pending.");
            original.Release();
            await WaitForAsync(() => priority.Text == "Original warehouse" && direct.Text == "Original warehouse");
            Require(ReferenceEquals(priorityExpression.ActiveBindingExpression, primary),
                "Native WPF must promote the completed primary child.");

            view.DataContext = retired;
            HeadlessWindow.Pump();
            await retired.ReadsStarted.WaitAsync(Timeout);
            Require(priority.Text == "Retired depot" && direct.Text == "Checking supplier",
                "A new pending draft must show its own backup and fallback.");
            view.DataContext = replacement;
            HeadlessWindow.Pump();
            Require(priority.Text == "Current depot" && direct.Text == "Checking supplier",
                "Replacing a pending draft must show the new draft's backup immediately.");

            retired.Release();
            await retired.ReadsReturned.WaitAsync(Timeout);
            await replacement.ReadsStarted.WaitAsync(Timeout);
            HeadlessWindow.Pump();
            Require(priority.Text == "Current depot" && direct.Text == "Checking supplier" && !staleValueAppeared,
                "The returned retired values must leave the replacement fallback in place.");
            replacement.Release();
            await WaitForAsync(() => priority.Text == "Current warehouse" && direct.Text == "Current warehouse");
            Require(!staleValueAppeared, "The completed retired reads must never be published.");

            var contactBinding = contact.GetBindingExpression(TextBox.TextProperty)
                ?? throw new InvalidOperationException("The contact must have a native Binding.");
            Require(contactBinding.ParentBinding.IsAsync && contactBinding.ParentBinding.Mode == BindingMode.TwoWay &&
                    contactBinding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The native contact editor must opt into asynchronous TwoWay.");
            await WaitForAsync(() => contact.Text == "Supplier desk");
            contact.SetCurrentValue(TextBox.TextProperty, "Saved to original draft");
            contactBinding.UpdateSource();
            var writerThread = await replacement.ContactWriteStarted.WaitAsync(Timeout);
            Require(writerThread != dispatcherThread && replacement.Contact == "Supplier desk",
                "The setter must begin on a worker and remain blocked until released.");

            view.DataContext = successor;
            HeadlessWindow.Pump();
            await WaitForAsync(() => contact.Text == "Supplier desk");
            replacement.ReleaseContactWrite();
            await replacement.ContactWritten.WaitAsync(Timeout);
            HeadlessWindow.Pump();
            Require(replacement.Contact == "Saved to original draft" && successor.Contact == "Supplier desk" &&
                    contact.Text == "Supplier desk", "An already-started setter finishes on its captured draft without updating the new editor.");

            successor.ReleaseContactWrite();
            contact.SetCurrentValue(TextBox.TextProperty, "Current dispatch");
            contactBinding.UpdateSource();
            writerThread = await successor.ContactWritten.WaitAsync(Timeout);
            Require(writerThread != dispatcherThread && successor.Contact == "Current dispatch" &&
                    replacement.Contact == "Saved to original draft" && original.Contact == "Supplier desk" &&
                    retired.Contact == "Supplier desk", "A subsequent asynchronous write must use the new draft only.");
            Console.WriteLine($"{variant}: async promotion, retired-result isolation, and in-flight TwoWay write isolation passed.");
        }
        finally
        {
            original.Release();
            retired.Release();
            replacement.Release();
            original.ReleaseContactWrite();
            retired.ReleaseContactWrite();
            replacement.ReleaseContactWrite();
            successor.ReleaseContactWrite();
            descriptor.RemoveValueChanged(priority, track);
            descriptor.RemoveValueChanged(direct, track);
        }
    }

    private static void ExerciseInspectionEditor(CheckBox editor, AsyncSupplierDraft draft, bool compiled)
    {
        var priority = BindingOperations.GetPriorityBindingExpression(editor, ToggleButton.IsCheckedProperty)
            ?? throw new InvalidOperationException("Inspection must have a native PriorityBinding.");
        var preferred = (BindingExpression)priority.BindingExpressions[0];
        var backup = (BindingExpression)priority.BindingExpressions[1];
        Require(preferred.ParentBinding.Mode == BindingMode.Default && backup.ParentBinding.Mode == BindingMode.Default &&
                preferred.ParentBinding.UpdateSourceTrigger == UpdateSourceTrigger.Explicit &&
                preferred.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                backup.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
            "Both inspection children must preserve Default and use the authored path kind.");

        Require(ReferenceEquals(priority.ActiveBindingExpression, backup) && editor.IsChecked == false,
            "The editor uses the depot inspection while the warehouse inspection is absent.");
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(draft.DepotInspection.Cleared, "Editing the fallback checkbox updates the depot inspection.");

        var warehouse = new SupplierInspection { Cleared = true };
        draft.WarehouseInspection = warehouse;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(priority.ActiveBindingExpression, preferred) && editor.IsChecked == true,
            "The editor promotes the preferred inspection as soon as it is available.");
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        HeadlessWindow.Pump();
        Require(warehouse.Cleared, "A preferred edit stays pending until an explicit update.");
        priority.UpdateSource();
        HeadlessWindow.Pump();
        Require(!warehouse.Cleared && draft.DepotInspection.Cleared,
            "Editing the promoted checkbox updates only the warehouse inspection.");

        draft.WarehouseInspection = null;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(priority.ActiveBindingExpression, backup) && editor.IsChecked == true,
            "Removing the warehouse inspection restores the current depot value.");
        warehouse.Cleared = true;
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        HeadlessWindow.Pump();
        Require(!draft.DepotInspection.Cleared && warehouse.Cleared,
            "After demotion, edits update the depot without writing to the detached inspection.");
    }

    private static async Task ExerciseDelayedInspectionEditorAsync(CheckBox editor, AsyncSupplierDraft draft, bool compiled)
    {
        const int delay = 300;
        var priority = BindingOperations.GetPriorityBindingExpression(editor, ToggleButton.IsCheckedProperty)
            ?? throw new InvalidOperationException("Delayed inspection must have a native PriorityBinding.");
        var preferred = (BindingExpression)priority.BindingExpressions[0];
        var fallback = (BindingExpression)priority.BindingExpressions[1];
        Require(new[] { preferred, fallback }.All(child => child.ParentBinding.Delay == delay &&
            child.ParentBinding.UpdateSourceTrigger == UpdateSourceTrigger.PropertyChanged &&
            child.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0)),
            "Both inspection children must preserve their delay and use the expected path kind.");

        Require(ReferenceEquals(priority.ActiveBindingExpression, fallback) && editor.IsChecked == false,
            "The delayed editor starts on the unmarked depot inspection.");
        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Require(fallback.IsDirty && !draft.DepotInspection.Cleared, "The depot write stays pending until the delay expires.");
        await WaitForAsync(() => draft.DepotInspection.Cleared);

        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        Require(fallback.IsDirty && draft.DepotInspection.Cleared, "The depot has a queued edit before promotion.");
        var warehouse = new SupplierInspection { Cleared = true };
        draft.WarehouseInspection = warehouse;
        HeadlessWindow.Pump();
        Require(draft.DepotInspection.Cleared && ReferenceEquals(priority.ActiveBindingExpression, preferred) &&
                editor.IsChecked == true, "The available warehouse replaces the pending depot edit.");
        await Task.Delay(delay + 200);
        HeadlessWindow.Pump();
        Require(draft.DepotInspection.Cleared && warehouse.Cleared,
            $"Promoting the preferred source must discard the pending false value. Depot={draft.DepotInspection.Cleared}, warehouse={warehouse.Cleared}.");

        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        Require(preferred.IsDirty && warehouse.Cleared, "The warehouse has a queued edit before demotion.");
        draft.WarehouseInspection = null;
        HeadlessWindow.Pump();
        Require(warehouse.Cleared && ReferenceEquals(priority.ActiveBindingExpression, fallback) &&
                editor.IsChecked == true, "The returning depot replaces the pending warehouse edit.");
        await Task.Delay(delay + 200);
        HeadlessWindow.Pump();
        Require(draft.DepotInspection.Cleared && warehouse.Cleared,
            $"Demoting the preferred source must discard the pending false value. Depot={draft.DepotInspection.Cleared}, warehouse={warehouse.Cleared}.");

        editor.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        Require(fallback.IsDirty && draft.DepotInspection.Cleared, "The surviving depot binding still buffers its next edit.");
        await WaitForAsync(() => !draft.DepotInspection.Cleared);
        Require(warehouse.Cleared, "A completed depot edit does not affect the detached warehouse.");
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}