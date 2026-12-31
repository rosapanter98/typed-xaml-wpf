using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class MultiSelectComboBox : Control
{
    [DependencyProperty(Changed = nameof(SelectionSourceChanged))]
    public partial IList? SelectedItems { get; set; }

    [DependencyProperty(Changed = nameof(SourceChanged))]
    public partial IEnumerable? ItemsSource { get; set; }

    [DependencyProperty("")]
    public partial string DisplayMemberPath { get; set; }

    [DependencyProperty, EditorBrowsable(EditorBrowsableState.Never)]
    public partial SuggestionDisplay? CompiledDisplayMember { get; set; }

    [DependencyProperty] public partial bool IsSearchable { get; set; }
    [DependencyProperty("", TwoWay = true)] public partial string SearchText { get; set; }
    [DependencyProperty(200, Validate = nameof(ValidDelay))] public partial int Delay { get; set; }
    [DependencyProperty] public partial Func<string, CancellationToken, Task<IEnumerable>>? SuggestAsync { get; set; }
    [DependencyProperty] public partial SuggestionState SearchState { get; private set; }

    public event EventHandler<Exception>? SuggestionFailed;
    public IReadOnlyList<object> Suggestions { get; private set; } = [];

    [DependencyProperty, VisualState("Open", "Closed", Duration = 100)]
    public partial bool IsDropDownOpen { get; set; }

    [Part, PartEvent(nameof(ToggleButton.PreviewKeyDown), nameof(ArrowKey))]
    private partial ToggleButton? Arrow { get; }

    [Part, PartEvent(nameof(Panel.MouseLeftButtonDown), nameof(ChipsClick))]
    private partial Panel? Chips { get; }

    [Part]
    [PartEvent(nameof(ListBox.SelectionChanged), nameof(SelectionChanged))]
    [PartEvent(nameof(ListBox.PreviewKeyDown), nameof(OptionsKey))]
    private partial ListBox? Options { get; }

    [Part, PartEvent(nameof(Popup.Opened), nameof(Opened))]
    private partial Popup? DropDown { get; }

    [Part, PartEvent(nameof(TextBox.PreviewKeyDown), nameof(SearchKey))]
    private partial TextBox? Search { get; }
    [Part] private partial TextBlock? Status { get; }

    private readonly List<Button> _chipButtons = [];
    private readonly SuggestionSearch search;
    private bool _syncing;
    private bool _syncAgain;
    private bool _detaching;
    private bool CanEdit => SelectedItems is { IsReadOnly: false, IsFixedSize: false };
    private bool SearchEnabled => IsSearchable || SuggestAsync != null;
    private static bool ValidDelay(int value) => value >= 0;

    public MultiSelectComboBox()
    {
        search = new(Publish);
        SetCurrentValue(SelectedItemsProperty, new ObservableCollection<object>());
        Unloaded += (_, _) => DetachSearch();
    }

    private void DetachSearch()
    {
        if (_detaching) return;
        _detaching = true;
        try { SetCurrentValue(IsDropDownOpenProperty, false); }
        finally { _detaching = false; }
    }

    partial void OnPartsDetaching()
    {
        DetachSearch();
        if (Options != null) CollectionChangedEventManager.RemoveHandler(Options.Items, ItemsChanged);
        if (Chips == null) return;
        Chips.RemoveHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RemoveChip));
        RemoveChips(Chips, 0, _chipButtons.Count);
    }

    partial void OnPartsApplied()
    {
        if (Options != null)
        {
            Options.SetCurrentValue(ListBox.SelectionModeProperty, SelectionMode.Multiple);
            CollectionChangedEventManager.AddHandler(Options.Items, ItemsChanged);
        }
        Chips?.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RemoveChip));
        SuggestionSearch.ShowStatus(Status, SearchState);
        Synchronize();
    }

    private void SelectionSourceChanged(IList? previous, IList? current)
    {
        if (previous is INotifyCollectionChanged oldList)
            CollectionChangedEventManager.RemoveHandler(oldList, SelectedItemsChanged);
        if (current is INotifyCollectionChanged newList)
            CollectionChangedEventManager.AddHandler(newList, SelectedItemsChanged);
        if (!CanEdit) SetCurrentValue(IsDropDownOpenProperty, false);
        Synchronize();
    }

    private void SourceChanged(IEnumerable? previous, IEnumerable? current)
    {
        if (previous is INotifyCollectionChanged oldSource)
            CollectionChangedEventManager.RemoveHandler(oldSource, SourceItemsChanged);
        if (current is INotifyCollectionChanged newSource)
            CollectionChangedEventManager.AddHandler(newSource, SourceItemsChanged);
        if (SuggestAsync == null) Refresh();
    }

    private void SourceItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (IsDropDownOpen && IsSearchable && SuggestAsync == null) Refresh();
    }

    partial void OnDisplayMemberPathChanged(string value) => Refresh();
    partial void OnIsSearchableChanged(bool value) => Refresh();
    partial void OnSearchTextChanged(string value)
    {
        if (IsDropDownOpen && SearchEnabled) Refresh();
    }
    partial void OnSuggestAsyncChanged(Func<string, CancellationToken, Task<IEnumerable>>? value) => Refresh();
    partial void OnIsDropDownOpenChanged(bool value)
    {
        // A provider's cancellation callback can try to reopen the list.
        if (value && _detaching) SetCurrentValue(IsDropDownOpenProperty, false);
        else if (SearchEnabled) Refresh();
    }

    private void Refresh()
    {
        if (SearchEnabled && IsDropDownOpen && CanEdit)
            search.Start(SearchText ?? "", ItemsSource, DisplayMemberPath, CompiledDisplayMember, SuggestAsync, Delay);
        else if (search.Cancel()) Publish(SuggestionState.Idle, [], null);
    }

    private void Publish(SuggestionState state, IReadOnlyList<object> items, Exception? error)
    {
        var revision = search.Revision;
        Suggestions = items;
        SearchState = state;
        if (revision != search.Revision) return;
        Synchronize();
        if (revision != search.Revision) return;
        SuggestionSearch.ShowStatus(Status, state);
        if (error != null) SuggestionFailed?.Invoke(this, error);
    }

    private void SelectedItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => Synchronize();

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_syncing || Options == null) return;
        _syncing = true;
        try { ProjectSelection(); }
        finally { _syncing = false; }
        if (_syncAgain) Synchronize();
    }

    // A ListBox can only select visible rows. The bound list owns the entire
    // selection, including rows hidden by the current ICollectionView filter.
    private void ProjectSelection()
    {
        if (Options == null) return;
        foreach (var item in Options.SelectedItems.Cast<object>().ToArray())
            if (SelectedItems?.Contains(item) != true) Options.SelectedItems.Remove(item);
        if (SelectedItems == null) return;
        foreach (var item in SelectedItems)
            if (item != null && !Options.SelectedItems.Contains(item) && Options.Items.Contains(item))
                Options.SelectedItems.Add(item);
    }

    private void Synchronize()
    {
        if (_syncing)
        {
            // Setting ItemsSource can run a binding that changes the filter.
            // Project the latest rows once this ListBox update has finished.
            _syncAgain = true;
            return;
        }
        _syncing = true;
        try
        {
            do
            {
                _syncAgain = false;
                Arrow?.SetCurrentValue(IsEnabledProperty, CanEdit);
                if (Options != null)
                {
                    Options.SetCurrentValue(ItemsControl.ItemsSourceProperty, SearchEnabled ? Suggestions : ItemsSource);
                    Options.SetCurrentValue(ItemsControl.DisplayMemberPathProperty, DisplayMemberPath ?? "");
                    Options.SetCurrentValue(IsEnabledProperty, CanEdit);
                    ProjectSelection();
                }
                if (Chips != null) SynchronizeChips(Chips);
            }
            while (_syncAgain);
        }
        finally { _syncing = false; }
    }

    private void SynchronizeChips(Panel panel)
    {
        bool canEdit = CanEdit;
        var items = new List<(object Item, string Text)>(SelectedItems?.Count ?? 0);
        if (SelectedItems != null)
            foreach (var item in SelectedItems)
                if (item != null) items.Add((item, ItemText.Get(item, DisplayMemberPath, CompiledDisplayMember)));

        // Keep both sides of an insertion or removal. Equal items can have different remove targets.
        int first = 0, oldEnd = _chipButtons.Count, newEnd = items.Count;
        while (first < oldEnd && first < newEnd && Matches(first, first)) first++;
        while (first < oldEnd && first < newEnd && Matches(oldEnd - 1, newEnd - 1))
        {
            oldEnd--;
            newEnd--;
        }
        RemoveChips(panel, first, oldEnd);
        if (Chips != panel || first == newEnd) return;
        int position = first < _chipButtons.Count ? panel.Children.IndexOf(_chipButtons[first]) : panel.Children.Count;
        for (int i = first; i < newEnd; i++)
        {
            var (item, text) = items[i];
            var remove = new Button
            {
                Content = new TextBlock { Text = text + "  ×", TextTrimming = TextTrimming.CharacterEllipsis },
                Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2),
                IsEnabled = canEdit, Tag = item
            };
            remove.SetResourceReference(StyleProperty, Theme.Key("Button"));
            ControlText.Bind(remove, ToolTipProperty, "RemoveValue", "Remove {0}", text);
            ControlText.Bind(remove, AutomationProperties.NameProperty, "RemoveValue", "Remove {0}", text);
            _chipButtons.Insert(i, remove);
            panel.Children.Insert(position++, remove);
            if (Chips != panel) return;
        }

        bool Matches(int oldIndex, int newIndex)
        {
            var button = _chipButtons[oldIndex];
            var (item, text) = items[newIndex];
            return button.Parent == panel && SameItem(button.Tag, item) && button.Content is TextBlock label &&
                   label.Text == text + "  ×" && button.ReadLocalValue(IsEnabledProperty) is bool enabled && enabled == canEdit;
        }
    }

    // Reading a value type from a list boxes it again.
    private static bool SameItem(object? tag, object item) =>
        ReferenceEquals(tag, item) || item is ValueType && item.Equals(tag);

    private void RemoveChips(Panel panel, int first, int end)
    {
        // Detachment can synchronously change the template through inherited properties.
        for (int i = end - 1; i >= first; i--)
        {
            var button = _chipButtons[i];
            _chipButtons.RemoveAt(i);
            panel.Children.Remove(button);
            if (Chips != panel) return;
        }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncing || !CanEdit || Options == null || args.OriginalSource != Options) return;
        _syncing = true;
        try
        {
            foreach (var item in args.RemovedItems)
                if (Options.Items.Contains(item)) SelectedItems!.Remove(item);
            foreach (var item in args.AddedItems)
                if (!SelectedItems!.Contains(item)) SelectedItems.Add(item);
        }
        finally { _syncing = false; }
        Synchronize();
    }

    private void RemoveChip(object sender, RoutedEventArgs args)
    {
        if (!CanEdit || args.Source is not Button { Tag: { } item } button) return;
        int ordinal = _chipButtons.IndexOf(button);
        if (ordinal < 0) return;
        args.Handled = true;
        bool restoreFocus = Chips?.IsKeyboardFocusWithin == true;
        var selected = SelectedItems!;
        // Null entries have no chip. Remove this occurrence, even when other entries compare equal.
        int index = 0;
        while (index < selected.Count && (selected[index] is null || ordinal-- > 0)) index++;
        if (index < selected.Count && Equals(selected[index], item)) selected.RemoveAt(index);
        else selected.Remove(item); // A non-notifying list may have changed since the last refresh.
        if (selected is not INotifyCollectionChanged) Synchronize();
        if (restoreFocus) Arrow?.Focus();
    }

    private void ChipsClick(object sender, MouseButtonEventArgs args)
    {
        if (!CanEdit) return;
        Arrow?.Focus();
        SetCurrentValue(IsDropDownOpenProperty, true);
        args.Handled = true;
    }

    private void ArrowKey(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Down) return;
        SetCurrentValue(IsDropDownOpenProperty, true);
        args.Handled = true;
    }

    private void Opened(object? sender, EventArgs args)
    {
        if (Arrow?.IsKeyboardFocused != true) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsDropDownOpen || Arrow?.IsKeyboardFocused != true || Options == null) return;
            if (SearchEnabled && Search != null) Search.Focus();
            else FocusOptions();
        }, DispatcherPriority.Loaded);
    }

    private void FocusOptions()
    {
        if (Options?.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first) first.Focus();
        else Options?.Focus();
    }

    private void SearchKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Down && Options?.Items.Count > 0)
        {
            FocusOptions();
            args.Handled = true;
        }
        else if (args.Key is Key.Escape or Key.Tab)
            OptionsKey(sender, args);
    }

    private void OptionsKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Up && SearchEnabled && Search is { IsVisible: true } &&
            Options?.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsKeyboardFocusWithin: true })
        {
            args.Handled = Search.Focus();
            return;
        }
        if (args.Key is not (Key.Escape or Key.Enter or Key.Tab)) return;
        SetCurrentValue(IsDropDownOpenProperty, false);
        Arrow?.Focus();
        if (args.Key == Key.Tab)
            Arrow?.MoveFocus(new TraversalRequest(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
                ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
        args.Handled = true;
    }
}
