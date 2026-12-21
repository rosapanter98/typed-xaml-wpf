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
    [ObservableProperty] public partial bool Expanded { get; set; }
    public ObservableCollection<CheckoutDraft> Loans { get; } = new(
        Enumerable.Range(0, 200).Select(i => new CheckoutDraft { Equipment = $"Loan {i}" }));
}

public partial class MixedStress : UserControl
{
    public MixedStress() => InitializeComponent();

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
        Require(!BindingOperations.IsDataBound(view.Picker, ComboBox.SelectedItemProperty) &&
            !BindingOperations.IsDataBound(view.Editor, TextBox.TextProperty), "Expected direct paths.");
#endif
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
                    "Editor or WPF echo diverged.");
                Require(view.Check.IsChecked == model.Returned && view.Calendar.SelectedDate == model.Due &&
                    view.Level.Value == model.Charge && view.Gauge.Value == model.Charge &&
                    view.Details.IsExpanded == model.Expanded, "Editor values diverged.");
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
