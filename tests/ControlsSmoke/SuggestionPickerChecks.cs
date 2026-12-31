using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class SuggestionPickerProbe : UserControl
{
    public SuggestionPickerProbe(SuggestionOwner owner)
    {
        InitializeComponent();
        DataContext = owner ?? throw new ArgumentNullException(nameof(owner));
    }
}

public sealed record SuggestionCompany(string Name);
public sealed record SuggestionPerson(string Name, SuggestionCompany? Company);

public sealed class SuggestionOwner(string company) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<SuggestionPerson> People { get; } =
        [new("Ella", new(company)), new("Karl", new("Oslo")), new("Nora", null)];
    public ObservableCollection<SuggestionPerson> Teams { get; } = [];
    public SuggestionPerson? Chosen
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Chosen)));
        }
    }

    internal TaskCompletionSource<SuggestionPerson[]> Deferred { get; } = new();
    internal CancellationToken LastToken { get; private set; }

    internal Task<SuggestionPerson[]> FindAsync(string query, CancellationToken token)
    {
        LastToken = token;
        return query switch
        {
            "pending" => Deferred.Task,
            "broken" => throw new InvalidOperationException("Provider failed"),
            _ => Task.FromResult(People.Where(p => p.Company?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray())
        };
    }
}

internal static class SuggestionPickerChecks
{
    internal static async Task Run()
    {
        var owner = new SuggestionOwner("Bergen");
        var view = new SuggestionPickerProbe(owner);
        var window = new Window { Content = view, Width = 340, Height = 200, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var local = view.Local;
            Check(local.CompiledDisplayMember != null && view.Remote.CompiledDisplayMember != null &&
                view.Teams.CompiledDisplayMember != null && view.LocalTeams.CompiledDisplayMember != null,
                "The installed compiler supplies local and remote display accessors for both controls");
            local.Text = "BER";
            Check(ReferenceEquals(local.Suggestions.Single(), owner.People[0]), "Dotted names tolerate null companies");
            Check(view.PickerPanel is { Tag: "BER", ToolTip: "BER" },
                "A named picker source matches ElementName inside a constructor-typed view");
            local.SetCurrentValue(AutoCompleteBox.SelectedItemProperty, owner.People[0]);
            Check(local.Text == "Bergen" && owner.Chosen == owner.People[0], "Selection writes the item, not its label");
            local.DisplayMemberPath = "Name";
            Check(view.PickerPanel is { Tag: "Ella", ToolTip: "Ella" },
                "Both bindings follow the label when the display path changes");
            Check(local.Text == "Ella", "A changed display path overrides the generated projection");

            var filtered = view.LocalTeams;
            var localOptions = Part<ListBox>(filtered, "PART_Options");
            owner.Teams.Add(owner.People[0]);
            filtered.SearchText = "oslo";
            filtered.IsDropDownOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(filtered.Suggestions.Count == 1 && ReferenceEquals(filtered.Suggestions[0], owner.People[1]) &&
                localOptions.SelectedItems.Count == 0 && owner.Teams.Count == 1,
                "Local search hides other selections and skips null intermediates");
            owner.People.Add(new("Kristin", new("OSLO north")));
            Check(localOptions.Items.Count == 2, "A changed collection refreshes an active local search");
            filtered.SearchText = "";
            Check(ReferenceEquals(localOptions.SelectedItem, owner.People[0]) && localOptions.Items.Count == owner.People.Count,
                "Clearing local search restores all items and shows the hidden selection");
            var source = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListBox));
            void RedirectFilter(object? sender, EventArgs args)
            {
                if (filtered.SearchText == "Bergen") filtered.SearchText = "Oslo";
            }
            source.AddValueChanged(localOptions, RedirectFilter);
            try { filtered.SearchText = "Bergen"; }
            finally { source.RemoveValueChanged(localOptions, RedirectFilter); }
            Check(filtered.SearchText == "Oslo" && filtered.Suggestions.Count == 2 &&
                localOptions.Items.Cast<object>().SequenceEqual(filtered.Suggestions) && localOptions.SelectedItems.Count == 0,
                "A filter changed while populating the list owns both the displayed rows and the visible selection");
            filtered.IsDropDownOpen = false;
            Check(filtered.SearchState == SuggestionState.Idle && owner.Teams.Count == 1,
                "Closing search keeps selections");

            view.Remote.Text = "pending";
            var request = owner.LastToken;
            var replacement = new SuggestionOwner("Trondheim");
            view.DataContext = replacement;
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            view.Remote.Text = "tron";
            owner.Deferred.SetResult([owner.People[0]]);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(request.IsCancellationRequested && ReferenceEquals(view.Remote.Suggestions.Single(), replacement.People[0]),
                "A late result from the previous owner cannot replace the current suggestions");

