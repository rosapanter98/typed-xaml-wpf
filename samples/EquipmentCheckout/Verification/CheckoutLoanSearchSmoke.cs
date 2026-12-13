using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EquipmentCheckout.Verification;

public sealed record LoanResult(string Equipment);

public sealed partial class LoanSearchDraft : ObservableObject
{
    private string equipment = string.Empty;

    public string Equipment
    {
        get => equipment;
        set
        {
            if (value.Contains('*'))
                throw new ArgumentException("Enter an equipment name without wildcards.");
            if (SetProperty(ref equipment, value))
                OnPropertyChanged(nameof(CanSearch));
        }
    }

    public bool CanSearch => !string.IsNullOrWhiteSpace(Equipment);
    internal List<string> Searches { get; } = [];
    internal List<LoanResult> Opened { get; } = [];

    public void Open(LoanResult loan) => Opened.Add(loan);

    [RelayCommand(CanExecute = nameof(CanSearch))]
    public void Search() => Searches.Add(Equipment);

    [ObservableProperty]
    public partial ObservableCollection<LoanResult> Results { get; set; } =
        new(Enumerable.Range(1, 100).Select(n => new LoanResult($"Camera {n:000}")));

    [ObservableProperty]
    public partial ObservableCollection<LoanResult> SelectedLoans { get; set; } = [];
}

public partial class StockLoanSearchProbe : UserControl
{
    public StockLoanSearchProbe() => InitializeComponent();

    private void SearchOnEnter(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Query.AcceptsReturn || Keyboard.Modifiers != ModifierKeys.None)
            return;

        args.Handled = true;
        if (args.IsRepeat)
            return;

        Query.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        var draft = (LoanSearchDraft)DataContext;
        if (!Validation.GetHasError(Query) && draft.SearchCommand.CanExecute(null))
            draft.SearchCommand.Execute(null);
    }
}

public partial class CompiledLoanSearchProbe : UserControl
{
    public CompiledLoanSearchProbe() => InitializeComponent();
}

internal static class CheckoutLoanSearchSmoke
{
    internal static void Run()
    {
        Exercise(new StockLoanSearchProbe());
        Exercise(new CompiledLoanSearchProbe());
        Console.WriteLine("PASS  Enter submit and multi-selection matched stock WPF for checkout searches.");
    }

    private static void Exercise(UserControl view)
    {
        var draft = new LoanSearchDraft();
        var first = draft.Results[0];
        var second = draft.Results[1];
        var last = draft.Results[^1];
        draft.SelectedLoans.Add(first);
        view.DataContext = draft;
        var host = new Border { Child = view };
        using var window = new HeadlessWindow(host, 400, 340);
        ExerciseSubmit(view, draft);

        var list = AppSmoke.Named<ListBox>(view, "Loans");
        var grid = AppSmoke.Named<DataGrid>(view, "Details");
        ApplyStockSelection();
        CheckSelection("initial load", first);
        list.SelectedItems.Add(second);
        TransferStockSelection(list.SelectedItems);
        CheckSelection("adding a list item", first, second);
        grid.SelectedItems.Remove(first);
        TransferStockSelection(grid.SelectedItems);
        CheckSelection("removing a grid row", second);
        draft.SelectedLoans.Add(last);
        ApplyStockSelection();
        CheckSelection("model addition", second, last);

        Require(list.ItemContainerGenerator.ContainerFromItem(last) is null &&
            grid.ItemContainerGenerator.ContainerFromItem(last) is null, "The last loan must start offscreen.");
        list.ScrollIntoView(last);
        grid.ScrollIntoView(last);
        CheckSelection("recycling rows", second, last);
        Require(list.ItemContainerGenerator.ContainerFromItem(last) is ListBoxItem { IsSelected: true } &&
            grid.ItemContainerGenerator.ContainerFromItem(last) is DataGridRow { IsSelected: true },
            "Both recycled containers must show the selected loan.");
        grid.Items.SortDescriptions.Add(new SortDescription(nameof(LoanResult.Equipment), ListSortDirection.Descending));
        CheckSelection("sorting", second, last);
        Require(ReferenceEquals(grid.Items[0], last), "The last loan must sort to the top.");

        var previous = draft.SelectedLoans;
        draft.SelectedLoans = [first];
        ApplyStockSelection();
        CheckSelection("selection replacement", first);
        previous.Clear();
        CheckSelection("retired collection notification", first);
        draft.SelectedLoans.Clear();
        ApplyStockSelection();
        CheckSelection("selection reset");

        host.Child = null;
        HeadlessWindow.Pump();
        Require(!view.IsLoaded, "The search view must unload before changing the selection.");
        draft.SelectedLoans.Add(second);
        host.Child = view;
        HeadlessWindow.Pump();
        ApplyStockSelection();
        CheckSelection("reloading the view", second);
        draft.Results.Remove(second);
        TransferStockSelection(list.SelectedItems);
        CheckSelection("removing the selected result");
        grid.SelectedItems.Add(last);
        TransferStockSelection(grid.SelectedItems);
        CheckSelection("selecting a grid row", last);
        var next = new LoanResult("Tripod");
        draft.Results = [next];
        HeadlessWindow.Pump();
        TransferStockSelection(grid.SelectedItems);
        CheckSelection("replacing the search results");
        grid.SelectedItems.Add(next);
        TransferStockSelection(grid.SelectedItems);
        CheckSelection("selecting a new result", next);
        var retired = draft;
        draft = new LoanSearchDraft();
        draft.SelectedLoans.Add(draft.Results[0]);
        view.DataContext = draft;
        HeadlessWindow.Pump();
        ApplyStockSelection();
        CheckSelection("switching search drafts", draft.Results[0]);
        Require(retired.SelectedLoans.SequenceEqual([next]), "Switching drafts must preserve the old selection.");
        draft.Results.Clear();
        TransferStockSelection(grid.SelectedItems);
        CheckSelection("clearing the results");

        // Stock WPF exposes read-only SelectedItems properties. Transfer at each
        // explicit edit so the same assertions cover the automatic typed bindings.
        void ApplyStockSelection()
        {
            if (view is not StockLoanSearchProbe) return;
            list.SelectedItems.Clear();
            grid.SelectedItems.Clear();
            foreach (var row in draft.SelectedLoans)
            {
                list.SelectedItems.Add(row);
                grid.SelectedItems.Add(row);
            }
        }

        void TransferStockSelection(IList selected)
        {
            if (view is not StockLoanSearchProbe) return;
            draft.SelectedLoans.Clear();
            foreach (LoanResult row in selected)
                draft.SelectedLoans.Add(row);
            ApplyStockSelection();
        }

        void CheckSelection(string stage, params LoanResult[] expected)
        {
            HeadlessWindow.Pump();
            foreach (IList selected in new IList[] { list.SelectedItems, grid.SelectedItems, draft.SelectedLoans })
                Require(selected.Count == expected.Length && expected.All(row => selected.Contains(row)),
                    $"{view.GetType().Name} expected {expected.Length} selected loans after {stage}, got {selected.Count}.");
        }
    }

