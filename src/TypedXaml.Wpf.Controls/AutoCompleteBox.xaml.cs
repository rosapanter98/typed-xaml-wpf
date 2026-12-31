using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class AutoCompleteBox : Control
{
    [DependencyProperty("", TwoWay = true)]
    public partial string Text { get; set; }

    [DependencyProperty(TwoWay = true)]
    public partial object? SelectedItem { get; set; }

    [DependencyProperty(Changed = nameof(SourceChanged))]
    public partial IEnumerable? ItemsSource { get; set; }

    [DependencyProperty("")]
    public partial string DisplayMemberPath { get; set; }

    [DependencyProperty, EditorBrowsable(EditorBrowsableState.Never)]
    public partial SuggestionDisplay? CompiledDisplayMember { get; set; }

    [DependencyProperty]
    public partial Func<string, CancellationToken, Task<IEnumerable>>? SuggestAsync { get; set; }

    [DependencyProperty(200, Validate = nameof(ValidDelay))]
    public partial int Delay { get; set; }

    [DependencyProperty] public partial bool IsDropDownOpen { get; set; }
    [DependencyProperty] public partial SuggestionState SearchState { get; private set; }

    [Part]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(InputKey))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(InputBlur))]
    private partial TextBox? Input { get; }

    [Part, PartEvent(nameof(ListBox.PreviewMouseLeftButtonDown), nameof(ResultClicked))]
    private partial ListBox? Results { get; }

    [Part] private partial Popup? DropDown { get; }
    [Part] private partial TextBlock? Status { get; }

    private static bool ValidDelay(int value) => value >= 0;

    public event EventHandler<Exception>? SuggestionFailed;
    public IReadOnlyList<object> Suggestions { get; private set; } = [];

    private readonly SuggestionSearch search;
    private bool _synchronizing;
    private bool hidingPopup;
    private bool detaching;
    private bool showingAll;

    public AutoCompleteBox()
    {
        search = new(Publish);
        Unloaded += (_, _) => DetachSearch();
    }

    partial void OnPartsDetaching() => DetachSearch();

    private void DetachSearch()
    {
        // Cancellation callbacks can write Text. Do not launch a replacement
        // request during teardown, even when the provider completes inline.
        if (detaching) return;
        detaching = true;
        try { Dismiss(); }
        finally { detaching = false; }
    }

    partial void OnPartsApplied()
    {
        Input?.SetCurrentValue(TextBox.TextProperty, Text ?? "");
        SuggestionSearch.ShowStatus(Status, SearchState);
        if (Results == null) return;
        Results.SetCurrentValue(ItemsControl.DisplayMemberPathProperty, DisplayMemberPath ?? "");
        Results.SetCurrentValue(ItemsControl.ItemsSourceProperty, Suggestions);
    }

    [OnTextChanged(nameof(Input))]
    private void InputChanged()
    {
        if (Input is not { } input) return;
        string text = input.Text;
        if (text != Text) SetCurrentValue(TextProperty, text);
    }

    private void InputBlur(object sender, KeyboardFocusChangedEventArgs args) => Dismiss();

    partial void OnIsDropDownOpenChanged(bool value)
    {
        if (!value && !hidingPopup) Dismiss();
    }

    private void HidePopup()
    {
        if (!IsDropDownOpen) return;
        hidingPopup = true;
        try { SetCurrentValue(IsDropDownOpenProperty, false); }
        finally { hidingPopup = false; }
    }

    partial void OnTextChanged(string value)
    {
        if (Input != null && Input.Text != value) Input.SetCurrentValue(TextBox.TextProperty, value ?? "");
        if (_synchronizing) return;
        // Bindings can deliver an empty Text after SelectedItem. The selection decides the initial text.
        if (!IsLoaded && string.IsNullOrEmpty(value) && SelectedItem != null)
        {
            SelectionChanged();
            return;
        }
        _synchronizing = true;
        try { SetCurrentValue(SelectedItemProperty, null); }
        finally { _synchronizing = false; }
        Search();
    }

    partial void OnSelectedItemChanged(object? value) => SelectionChanged();

    private void SelectionChanged()
    {
        if (_synchronizing || !Dismiss()) return;
        _synchronizing = true;
        try { SetCurrentValue(TextProperty, ItemText.Get(SelectedItem, DisplayMemberPath, CompiledDisplayMember)); }
        finally { _synchronizing = false; }
        if (Input != null) Input.CaretIndex = Input.Text.Length;
    }

    private void SourceChanged(IEnumerable? previous, IEnumerable? current)
    {
        if (previous is INotifyCollectionChanged oldSource)
            CollectionChangedEventManager.RemoveHandler(oldSource, ItemsChanged);
        if (current is INotifyCollectionChanged newSource)
            CollectionChangedEventManager.AddHandler(newSource, ItemsChanged);
        Refresh();
    }

    partial void OnDisplayMemberPathChanged(string value)
    {
        Results?.SetCurrentValue(ItemsControl.DisplayMemberPathProperty, value ?? "");
        Refresh();
    }

    partial void OnSuggestAsyncChanged(Func<string, CancellationToken, Task<IEnumerable>>? value) => Refresh();

    private void Refresh()
    {
        if (SelectedItem != null) SelectionChanged();
        else Search(showingAll);
    }

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (SuggestAsync == null && SelectedItem == null) Search(showingAll);
    }

    private bool Dismiss()
    {
        showingAll = false;
        if (!search.Cancel()) return false;
        var revision = search.Revision;
        Publish(SuggestionState.Idle, [], null);
        return revision == search.Revision;
    }

    private void Search(bool showAll = false)
    {
        if (detaching) return;
        showingAll = showAll;
        var query = Text ?? "";
        if (!showAll && string.IsNullOrWhiteSpace(query))
        {
            Dismiss();
            return;
        }
        search.Start(query, ItemsSource, DisplayMemberPath, CompiledDisplayMember, SuggestAsync, Delay);
    }

    private void Publish(SuggestionState state, IReadOnlyList<object> items, Exception? error)
    {
        // A state or result binding can synchronously start a different query.
        var revision = search.Revision;
        Suggestions = items;
        SearchState = state;
        if (revision != search.Revision) return;
        Results?.SetCurrentValue(ItemsControl.ItemsSourceProperty, items);
        if (revision != search.Revision) return;
        // Old templates have no status region. Hide an empty popup without
        // canceling the request that will eventually populate it.
        if (state == SuggestionState.Idle || items.Count == 0 && Status == null) HidePopup();
        else if (Input?.IsKeyboardFocused == true && Results != null)
        {
            if (items.Count > 0) Results.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            if (revision == search.Revision) SetCurrentValue(IsDropDownOpenProperty, true);
        }
        if (revision != search.Revision) return;
        SuggestionSearch.ShowStatus(Status, state);
        if (error != null) SuggestionFailed?.Invoke(this, error);
    }

    private void Choose(object item)
    {
        if (Equals(item, SelectedItem)) Dismiss();
        else SetCurrentValue(SelectedItemProperty, item);
    }

    private void ResultClicked(object sender, MouseButtonEventArgs args)
    {
        if (Results != null && args.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Results, source) is ListBoxItem row)
        {
            var item = Results.ItemContainerGenerator.ItemFromContainer(row);
            if (item == DependencyProperty.UnsetValue) return;
            args.Handled = true;
            Choose(item);
        }
    }

    private void InputKey(object sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Escape when IsDropDownOpen || search.IsPending:
                Dismiss();
                break;
            case Key.Enter when IsDropDownOpen && Results?.SelectedItem != null:
                Choose(Results.SelectedItem);
                break;
            case Key.Down when !IsDropDownOpen:
                Search(showAll: true);
                break;
            case Key.Up or Key.Down when IsDropDownOpen && Results?.Items.Count > 0:
                var next = Results.SelectedIndex + (args.Key == Key.Up ? -1 : 1);
                Results.SetCurrentValue(Selector.SelectedIndexProperty, Math.Clamp(next, 0, Results.Items.Count - 1));
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            default: return;
        }
        args.Handled = true;
    }
}
