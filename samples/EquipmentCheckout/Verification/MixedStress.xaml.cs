using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
#if CHECKOUT_CONTROLS_27
using TypedXaml.Wpf.Controls;
#endif
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed partial class StressLoan : ObservableObject
{
    [ObservableProperty] public partial string Equipment { get; set; } = "Meter";
    [ObservableProperty] public partial bool? Returned { get; set; }
    [ObservableProperty] public partial double Charge { get; set; }
    [ObservableProperty] public partial DateTime? Due { get; set; }
    [ObservableProperty] public partial CheckoutDraft? Selected { get; set; }
    [ObservableProperty] public partial CheckoutDraft? StockSelected { get; set; }
    [ObservableProperty] public partial string? Key { get; set; }
    [ObservableProperty] public partial string? StockKey { get; set; }
    [ObservableProperty] public partial string Input { get; set; } = "";
    [ObservableProperty] public partial string StockInput { get; set; } = "";
    [ObservableProperty] public partial bool Flag { get; set; }
    [ObservableProperty] public partial bool StockFlag { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial bool Expanded { get; set; }
    [ObservableProperty] public partial int Position { get; set; } = 2;
    [ObservableProperty] public partial int StockPosition { get; set; } = 2;
    [ObservableProperty] public partial ProbeLeaf ValidationSource { get; set; } = new();
    public LoanSearchDraft Search { get; } = new();
    [ObservableProperty] public partial ObservableCollection<CheckoutDraft> Loans { get; set; } = new(
        Enumerable.Range(0, 200).Select(i => new CheckoutDraft { Equipment = $"Loan {i}" }));
}

public partial class MixedStress : UserControl
{
    public MixedStress() => InitializeComponent();

    private void Consume(object sender, RoutedEventArgs args) => args.Handled = true;

    private async Task CheckCascadeAsync(StressLoan loan)
    {
        void ReturnEquipment(object sender, RoutedEventArgs args)
        {
            ConsumedText.SetCurrentValue(TextBox.TextProperty, "returned");
            OnBlur.SetCurrentValue(TextBox.TextProperty, "Checked");
            OnBlur.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
            Delayed.SetCurrentValue(TextBox.TextProperty, "history");
            Level.SetCurrentValue(Slider.ValueProperty, 85d);
            Picker.SetCurrentValue(ComboBox.SelectedIndexProperty, 7);
            ByIndex.SetCurrentValue(ComboBox.SelectedIndexProperty, 7);
            StockText.SetCurrentValue(TextBox.TextProperty, "returned");
            StockPicker.SetCurrentValue(ComboBox.SelectedIndexProperty, 7);
            StockIndex.SetCurrentValue(ComboBox.SelectedIndexProperty, 7);
        }

        Check.Checked += ReturnEquipment;
        try { loan.Returned = true; }
        finally { Check.Checked -= ReturnEquipment; }

        for (int i = 0; i < 100 && loan.Query != "history"; i++)
            await Task.Delay(20);
        Require(loan.Input == "returned" && loan.Input == loan.StockInput && loan.Note == "Checked" &&
            loan.Query == "history" && loan.Charge == 85,
            "A model-driven check must let the return handler update immediate, focus-loss and delayed editors.");
        Require(ReferenceEquals(loan.Selected, loan.Loans[7]) && ReferenceEquals(loan.StockSelected, loan.Selected) &&
            loan.Position == 7 && loan.Position == loan.StockPosition,
            "Selections changed by the return handler must reach the model.");
    }

    private async Task CheckHandledEditsAsync(StressLoan loan)
    {
        ConsumedText.SetCurrentValue(TextBox.TextProperty, "Lens");
        StockText.SetCurrentValue(TextBox.TextProperty, "Lens");
        ConsumedFlag.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        StockFlag.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(loan.StockInput == "Lens" && loan.Input == loan.StockInput && loan.StockFlag && loan.Flag,
            "Handled TextChanged and Checked must still update both models.");
        OnBlur.SetCurrentValue(TextBox.TextProperty, "note");
        Delayed.SetCurrentValue(TextBox.TextProperty, "filter");
        Require(loan.Note == "" && loan.Query == "", "Pending edits committed too early.");
        OnBlur.RaiseEvent(new RoutedEventArgs(LostFocusEvent) { Handled = true });
        Require(loan.Note == "", "A handled focus event must not commit a pending edit.");
        OnBlur.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
        Delayed.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
        Require(loan.Note == "note", "Handled TextChanged must still mark the editor dirty.");
        // WPF Delay runs on its timer. The direct editor can flush on focus loss.
        for (int i = 0; i < 100 && loan.Query != "filter"; i++)
            await Task.Delay(20);
        Require(loan.Query == "filter", "Handled TextChanged must still schedule the delayed write.");
    }

    private void CheckEdits(StressLoan loan)
    {
        var selected = loan.Loans[2];
        void CheckPosition(int expected)
        {
            HeadlessWindow.Pump();
            Require(ReferenceEquals(selected, StockIndex.SelectedItem) && ReferenceEquals(selected, ByIndex.SelectedItem) &&
                StockIndex.SelectedIndex == expected && loan.StockPosition == expected &&
                ByIndex.SelectedIndex == expected && loan.Position == expected,
                $"Selected row moved to {expected}, WPF {StockIndex.SelectedIndex}/{loan.StockPosition}, typed {ByIndex.SelectedIndex}/{loan.Position}.");
        }

        loan.Loans.Insert(0, new CheckoutDraft { Equipment = "Inserted" });
        CheckPosition(3);
        loan.Loans.Move(3, 5);
        CheckPosition(5);
        loan.Loans.RemoveAt(0);
        CheckPosition(4);
        foreach (var picker in new[] { Picker, StockPicker, ByKey, StockKey, ByIndex, StockIndex })
            picker.SetCurrentValue(ComboBox.SelectedIndexProperty, 6);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(loan.Selected, loan.Loans[6]) && ReferenceEquals(loan.StockSelected, loan.Selected) &&
            loan.Key == loan.Loans[6].Equipment && loan.StockKey == loan.Key && loan.Position == 6 && loan.StockPosition == 6,
            "Item, value and index must update even when selection events are handled.");

        loan.Loans = new(loan.Loans.Select(item => new CheckoutDraft { Equipment = item.Equipment }));
        HeadlessWindow.Pump();
        Require(StockPicker.SelectedItem is null && Picker.SelectedItem is null &&
            loan.StockSelected is null && loan.Selected is null &&
            StockKey.SelectedValue is null && ByKey.SelectedValue is null &&
            loan.StockKey is null && loan.Key is null, "Replacing the list must retire the selected item and key.");
        Require(StockIndex.SelectedIndex == -1 && ByIndex.SelectedIndex == -1 &&
            loan.Position == -1 && loan.StockPosition == -1, "Replacing the list must clear the removed selection.");
        loan.StockPosition = loan.Position = 2;
        selected = loan.Loans[2];
        CheckPosition(2);

        var previous = loan.ValidationSource;
        previous.Number = 19;
        previous.SetExternalError("Quantity conflict");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(StockQuantity) && Validation.GetHasError(Quantity),
            "Both quantities must show notify-data errors without explicit validation flags.");
        Require(QuantityPreview.Text == Quantity.Text && !Validation.GetHasError(QuantityPreview),
            "A display-only preview with validation disabled must still update.");
        loan.ValidationSource = new();
        HeadlessWindow.Pump();
        previous.SetExternalError("Retired");
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(StockQuantity) && !Validation.GetHasError(Quantity),
            "A retired draft must not leave validation errors on the current draft.");

        foreach (var box in new[] { StockFilter, Filter })
        {
            box.SetCurrentValue(TextBox.TextProperty, "legal");
            box.SetCurrentValue(TextBox.TextProperty, "invalid*");
            HeadlessWindow.Pump();
            Require(loan.Search.Equipment == "legal", $"{box.Name} must preserve the last accepted value.");
            box.SetCurrentValue(TextBox.TextProperty, "recovered");
            HeadlessWindow.Pump();
            Require(loan.Search.Equipment == "recovered", $"{box.Name} must accept edits after rejection.");
        }
    }

    internal static async Task RunAsync()
    {
        int seed = int.Parse(Environment.GetEnvironmentVariable("CHECKOUT_STRESS_SEED") ?? "307");
        int steps = int.Parse(Environment.GetEnvironmentVariable("CHECKOUT_STRESS_STEPS") ?? "2000");
        if (steps < 1) throw new ArgumentOutOfRangeException(nameof(steps));
        Console.WriteLine($"Mixed controls seed={seed} steps={steps}");
        var random = new Random(seed);
        var view = new MixedStress();
        var loans = Enumerable.Range(0, 8).Select(_ => new StressLoan()).ToArray();
        var model = loans[0];
        view.DataContext = model;
        var shell = new Border { Child = view };
        var tabs = new TabControl { Items = { new TabItem { Header = "Loan", Content = shell },
            new TabItem { Header = "History", Content = new TextBlock { Text = "History" } } } };
#if CHECKOUT_CONTROLS_27
        var pin = new PinCodeBox();
        var transition = new TransitionContentControl { DurationMilliseconds = 30, Content = pin };
        var split = new SplitContainer { Pane1 = tabs, Pane2 = transition };
        using var host = new HeadlessWindow(split, 950, 620);
#else
        using var host = new HeadlessWindow(tabs, 950, 620);
#endif
        Require(view.IsLoaded, "The mixed editor must be mounted.");
#if CHECKOUT_DIRECT
        static void ExpectDirect(FrameworkElement target, DependencyProperty property) =>
            Require(!BindingOperations.IsDataBound(target, property), $"Expected direct assignment for {target.Name}.{property.Name}.");
        static void ExpectWpf(FrameworkElement target, DependencyProperty property) =>
            Require(BindingOperations.IsDataBound(target, property), $"Expected WPF binding for {target.Name}.{property.Name}.");

        Action<FrameworkElement, DependencyProperty> expectEditor = DirectEditors ? ExpectDirect : ExpectWpf;
        expectEditor(view.Editor, TextBox.TextProperty);
        expectEditor(view.Check, CheckBox.IsCheckedProperty);
        expectEditor(view.Filter, TextBox.TextProperty);
        expectEditor(view.OnBlur, TextBox.TextProperty);
        ExpectDirect(view.QuantityPreview, TextBlock.TextProperty);
        ExpectDirect(view.Selection, TextBlock.TextProperty);
        ExpectDirect(view.NamedEcho, TextBlock.TextProperty);
        ExpectWpf(view.InputLength, TextBlock.TextProperty);

        // WPF preserves validation and source update order for XAML handlers on the write event.
        // OnBlur handles TextChanged but writes on LostFocus, so it can still use a direct writer.
        ExpectWpf(view.Quantity, TextBlock.TextProperty);
        ExpectWpf(view.Level, Slider.ValueProperty);
        ExpectWpf(view.Calendar, DatePicker.SelectedDateProperty);
        ExpectWpf(view.ConsumedText, TextBox.TextProperty);
        ExpectWpf(view.ConsumedFlag, CheckBox.IsCheckedProperty);
        ExpectWpf(view.Delayed, TextBox.TextProperty);
        ExpectWpf(view.Details, Expander.IsExpandedProperty);
        ExpectWpf(view.ByIndex, ComboBox.SelectedIndexProperty);
        ExpectWpf(view.Picker, ComboBox.SelectedItemProperty);
        ExpectWpf(view.ByKey, ComboBox.SelectedValueProperty);
        foreach (var picker in new[] { view.Picker, view.ByKey, view.ByIndex })
            ExpectWpf(picker, ItemsControl.ItemsSourceProperty);
#endif
        var cascade = new StressLoan();
        view.DataContext = cascade;
        await view.CheckCascadeAsync(cascade);
        view.DataContext = model;
        HeadlessWindow.Pump();
        await view.CheckHandledEditsAsync(model);
        view.CheckEdits(model);
        var recent = new Queue<string>();
        for (int i = 0; i < steps; i++)
        {
            int choice = random.Next(16);
            recent.Enqueue($"{i}:{choice}");
            if (recent.Count > 10) recent.Dequeue();
            try
            {
                switch (choice)
                {
                    case 0:
                        view.Editor.SetCurrentValue(TextBox.TextProperty, $"Camera {i} 機材");
                        Require(model.Equipment == view.Editor.Text, "Text write failed.");
                        break;
                    case 1:
                        double value = random.Next(101);
                        view.Level.SetCurrentValue(Slider.ValueProperty, value);
                        Require(model.Charge == value, "Slider write failed.");
                        break;
                    case 2:
                        bool? state = random.Next(3) switch { 0 => null, 1 => true, _ => false };
                        view.Check.SetCurrentValue(CheckBox.IsCheckedProperty, state);
                        Require(model.Returned == state, "Three-state write failed.");
                        break;
                    case 3:
                        DateTime? date = i % 3 == 0 ? null : new DateTime(2026, 1, 1).AddDays(random.Next(365));
                        view.Calendar.SetCurrentValue(DatePicker.SelectedDateProperty, date);
                        Require(model.Due == date, "Date write failed.");
                        break;
                    case 4:
                        var selected = model.Loans[random.Next(model.Loans.Count)];
                        view.Picker.SetCurrentValue(ComboBox.SelectedItemProperty, selected);
                        Require(ReferenceEquals(model.Selected, selected), "Selection write failed.");
                        break;
                    case 5:
                        model.Loans.Move(random.Next(model.Loans.Count), 0);
                        break;
                    case 6:
                        view.Details.SetCurrentValue(Expander.IsExpandedProperty, !model.Expanded);
                        Require(view.Details.IsExpanded == model.Expanded, "Expander write failed.");
                        break;
                    case 7:
                        if (i % 2 == 0) view.DataContext = null;
                        model = loans[random.Next(loans.Length)];
                        view.DataContext = model;
                        break;
                    case 8:
                        if (i % 3 == 0 && model.Selected is { } loan) loan.Equipment = $"Renamed {i}";
                        else model.Selected = i % 2 == 0 ? null : model.Loans[0];
                        break;
                    case 9:
                        tabs.SelectedIndex = 1;
                        HeadlessWindow.Pump();
                        model.Equipment = $"Offline {i}";
                        tabs.SelectedIndex = 0;
                        break;
                    case 10:
                        shell.Child = null;
                        model.Charge = random.Next(101);
                        shell.Child = view;
                        break;
                    case 11:
                        view.Picker.IsDropDownOpen = true;
                        HeadlessWindow.Pump();
                        view.Picker.IsDropDownOpen = false;
                        break;
                    case 12:
                        await Task.Run(() => model.Equipment = $"Worker {i}");
                        // WPF can split worker notifications across several ContextIdle
                        // callbacks. Assert after those batches, even with a busy editor.
                        await view.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        break;
                    case 13:
                        model.Loans[random.Next(model.Loans.Count)] = new CheckoutDraft { Equipment = $"New {i}" };
                        break;
                    case 14:
#if CHECKOUT_CONTROLS_27
                        split.Orientation = i % 2 == 0 ? Orientation.Horizontal : Orientation.Vertical;
                        split.IsPane2Collapsed = !split.IsPane2Collapsed;
                        transition.Content = transition.Content == pin ? new TextBlock { Text = model.Equipment } : pin;
                        pin.Length = random.Next(1, 10);
                        pin.Code = new string('7', pin.Length);
                        Require(pin.Code.Length == pin.Length, "PIN length changed.");
#endif
                        shell.MaxWidth = random.Next(180, 451);
                        break;
                    default:
                        model.Equipment = $"Meter {i}";
                        model.Expanded = !model.Expanded;
                        model.Returned = null;
                        model.Due = null;
                        break;
                }
                HeadlessWindow.Pump();
                Require(view.IsLoaded && view.Editor.Text == model.Equipment && view.Echo.Text == model.Equipment,
                    $"Loaded={view.IsLoaded}, model='{model.Equipment}', editor='{view.Editor.Text}', WPF='{view.Echo.Text}'.");
                Require(view.NamedEcho.Text == view.Editor.Text &&
                    view.InputLength.Text == view.ConsumedText.Text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Named reads lost the current editor or missed a handled change.");
                Require(view.Check.IsChecked == model.Returned && view.Calendar.SelectedDate == model.Due &&
                    view.Level.Value == model.Charge && view.Gauge.Value == model.Charge &&
                    view.Details.IsExpanded == model.Expanded, "Editor values diverged.");
                Require(view.ByIndex.SelectedIndex == model.Position && model.Position == model.StockPosition &&
                    view.StockIndex.SelectedIndex == model.StockPosition &&
                    ReferenceEquals(view.ByIndex.SelectedItem, view.StockIndex.SelectedItem),
                    $"Selection index diverged: WPF {view.StockIndex.SelectedIndex}/{model.StockPosition}, typed {view.ByIndex.SelectedIndex}/{model.Position}.");
                Require(ReferenceEquals(view.Picker.ItemsSource, model.Loans) &&
                    ReferenceEquals(view.Picker.SelectedItem, model.Selected) &&
                    view.Selection.Text == (model.Selected?.Equipment ?? "None"), "Selection diverged.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Seed {seed}, recent step:operation {string.Join(", ", recent)}", ex);
            }
        }
        Console.WriteLine($"PASS  {steps} mixed control operations, seed={seed}.");
    }
}
