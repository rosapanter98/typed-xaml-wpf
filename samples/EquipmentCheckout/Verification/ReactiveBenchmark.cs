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

// Both implementations use the same public contracts, subscribers and values.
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
        var typedForm = new ReactiveReceipt { Borrower = "Ada", Equipment = "Camera", Quantity = 1 };
        var toolkitForm = new ToolkitReceipt { Borrower = "Ada", Equipment = "Camera", Quantity = 1 };
        for (int round = 0; round <= 10; round++)
        {
            if (round % 2 == 0) MeasureForm("TypedXaml", typedForm, round);
            MeasureForm("Toolkit", toolkitForm, round);
            if (round % 2 != 0) MeasureForm("TypedXaml", typedForm, round);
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
        // Keep the address valid while editing. This isolates rule evaluation
        // from producing messages and publishing error transitions.
        bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            set(i % 2 == 0 ? "grace@example.org" : "ada@example.org");
            if (address.HasErrors) throw new InvalidOperationException($"{name}: valid address rejected.");
        }
        var validMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var validBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (round > 0)
            Console.WriteLine(JsonSerializer.Serialize(new { name, round, count, validationMs, validationBytes, validMs, validBytes }));
    }

#if CHECKOUT_VERIFY_REACTIVE
    private static void MeasureForm<T>(string name, T form, int round)
        where T : class, IReceiptEdits, INotifyDataErrorInfo, INotifyPropertyChanged
    {
        const int count = 5_000;
        int emails = 0, notes = 0, errors = 0, invalid = 0;
        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(form.Email)) emails++;
            if (e.PropertyName == nameof(form.Note)) notes++;
        }
        void OnErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
        {
            if (e.PropertyName != nameof(form.Email))
                throw new InvalidOperationException($"{name}: unexpected errors for {e.PropertyName}.");
            errors++;
        }

        form.PropertyChanged += OnPropertyChanged;
        form.ErrorsChanged += OnErrorsChanged;
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            form.Email = i % 2 == 0 ? "bad" : "ada@example.org";
            form.Note = i % 2 == 0 ? "Send" : "Print";
            if (form.HasErrors) invalid++;
        }
        var formMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var formBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        form.ErrorsChanged -= OnErrorsChanged;
        form.PropertyChanged -= OnPropertyChanged;
        if (emails != count || notes != count || errors != count || invalid != count / 2 ||
            form.HasErrors || form.Email != "ada@example.org" || form.Note != "Print")
            throw new InvalidOperationException($"{name}: edits {emails}/{notes}, errors {errors}, invalid {invalid}.");
        if (round > 0)
            Console.WriteLine(JsonSerializer.Serialize(new { name, round, count, formMs, formBytes }));
    }
#endif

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
internal interface IReceiptEdits
{
    string? Email { get; set; }
    string? Note { get; set; }
}

// Hold the other fields valid so only changing Email can raise ErrorsChanged.
internal sealed partial class ReactiveReceipt : IReceiptEdits
{
    [State, Required, EmailAddress] public partial string? Email { get; set; }
    [State, Required] public partial string? Borrower { get; set; }
    [State, Required, StringLength(80)] public partial string? Equipment { get; set; }
    [State, Range(1, 99)] public partial int Quantity { get; set; }
    [State] public partial string? Note { get; set; }
}

internal sealed partial class ToolkitReceipt : ObservableValidator, IReceiptEdits
{
    [ObservableProperty, NotifyDataErrorInfo, Required, EmailAddress] public partial string? Email { get; set; }
    [ObservableProperty, NotifyDataErrorInfo, Required] public partial string? Borrower { get; set; }
    [ObservableProperty, NotifyDataErrorInfo, Required, StringLength(80)] public partial string? Equipment { get; set; }
    [ObservableProperty, NotifyDataErrorInfo, Range(1, 99)] public partial int Quantity { get; set; }
    [ObservableProperty] public partial string? Note { get; set; }
}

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
