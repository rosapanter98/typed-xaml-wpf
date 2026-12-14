using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

public partial class CompiledSearchProbe : UserControl
{
    public CompiledSearchProbe() => InitializeComponent();
}

internal static class CheckoutSearchSmoke
{
    internal static async Task RunAsync()
    {
        var draft = new LoanSearchDraft { Results = [new("Camera"), new("Depth sensor"), new("Retired sensor")] };
        await BindingLifetimeSmoke.RequireCollectedAsync(Exercise(draft));
        GC.KeepAlive(draft);
        Console.WriteLine("PASS  searchable ComboBox respects shared view filtering and preserves source bindings");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> Exercise(LoanSearchDraft draft)
    {
        var shared = CollectionViewSource.GetDefaultView(draft.Results);
        shared.Filter = item => ((LoanResult)item).Equipment != "Retired sensor";
        var view = new CompiledSearchProbe { DataContext = draft };
        var picker = AppSmoke.Named<ComboBox>(view, "Picker");
        var stock = AppSmoke.Named<ComboBox>(view, "Stock");
        var root = new Border { Child = view };
        using var host = new HeadlessWindow(root, 370, 180);
        stock.SelectedItem = draft.Results[0];
        Require(picker.IsEditable && !picker.IsTextSearchEnabled && !stock.IsEditable, "Only the opt-in editor changes.");
        var editor = (TextBox)picker.Template.FindName("PART_EditableTextBox", picker);
        void Type(string text)
        {
            editor.Text = text;
            HeadlessWindow.Pump();
            Require(editor.Text == text, "Filtering must preserve the query.");
        }

        Type("Nso");
        Require(picker.Items.Count == 1 && ReferenceEquals(picker.Items[0], draft.Results[1]) &&
            stock.Items.Count == 2 && ReferenceEquals(stock.SelectedItem, draft.Results[0]),
            "Search inside displayed names without changing sibling items or exposing a filtered-out loan.");
        draft.Results.Add(new("Flow sensor"));
        HeadlessWindow.Pump();
        Require(picker.Items.Count == 2 && stock.Items.Count == 3, "Observe additions in both views.");
        Type("unmatched");
        Require(picker.Items.Count == 0 && stock.Items.Count == 3, "Only the filtered list becomes empty.");
        Type("");
        Require(picker.ItemsSource == draft.Results && picker.Items.Count == 3, "Clearing restores the source.");
        Type("flow");
        picker.SelectedIndex = 0;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(picker.SelectedItem, draft.Results[3]) && picker.ItemsSource == draft.Results,
            "Choosing a result restores all choices and keeps the selected object.");
        Type("cam");
        Require(picker.Items.Count == 1 && ReferenceEquals(picker.Items[0], draft.Results[0]),
            "Editing after selection must allow a fresh search.");
        var previous = draft.Results;
        draft.Results = [new("Laser"), new("Light")];
        HeadlessWindow.Pump();
        previous.Add(new("Camera 2"));
        HeadlessWindow.Pump();
        Type("ser");
        Require(picker.Items.Count == 1 && ReferenceEquals(picker.Items[0], draft.Results[0]) && stock.Items.Count == 2,
            "The bound replacement must supersede an active filter.");
        root.Child = null;
        HeadlessWindow.Pump();
        Require(picker.ItemsSource == draft.Results, "Unloading detaches the search view.");
        var writable = new WritablePicker();
        var choices = writable.Choices;
        picker.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(WritablePicker.Choices))
        {
            Source = writable,
            Mode = BindingMode.TwoWay
        });
        root.Child = view;
        HeadlessWindow.Pump();
        editor = (TextBox)picker.Template.FindName("PART_EditableTextBox", picker);
        Type("lens");
        Require(ReferenceEquals(writable.Choices, choices) && ReferenceEquals(picker.ItemsSource, choices),
            "A temporary list must never flow back through a writable ItemsSource binding.");
        return [("searchable picker", new WeakReference(picker))];
    }

    private sealed class WritablePicker
    {
        public System.Collections.IEnumerable Choices { get; set; } = new[] { "Lens", "Camera" };
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