            var teams = view.Teams;
            var chips = Part<Panel>(teams, "PART_Chips");
            var status = Part<TextBlock>(teams, "PART_Status");
            var options = Part<ListBox>(teams, "PART_Options");
            var query = Part<TextBox>(teams, "PART_Search");
            teams.IsDropDownOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(query.IsVisible && AutomationProperties.GetName(query).Length != 0, "Search is named and visible");
            options.SelectedItems.Add(replacement.People[0]);
            Check(replacement.Teams.Count == 1 && chips.Children.Count == 1, "An async result becomes a selected chip");
            query.Text = "pending";
            var pending = replacement.LastToken;
            Check(teams.SearchState == SuggestionState.Loading && status.IsVisible &&
                AutomationProperties.GetLiveSetting(status) == AutomationLiveSetting.Polite,
                "A loading query shows a live region");
            query.Text = "no match";
            Check(teams.SearchState == SuggestionState.Empty && status.Text == "No matches" && chips.Children.Count == 1,
                "Filtering to no matches preserves the selected item");
            var failures = 0;
            teams.SuggestionFailed += (_, _) => failures++;
            replacement.Deferred.SetException(new InvalidOperationException("Stale query"));
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(pending.IsCancellationRequested && failures == 0 && teams.Suggestions.Count == 0,
                "Stale errors cannot replace the current empty state");
            query.Text = "broken";
            Check(teams.SearchState == SuggestionState.Failed && failures == 1 && status.Text == "Suggestions unavailable",
                "Provider errors reach the owner and show safe status text");
            query.Text = "oslo";
            Check(teams.SearchState == SuggestionState.Ready && options.Items.Count == 1, "Search recovers on the next query");
            ((Button)chips.Children[0]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(replacement.Teams.Count == 0 && chips.Children.Count == 0, "An off-list selection remains removable");
            teams.IsDropDownOpen = false;

            var next = new SuggestionOwner("Drammen");
            view.DataContext = next;
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            teams.SearchText = "pending";
            teams.IsDropDownOpen = true;
            var dismissed = next.LastToken;
            teams.IsDropDownOpen = false;
            next.Deferred.SetResult([next.People[0]]);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(dismissed.IsCancellationRequested && teams.SearchState == SuggestionState.Idle && teams.Suggestions.Count == 0,
                "Dismissing a query cancels the provider and retires its results");

            var retired = new TaskCompletionSource<System.Collections.IEnumerable>();
            var box = new AutoCompleteBox { Delay = 0 };
            box.SuggestAsync = (text, token) =>
            {
                if (text != "old") return Task.FromResult<System.Collections.IEnumerable>(new[] { "new" });
                token.Register(() => throw new InvalidOperationException("Retired callback"));
                return retired.Task;
            };
            box.Text = "old";
            box.Text = "new";
            retired.SetResult(new[] { "old" });
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(Equals(box.Suggestions.Single(), "new"), "An exception during cancellation cannot stop a newer query");
            await CheckCancellationReentrancy();

            var legacyRequest = new TaskCompletionSource<System.Collections.IEnumerable>();
            var legacy = new AutoCompleteBox
            {
                Template = new ControlTemplate(typeof(AutoCompleteBox)), Delay = 0,
                SuggestAsync = (_, _) => legacyRequest.Task, IsDropDownOpen = true
            };
            legacy.Text = "old template";
            Check(!legacy.IsDropDownOpen && legacy.SearchState == SuggestionState.Loading,
                "A popup without a status part closes while the query continues");
            legacyRequest.SetResult(new[] { "result" });
            await Dispatcher.Yield(DispatcherPriority.Background);
            Check(Equals(legacy.Suggestions.Single(), "result"), "Hiding a status-free popup does not cancel its query");

            var state = DependencyPropertyDescriptor.FromProperty(AutoCompleteBox.SearchStateProperty, typeof(AutoCompleteBox));
            void Redirect(object? sender, EventArgs args)
            {
                if (local.Text == "Karl") local.Text = "Nora";
            }
            local.Text = "";
            state.AddValueChanged(local, Redirect);
            try { local.Text = "Karl"; }
            finally { state.RemoveValueChanged(local, Redirect); }
            var optionsForLatest = Part<ListBox>(local, "PART_Results");
            Check(ReferenceEquals(local.Suggestions.Single(), next.People[2]) &&
                ReferenceEquals(optionsForLatest.Items.Cast<object>().Single(), next.People[2]),
                "A query started by a state binding owns both the public results and the displayed rows");
        }
        finally { window.Close(); }
    }

    private static async Task CheckCancellationReentrancy()
    {
        var pending = new TaskCompletionSource<System.Collections.IEnumerable>();
        var box = new AutoCompleteBox { Delay = 0 };
        var calls = 0;
        box.SuggestAsync = (query, token) =>
        {
            calls++;
            if (query != "first") return Task.FromResult<System.Collections.IEnumerable>(new[] { query });
            token.Register(() => box.Text = "second");
            return pending.Task;
        };
        box.Text = "first";
        box.SelectedItem = "first choice";
        Check(box.SelectedItem == null && box.Text == "second" && Equals(box.Suggestions.Single(), "second"),
            "Selecting an item cannot overwrite a newer query issued during cancellation");

        box.Text = "first";
        var beforeUnload = calls;
        box.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        pending.SetResult(new[] { "late" });
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(calls == beforeUnload && box.SearchState == SuggestionState.Idle && box.Suggestions.Count == 0,
            "Cancellation while unloading cannot start a new request or repopulate suggestions");
        box.Text = "next";
        Check(Equals(box.Suggestions.Single(), "next"), "Dismissing a query leaves an unhosted picker usable");

        var multi = new MultiSelectComboBox { Delay = 0 };
        var first = new TaskCompletionSource<System.Collections.IEnumerable>();
        var requests = 0;
        multi.SuggestAsync = (_, token) =>
        {
            if (++requests > 1) return Task.FromResult<System.Collections.IEnumerable>(new[] { "reopened" });
            token.Register(() => multi.IsDropDownOpen = true);
            return first.Task;
        };
        multi.IsDropDownOpen = true;
        multi.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        first.SetResult(new[] { "late" });
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(requests == 1 && !multi.IsDropDownOpen && multi.SearchState == SuggestionState.Idle && multi.Suggestions.Count == 0,
            "A cancellation callback cannot reopen a multi-select picker during unload");
    }

    private static T Part<T>(Control control, string name) where T : DependencyObject =>
        (T)control.Template!.FindName(name, control);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
