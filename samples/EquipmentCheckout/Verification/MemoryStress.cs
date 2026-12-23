#if CHECKOUT_VERIFY_COMPONENTS
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using Microsoft.EntityFrameworkCore;

namespace EquipmentCheckout.Verification;

internal static class MemoryStress
{
    private const int CyclesPerBatch = 50;
    private const int EditsPerCycle = 20;

    internal static async Task RunAsync()
    {
        var count = Environment.GetEnvironmentVariable("CHECKOUT_MEMORY_BATCHES") ?? "10";
        if (!int.TryParse(count, out var batches) || batches < 1)
            throw new ArgumentException("CHECKOUT_MEMORY_BATCHES must be a positive integer.");

        // Use a fresh process per variant when comparing private bytes.
        var variant = Environment.GetEnvironmentVariable("CHECKOUT_MEMORY_VARIANT");
        if (variant is not (null or "stock" or "compiled"))
            throw new ArgumentException("CHECKOUT_MEMORY_VARIANT must be stock or compiled.");
        if (variant is null or "stock")
            await RunVariantAsync(stock: true, batches);
        if (variant is null or "compiled")
            await RunVariantAsync(stock: false, batches);
    }

    private static async Task RunVariantAsync(bool stock, int batches)
    {
#if CHECKOUT_DIRECT_TWOWAY
        string variant = stock ? "stock" : "compiled-direct";
#elif CHECKOUT_DIRECT
        string variant = stock ? "stock" : "compiled-direct-read";
#else
        string variant = stock ? "stock" : "compiled";
#endif
        // No provider, connection or disk access. Only editing and Cancel are exercised.
        var repository = new CheckoutRepository(new DbContextOptions<CheckoutDb>());
        var mounted = new CheckoutViewModel(repository);
        var neverMounted = new CheckoutViewModel(repository);
        using var process = Process.GetCurrentProcess();
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"{variant}: warm-up + {batches} batches, each with {CyclesPerBatch} mounted and " +
            $"{CyclesPerBatch} never-mounted editors, {CyclesPerBatch * EditsPerCycle} two-way edits.");

        var retired = new List<(string Label, WeakReference Reference)>();
        long initialLive = 0, initialPrivate = 0;
        for (int batch = 0; batch <= batches; batch++)
        {
            long before = GC.GetTotalAllocatedBytes(precise: true);
            for (int i = 0; i < CyclesPerBatch; i++)
                Exercise(stock, repository, mounted, neverMounted, retired, i);
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

            // Collection is the assertion. Heap and process totals include WPF and runtime caches.
            await BindingLifetimeSmoke.RequireCollectedAsync(retired);
            int collected = retired.Count;
            retired.Clear();
            HeadlessWindow.Pump();
            long live = GC.GetTotalMemory(forceFullCollection: true);
            process.Refresh();
            long privateBytes = process.PrivateMemorySize64;
            if (batch == 0)
                (initialLive, initialPrivate) = (live, privateBytes);
            Console.WriteLine($"{variant} batch={batch} elapsed_ms={timer.ElapsedMilliseconds} collected={collected} " +
                $"allocated_bytes={allocated} managed_bytes={live} managed_delta={live - initialLive} " +
                $"private_bytes={privateBytes} private_delta={privateBytes - initialPrivate}");
        }
        GC.KeepAlive(mounted);
        GC.KeepAlive(neverMounted);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Exercise(bool stock, CheckoutRepository repository, CheckoutViewModel mounted,
        CheckoutViewModel neverMounted, List<(string, WeakReference)> retired, int cycle)
    {
        UserControl CreateEditor() => stock ? new StockEditor() : new CompiledEditor();

        // A discarded editor never receives an unload or presentation-source disconnect.
        var unused = CreateEditor();
        unused.DataContext = neverMounted;
        retired.Add(($"never-mounted view {cycle}", new(unused)));
        retired.Add(($"never-mounted field {cycle}", new(AppSmoke.Named<TextBox>(unused, "EquipmentField"))));

        var view = CreateEditor();
        var transient = new CheckoutViewModel(repository);
        view.DataContext = transient;
        var field = AppSmoke.Named<TextBox>(view, "EquipmentField");
        using (var host = new HeadlessWindow(view, 520, 620))
        {
            var binding = field.GetBindingExpression(TextBox.TextProperty);
#if CHECKOUT_DIRECT_TWOWAY
            bool expectedRoute = stock ? binding?.ParentBinding.Path.Path == "Draft.Equipment" : binding is null;
#else
            bool expectedRoute = binding?.ParentBinding.Path.Path == (stock ? "Draft.Equipment" : "(0).(1)");
#endif
            AppSmoke.Require(field.IsLoaded && expectedRoute, $"{view.GetType().Name} must use the expected edit binding.");
            retired.Add(($"replaced draft {cycle}", new(transient.Draft)));
            var quantity = AppSmoke.Named<TextBox>(view, "QuantityField");
            AppSmoke.SetText(quantity, "oops");
            AppSmoke.Require(Validation.GetHasError(quantity), "The old draft must have a validation error.");
            transient.CancelCommand.Execute(null);
            HeadlessWindow.Pump();
            AppSmoke.Require(!Validation.GetHasError(quantity), "Cancel must clear validation on draft replacement.");

            retired.Add(($"replaced model {cycle}", new(transient)));
            view.DataContext = mounted;
            HeadlessWindow.Pump();
            for (int edit = 0; edit < EditsPerCycle; edit++)
            {
                mounted.Draft.Equipment = $"Camera {edit}";
                AppSmoke.Require(field.Text == mounted.Draft.Equipment, "The retained draft must refresh the editor.");
                string value = $"Meter {edit}";
                field.SetCurrentValue(TextBox.TextProperty, value);
                AppSmoke.Require(mounted.Draft.Equipment == value, "The editor must write to the retained draft.");
            }
        }
        AppSmoke.Require(!field.IsLoaded, "Closing the hidden host must unload its editor.");
        retired.Add(($"unloaded view {cycle}", new(view)));
        retired.Add(($"unloaded field {cycle}", new(field)));
    }
}
#endif
