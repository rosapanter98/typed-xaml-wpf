#if CHECKOUT_VERIFY_COMPONENTS
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TypedXaml.Wpf;

namespace EquipmentCheckout.Verification;

// Both workloads use the same public contracts, subscribers and values.
// The timed region excludes UI rendering, database access and setup.
internal static class ReactiveBenchmark
{
    internal static void Run()
    {
        var typed = new ReactiveLoan();
        var toolkit = new ToolkitLoan();
        var cases = new[]
        {
            new Workload("TypedXaml", typed, i => typed.Count = i, () => typed.DoubleCount,
                typed.ClearCommand, typed.SaveCommand, () => typed.Saves),
            new Workload("Toolkit", toolkit, i => toolkit.Count = i, () => toolkit.DoubleCount,
                toolkit.ClearCommand, toolkit.SaveCommand, () => toolkit.Saves)
        };
        foreach (var workload in cases)
            workload.Measure(0, 10_000);
        for (int round = 1; round <= 10; round++)
        {
            cases[round % 2].Measure(round, 100_000);
            cases[1 - round % 2].Measure(round, 100_000);
        }
#if CHECKOUT_VERIFY_REACTIVE
        var typedAddress = new ReactiveAddress();
        var toolkitAddress = new ToolkitAddress();
        for (int round = 0; round <= 10; round++)
        {
            if (round % 2 == 0) MeasureAddress("TypedXaml", typedAddress, value => typedAddress.Email = value, round);
            MeasureAddress("Toolkit", toolkitAddress, value => toolkitAddress.Email = value, round);
            if (round % 2 != 0) MeasureAddress("TypedXaml", typedAddress, value => typedAddress.Email = value, round);
        }
#endif
    }

    private static void MeasureAddress(string name, INotifyDataErrorInfo address, Action<string> set, int round)
    {
        const int count = 10_000;
        int invalid = 0;
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            set(i % 2 == 0 ? "bad" : "ada@example.org");
            if (address.HasErrors) invalid++;
        }
        var validationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var validationBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (invalid != count / 2 || address.HasErrors)
            throw new InvalidOperationException($"{name}: email validation diverged.");
        if (round > 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { name, round, count, validationMs, validationBytes }));
        }
    }

    private sealed class Workload
    {
        private readonly string name;
        private readonly Action<int> set;
        private readonly Func<int> read;
        private readonly ICommand clear;
        private readonly ICommand save;
        private readonly Func<int> saves;
        private int properties, computed, guards;

        internal Workload(string name, INotifyPropertyChanged model, Action<int> set, Func<int> read,
            ICommand clear, ICommand save, Func<int> saves)
        {
            this.name = name;
            this.set = set;
            this.read = read;
            this.clear = clear;
            this.save = save;
            this.saves = saves;
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == "Count") properties++;
                if (e.PropertyName == "DoubleCount") computed++;
            };
            clear.CanExecuteChanged += (_, _) => guards++;
        }

        internal void Measure(int round, int count)
        {
            set(0);
            properties = computed = guards = 0;
            long sum = 0;
            int allowed = 0;
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (int i = 1; i <= count; i++)
            {
                set(i);
                set(i); // Include no-op writes.
                sum += read();
                if (clear.CanExecute(null)) allowed++;
            }
            var changeMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var changeBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (properties != count || computed != count || guards != count ||
                allowed != count / 2 || sum != (long)count * (count + 1))
                throw new InvalidOperationException($"{name}: notifications {properties}/{computed}/{guards}, allowed {allowed}, sum {sum}.");

            int previous = saves();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
                save.Execute(null);
            var saveMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var saveBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (saves() - previous != count || !save.CanExecute(null))
                throw new InvalidOperationException($"{name}: synchronous Task completions diverged.");
            if (round > 0)
                Console.WriteLine(JsonSerializer.Serialize(new { name, round, count, changeMs, changeBytes, saveMs, saveBytes }));
        }
    }
}

#if CHECKOUT_VERIFY_REACTIVE
internal sealed partial class ReactiveAddress
{
    [State, Required, EmailAddress]
    public partial string? Email { get; set; }
}

internal sealed partial class ToolkitAddress : ObservableValidator
{
    [ObservableProperty, NotifyDataErrorInfo, Required, EmailAddress]
    public partial string? Email { get; set; }
}
#endif

internal sealed partial class ReactiveLoan
{
    [State] private int count;
    public int DoubleCount => Count * 2;
    private bool CanClear() => Count % 2 == 0;
    [Command(CanExecute = nameof(CanClear))] private void Clear() => Count = 0;
    internal int Saves { get; private set; }
    [Command] private Task SaveAsync() { Saves++; return Task.CompletedTask; }
}

internal sealed partial class ToolkitLoan : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DoubleCount)), NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    public partial int Count { get; set; }
    public int DoubleCount => Count * 2;
    private bool CanClear() => Count % 2 == 0;
    [RelayCommand(CanExecute = nameof(CanClear))] private void Clear() => Count = 0;
    internal int Saves { get; private set; }
    [RelayCommand] private Task SaveAsync() { Saves++; return Task.CompletedTask; }
}
#endif
