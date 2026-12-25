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

    [DependencyProperty]
    public partial Func<string, CancellationToken, Task<IEnumerable>>? SuggestAsync { get; set; }

    [DependencyProperty(200, Validate = nameof(ValidDelay))]
    public partial int Delay { get; set; }

    [DependencyProperty] public partial bool IsDropDownOpen { get; set; }

    [Part]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(InputKey))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(InputBlur))]
    private partial TextBox? Input { get; }

    [Part, PartEvent(nameof(ListBox.PreviewMouseLeftButtonDown), nameof(ResultClicked))]
    private partial ListBox? Results { get; }

    [Part] private partial Popup? DropDown { get; }

    private static bool ValidDelay(int value) => value >= 0;

    public event EventHandler<Exception>? SuggestionFailed;
    public IReadOnlyList<object> Suggestions { get; private set; } = [];

    private CancellationTokenSource? _pending;
    private bool _synchronizing;
    private bool showingAll;

    public AutoCompleteBox() => Unloaded += (_, _) => Dismiss();

    partial void OnPartsDetaching() => Dismiss();

    partial void OnPartsApplied()
    {
        Input?.SetCurrentValue(TextBox.TextProperty, Text ?? "");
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
        if (!value) Dismiss();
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
        if (_synchronizing) return;
        Dismiss();
        _synchronizing = true;
        try { SetCurrentValue(TextProperty, ItemText.Get(SelectedItem, DisplayMemberPath)); }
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

    private void Dismiss()
    {
        showingAll = false;
        _pending?.Cancel();
        _pending = null;
        SetCurrentValue(IsDropDownOpenProperty, false);
        Suggestions = [];
        Results?.SetCurrentValue(ItemsControl.ItemsSourceProperty, Suggestions);
    }

    private async void Search(bool showAll = false)
    {
        Dismiss();
        showingAll = showAll;
        var query = Text ?? "";
        if (!showAll && string.IsNullOrWhiteSpace(query)) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        try
        {
            IEnumerable matches;
            if (SuggestAsync is { } provider)
            {
                await Task.Delay(Delay, request.Token);
                matches = await provider(query, request.Token);
            }
            else
            {
                matches = (ItemsSource?.OfType<object>() ?? []).Where(item =>
                    ItemText.Get(item, DisplayMemberPath).Contains(query, StringComparison.CurrentCultureIgnoreCase));
            }
            if (request.IsCancellationRequested) return;
            var items = matches?.OfType<object>().ToArray() ?? [];
            if (request.IsCancellationRequested) return;
            Suggestions = items;
            if (Results == null) return;
            Results.SetCurrentValue(ItemsControl.ItemsSourceProperty, items);
            if (items.Length > 0 && Input?.IsKeyboardFocused == true)
            {
                Results.SetCurrentValue(Selector.SelectedIndexProperty, 0);
                SetCurrentValue(IsDropDownOpenProperty, true);
            }
        }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested) SuggestionFailed?.Invoke(this, error);
        }
        finally
        {
            if (_pending == request) _pending = null;
        }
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
            case Key.Escape when IsDropDownOpen || _pending != null:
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

internal static class ItemText
{
    public static string Get(object? item, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            foreach (string part in path.Split('.'))
            {
                if (item is null) return "";
                item = TypeDescriptor.GetProperties(item)[part]?.GetValue(item);
            }
        return item?.ToString() ?? "";
    }
}
