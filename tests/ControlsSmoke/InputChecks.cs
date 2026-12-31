using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class InputChecks
{
    internal static async Task Run()
    {
        Numbers();
        var boxed = new PropertyGrid { SelectedObject = new MutableRecord { Value = 3 } };
        boxed.Editors.Add(new Editor { For = "Value", Label = "First" });
        boxed.Editors.Add(new Editor { For = "Value", Label = "Last" });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(boxed.Fields.Single() is { Label: "Last", Editor.IsEnabled: false }, "Boxed properties cannot write through");
        await Editors();
        MultipleSelection();
        SelectionChips();
        ChipRemoval();
        await Suggestions();
        await SuggestionPickerChecks.Run();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private struct MutableRecord { public int Value { get; set; } }

    private static void Numbers()
    {
        var box = new NumberBox { Minimum = -1m, Maximum = 1m, Increment = .25m, Format = "C2", Value = .90m };
        var input = Part<TextBox>(box, "PART_Input");
        Check(input.Text == .90m.ToString("C2", CultureInfo.CurrentCulture), "Currency formatting");
        Click(Part<RepeatButton>(box, "PART_Increase"));
        Check(box.Value == 1m, "Step clamps to maximum");
        Click(Part<RepeatButton>(box, "PART_Decrease"));
        Check(box.Value == .75m, "Decrement");
        box.Value = null;
        Check(input.Text.Length == 0, "Nullable number");
        box.Minimum = 0;
        box.Maximum = 99;
        box.Value = 75;
        box.Maximum = 10;
        Check(box.Value == 10, "New maximum clamps an existing value");
        box.Value = 2;
        box.IsInteger = true;
        Click(Part<RepeatButton>(box, "PART_Increase"));
        Check(box.Value == 3, "Integer mode steps in whole values");
        box.IsInteger = false;
        box.Format = null;
        box.Precision = 2;
        input.Text = 3.256m.ToString(CultureInfo.CurrentCulture);
        Click(Part<RepeatButton>(box, "PART_Increase"));
        Check(box.Value == 3.51m, "Round committed decimal to configured precision");
        box.Maximum = 3.509m;
        Check(box.Value == 3.50m, "Apply precision within fractional bounds");
        box.Increment = .001m;
        Click(Part<RepeatButton>(box, "PART_Decrease"));
        Check(box.Value == 3.49m, "Small increments step by the least representable unit");
        var oldSpinner = Part<RepeatButton>(box, "PART_Increase");
        box.Template = new ControlTemplate(typeof(NumberBox));
        box.ApplyTemplate();
        Click(oldSpinner);
        Check(box.Value == 3.49m, "Retired template handlers detached");
    }

    private static async Task Editors()
    {
        var draft = new Draft();
        var field = new Field { Bind = "Draft.Name", DataContext = new { Draft = draft } };
        // A binding created before the DataContext attaches on the next dispatcher pass.
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(field.Editor is TextBox { MaxLength: 16 }, "Nested text path and length");
        Check(field.Caption == "Full name *", "Required display label");
        var name = (TextBox)field.Editor!;
        field.Label = "Borrower";
        name.Text = "";
        Check(Validation.GetHasError(name) && draft.Name == "Ada", "Invalid value did not overwrite model");
        Check(field.ErrorMessage?.Contains("Borrower", StringComparison.Ordinal) == true,
            "Validation should use the current label without replacing the editor");
        name.Text = "Grace";
        Check(!Validation.GetHasError(name) && draft.Name == "Grace", "Corrected value");

        var grid = new PropertyGrid { SelectedObject = draft };
        var fields = grid.Fields.ToDictionary(f => f.Bind);
        Check(fields.Count == 5 && grid.Fields.First().Bind == "Count", "Field order and exclusions");
        var count = (NumberBox)fields["Count"].Editor!;
        Check(count.Minimum == 1 && count.Maximum == 5 && count.Value == 2, "Range and initial number");
        count.SetCurrentValue(NumberBox.ValueProperty, 4m);
        Check(draft.Count == 4, "Numeric source update");
        var input = Part<TextBox>(count, "PART_Input");
        input.Text = "2";
        fields["Count"].Label = "Amount";
        fields["Count"].Max = 3;
        Check(ReferenceEquals(count, fields["Count"].Editor) && input.Text == "2",
            "A label or bounds update must preserve uncommitted input");
        Check(((NumberBox)fields["Count"].Editor!).Maximum == 3, "Explicit upper bound");
        ((CheckBox)fields["Enabled"].Editor!).IsChecked = true;
        ((ComboBox)fields["Day"].Editor!).SelectedItem = DayOfWeek.Tuesday;
        ((DatePicker)fields["Due"].Editor!).SelectedDate = new DateTime(2026, 11, 10);
        Check(draft.Enabled && draft.Day == DayOfWeek.Tuesday && draft.Due == new DateTime(2026, 11, 10),
            "Checkbox, enum and optional date edits");
        grid.Filter = "full name";
        Check(grid.Fields.Single(f => f.Visibility == Visibility.Visible).Bind == "Name", "Search display name");
        grid.Filter = "";
        Check(ReferenceEquals(count, grid.Fields.First().Editor), "Filtering preserves editors");
        grid.Editors.Add(new Editor { For = "Count", Label = "Stock", Unit = "pcs", Min = 2 });
        grid.ShowCategories = true;
        Check(grid.Rows[0] is TextBlock && grid.Fields.First() is { Caption: "Stock", Editor: NumberBox { Unit: "pcs", Minimum: 2 } },
            "Category heading and editor overrides");
        grid.SelectedObject = null;
        Check(grid.Rows.Count == 0, "Old fields cleared");

        var schedule = new Schedule();
        var custom = new DataTemplate();
        grid.Editors.Add(new Editor { For = "Id", Template = custom });
        grid.SelectedObject = schedule;
        var scheduleFields = grid.Fields.ToDictionary(f => f.Bind);
        var heading = grid.Rows.OfType<TextBlock>().Single(h => h.Text == "Timing");
        var visibility = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(TextBlock));
        int transitions = 0;
        void Changed(object? sender, EventArgs args) => transitions++;
        visibility.AddValueChanged(heading, Changed);
        try
        {
            grid.Filter = "sta";
            grid.Filter = "start";
            Check(transitions == 0 && scheduleFields["Start"].Visibility == Visibility.Visible &&
                scheduleFields["Duration"].Visibility == Visibility.Collapsed,
                "Refining the filter keeps a matching category visible without transient changes");
            grid.Filter = "id";
            Check(heading.Visibility == Visibility.Collapsed && transitions == 1, "Hide an empty category once");
            grid.Filter = "timing";
            Check(heading.Visibility == Visibility.Visible && transitions == 2 &&
                scheduleFields["Start"].Visibility == Visibility.Visible && scheduleFields["Duration"].Visibility == Visibility.Visible &&
                scheduleFields["Id"].Visibility == Visibility.Collapsed, "Category search restores the complete group");
        }
        finally { visibility.RemoveValueChanged(heading, Changed); }
        grid.Filter = "";
        Check(scheduleFields["Id"].Editor is ContentControl customHost &&
            ReferenceEquals(customHost.Content, schedule) && ReferenceEquals(customHost.ContentTemplate, custom),
            "Custom template receives the selected object even for unsupported property types");
        var start = (DateTimePicker)scheduleFields["Start"].Editor!;
        var duration = (TimeSpanBox)scheduleFields["Duration"].Editor!;
        start.SetCurrentValue(DateTimePicker.ValueProperty, new DateTime(2026, 12, 14, 12, 30, 0));
        duration.SetCurrentValue(TimeSpanBox.ValueProperty, TimeSpan.FromMinutes(45));
        Check(schedule.Start?.Hour == 12 && schedule.Duration.TotalMinutes == 45, "Date and duration editors update the model");
        grid.Filter = "Timing";
        Check(grid.Fields.Count(f => f.Visibility == Visibility.Visible) == 2,
            "Category search hides unrelated fields");
    }

    private static void MultipleSelection()
    {
        var selected = new ObservableCollection<string> { "First" };
        var box = new MultiSelectComboBox { ItemsSource = new[] { "First", "Second" }, SelectedItems = selected };
        var list = Part<ListBox>(box, "PART_Options");
        var chips = Part<Panel>(box, "PART_Chips");
        Check(Equals(list.SelectedItem, "First"), "Initial selection");
        list.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(box.ItemsSource)) { Source = box });
        var first = (Button)chips.Children[0];
        list.SelectedItems.Add("Second");
        Check(BindingOperations.IsDataBound(list, ItemsControl.ItemsSourceProperty), "Selection preserves the list binding");
        Check(selected.Count == 2 && chips.Children.Count == 2, "Selection added");
        Check(ReferenceEquals(chips.Children[0], first), "Selecting another item preserves the first remove button");
        var replacement = new string("First".ToCharArray());
        selected[0] = replacement;
        Check(ReferenceEquals(((Button)chips.Children[0]).Tag, replacement), "Equal replacement has the current remove target");
        Click((Button)chips.Children[0]);
        Check(selected.Single() == "Second" && list.SelectedItems.Count == 1, "Chip removal");
        var view = new ListCollectionView(new ObservableCollection<string> { "First", "Second" });
        box.ItemsSource = view;
        view.Filter = item => Equals(item, "First");
        Check(selected.Single() == "Second" && list.SelectedItems.Count == 0, "Filtering keeps hidden selections");
        view.Filter = null;
        Check(selected.Single() == "Second" && Equals(list.SelectedItem, "Second"), "Selection restored when filter clears");
        list.SelectedItems.Clear();
        Check(selected.Count == 0, "Explicit deselection propagated");
        selected.Add("Second");
        selected.Clear();
        Check(list.SelectedItems.Count == 0 && chips.Children.Count == 0, "External clear");
        box.SelectedItems = new ObservableCollection<string>();
        selected.Add("First");
        Check(chips.Children.Count == 0, "Disconnected old collection");
    }

    private static void SelectionChips()
    {
        var ada = new Draft { Name = "Ada" };
        var selected = new ObservableCollection<Draft?> { ada, null, new Draft { Name = "Lin" } };
        var box = new MultiSelectComboBox { SelectedItems = selected, DisplayMemberPath = nameof(Draft.Name) };
        var chips = Part<Panel>(box, "PART_Chips");
        var decoration = new Button { Tag = ada };
        chips.Children.Insert(0, decoration);
        var first = (Button)chips.Children[1];
        var last = (Button)chips.Children[2];
        selected.Insert(1, ada);
        Check(chips.Children.Count == 4 && chips.Children[0] == decoration && chips.Children[1] == first &&
              chips.Children[3] == last, "Inserting a duplicate preserves both neighbors and template content");
        Click(decoration);
        var duplicate = (Button)chips.Children[2];
        selected.RemoveAt(1);
        Click(duplicate);
        Check(selected.Count == 3 && chips.Children.Count == 3 && chips.Children[2] == last,
            "Only a current chip removes a selection and null entries stay hidden");

        ada.Name = "Grace";
        selected.Add(null);
        var renamed = (Button)chips.Children[1];
        Check(renamed.Content is TextBlock { Text: "Grace  ×" } && Equals(renamed.ToolTip, "Remove Grace") &&
              AutomationProperties.GetName(renamed) == "Remove Grace", "Selection edits refresh changed display values");
        box.IsEnabled = false;
        box.SelectedItems = selected.ToArray();
        box.IsEnabled = true;
        Check(!chips.Children[1].IsEnabled && !chips.Children[2].IsEnabled, "Fixed-size selection disables existing chips");
        box.SelectedItems = selected;
        Click((Button)chips.Children[2]);
        Check(selected.Count == 3 && !selected.Any(item => item?.Name == "Lin"), "Returning to a mutable selection enables removal");
        selected.Clear();
        Check(chips.Children.Count == 1 && chips.Children[0] == decoration, "Reset removes only generated chips");

        var numbers = new ObservableCollection<int> { 1, 2 };
        chips = Part<Panel>(new MultiSelectComboBox { SelectedItems = numbers }, "PART_Chips");
        first = (Button)chips.Children[0];
        numbers.Add(3);
        Check(chips.Children.Count == 3 && chips.Children[0] == first, "Value type selections keep their chips");
    }

    private static void ChipRemoval()
    {
        var one = new string('x', 1);
        var two = new string('x', 1);
        var equal = new ObservableCollection<string?> { one, null, two };
        var duplicateBox = new MultiSelectComboBox { SelectedItems = equal };
        var duplicatePanel = Part<Panel>(duplicateBox, "PART_Chips");
        Click((Button)duplicatePanel.Children[1]);
        Check(equal.Count == 2 && ReferenceEquals(equal[0], one) && equal[1] == null,
            "Clicking an equal item removes that occurrence");

        var transient = new MultiSelectComboBox { DataContext = new object() };
        transient.SelectedItems!.Add("Check");
        var transientChips = Part<Panel>(transient, "PART_Chips");
        var child = (Button)transientChips.Children[0];
        child.DataContextChanged += (_, args) =>
        {
            if (args.NewValue is null) transient.Template = null;
        };
        transient.SelectedItems.Clear();
        Check(transient.Template is null && transientChips.Children.Count == 0,
            "The template can change while a chip is detached");
    }

    private static async Task Suggestions()
    {
        var box = new AutoCompleteBox { ItemsSource = new[] { "Apple", "Pear" }, Text = "pp" };
        Check(Equals(box.Suggestions.Single(), "Apple"), "Local matching");
        var items = new ObservableCollection<string> { "Apple", "Pear" };
        box.ItemsSource = items;
        items.Add("Pippin");
        items.Remove("Apple");
        Check(Equals(box.Suggestions.Single(), "Pippin"), "Suggestions track changes to the filtered source");
        box.ItemsSource = new[] { "Apple", "Pear" };
        items.Clear();
        box.SelectedItem = "Apple";
        Check(box.Text == "Apple", "Selected suggestion writes text");

        var old = new TaskCompletionSource<IEnumerable>();
        CancellationToken first = default;
        box.Delay = 0;
        box.SuggestAsync = (query, token) =>
        {
            if (query != "a") return Task.FromResult<IEnumerable>(new[] { "Apricot" });
            first = token;
            return old.Task;
        };
        box.Text = "a";
        box.Text = "ap";
        Check(first.IsCancellationRequested, "Superseded query canceled");
        old.SetResult(new[] { "Stale" });
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(Equals(box.Suggestions.Single(), "Apricot") && box.SelectedItem == null, "Stale suggestions ignored");
        var retiredInput = Part<TextBox>(box, "PART_Input");
        retiredInput.SetBinding(TextBox.TextProperty, new Binding(nameof(box.Text)) { Source = box, Mode = BindingMode.OneWay });
        box.Text = "app";
        Check(retiredInput.Text == "app" && BindingOperations.IsDataBound(retiredInput, TextBox.TextProperty),
            "A query change preserves the input binding");
        var retired = new TaskCompletionSource<IEnumerable>();
        CancellationToken retiredToken = default;
        box.SuggestAsync = (_, request) => { retiredToken = request; return retired.Task; };
        box.Template = new ControlTemplate(typeof(AutoCompleteBox));
        box.ApplyTemplate();
        Check(retiredToken.IsCancellationRequested, "Replacing the autocomplete template cancels its pending query");
        retiredInput.Text = "Detached";
        retired.SetResult(new[] { "Stale" });
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(box.Text == "app" && box.Suggestions.Count == 0, "Retired input and suggestions cannot change the replacement");

        Exception? failure = null;
        box.SuggestionFailed += (_, e) => failure = e;
        box.SuggestAsync = (_, _) => throw new InvalidOperationException("Provider error");
        Check(failure is InvalidOperationException && box.Suggestions.Count == 0, "Async failure signalled");
    }

    private static T Part<T>(Control box, string name) where T : DependencyObject
    {
        // Off-tree controls need WPF initialization before default style lookup.
        if (!box.IsInitialized)
        {
            box.BeginInit();
            box.EndInit();
        }
        box.ApplyTemplate();
        return box.Template?.FindName(name, box) as T ?? throw new InvalidOperationException(name + " was missing");
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    public sealed class Schedule
    {
        public Guid Id { get; set; }
        [Display(GroupName = "Timing"), DataType(DataType.DateTime)]
        public DateTime? Start { get; set; }
        [Display(GroupName = "Timing")]
        public TimeSpan Duration { get; set; }
    }

    public sealed class Draft
    {
        [Required, MaxLength(16), Display(Name = "Full name")]
        public string Name { get; set; } = "Ada";
        [Range(1, 5), Display(Order = 1)]
        public int Count { get; set; } = 2;
        public DayOfWeek Day { get; set; }
        public DateTime? Due { get; set; }
        public bool Enabled { get; set; }
        [Display(AutoGenerateField = false)]
        public string Hidden { get; set; } = "ignored";
    }
}