    private static void ExerciseSubmit(UserControl view, LoanSearchDraft draft)
    {
        var box = AppSmoke.Named<TextBox>(view, "Query");
        AppSmoke.SetText(box, "Camera");
        Require(!draft.CanSearch, "The search text must still be pending.");
        Enter(box, handled: true);
        Require(draft.Searches.Count == 0, "An already handled Enter must not search.");

        if (view is CompiledLoanSearchProbe)
        {
            var composition = new TextComposition(InputManager.Current, box, string.Empty);
            box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            Enter(box);
            Require(draft.Searches.Count == 0, "Enter during composition must not search.");
            box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
        }

        Require(Enter(box) && draft.Searches.SequenceEqual(["Camera"]),
            "Enter must commit the pending text before checking the guard and search once.");
        AppSmoke.SetText(box, "*");
        Require(Enter(box) && Validation.GetHasError(box) && draft.Searches.Count == 1,
            "Invalid text must not submit the previous equipment name.");
        AppSmoke.SetText(box, " ");
        Require(Enter(box) && !draft.CanSearch && !Validation.GetHasError(box) && draft.Searches.Count == 1,
            "An empty search must respect the guard.");
        AppSmoke.SetText(box, "Tripod");
        box.AcceptsReturn = true;
        Enter(box);
        Require(draft.Searches.Count == 1, "A multiline editor owns Enter.");

        if (view is StockLoanSearchProbe stock)
        {
            AppSmoke.SetText(stock.LiveQuery, "Tripod");
            Require(Enter(stock.LiveQuery) && draft.Searches.SequenceEqual(["Camera", "Tripod"]),
                "A stock Enter key binding can submit a live edit.");
        }

        if (view is CompiledLoanSearchProbe)
        {
            // By default WPF can report UpdateSourceError without adding a ValidationError.
            box.AcceptsReturn = false;
            box.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(LoanSearchDraft.Equipment))
            {
                Mode = System.Windows.Data.BindingMode.TwoWay,
                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus
            });
            AppSmoke.SetText(box, "Camera");
            Require(Enter(box) && draft.Searches.Count == 2, "A valid stock binding must submit.");
            AppSmoke.SetText(box, "*");
            Require(Enter(box) && draft.Searches.Count == 2, "A rejected setter must not submit stale text.");
            AppSmoke.SetText(box, "Tripod");
            Require(Enter(box) && draft.Searches.SequenceEqual(["Camera", "Camera", "Tripod"]),
                "The next valid edit must submit after a rejected setter.");
        }

        static bool Enter(TextBox target, bool handled = false)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent,
                Handled = handled
            };
            target.RaiseEvent(args);
            HeadlessWindow.Pump();
            return args.Handled;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
