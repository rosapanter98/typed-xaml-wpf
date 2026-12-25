using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Edits a mutable list in place. Provide an editor template and item factory for records.</summary>
[TemplatedControl]
public sealed partial class CollectionEditor : Control, IPendingInputEditor
{
    [DependencyProperty(Changed = nameof(SourceChanged))]
    public partial IList? ItemsSource { get; set; }

    [DependencyProperty] public partial DataTemplate? ItemTemplate { get; set; }
    [DependencyProperty] public partial DataTemplate? EditorTemplate { get; set; }
    [DependencyProperty] public partial Func<object>? CreateItem { get; set; }

    [Part]
    [PartEvent(nameof(ListBox.SelectionChanged), nameof(Selected))]
    [PartEvent(nameof(ListBox.PreviewKeyDown), nameof(ListKey))]
    private partial ListBox? Items { get; }

    [Part]
    [PartEvent(nameof(TextBox.TextChanged), nameof(TextEdited))]
    [PartEvent(nameof(TextBox.LostKeyboardFocus), nameof(Blur))]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(EditKey))]
    private partial TextBox? Text { get; }

    [Part] private partial ContentPresenter? Editor { get; }

    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Click))]
    private partial ButtonBase? Add { get; }

    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Click))]
    private partial ButtonBase? Remove { get; }

    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Click))]
    private partial ButtonBase? Up { get; }

    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Click))]
    private partial ButtonBase? Down { get; }

    private ListCollectionView? view;
    private int editingIndex = -1;
    private string? original;
    private bool updating;
    private bool pending;

    bool IPendingInputEditor.HasPendingInput => pending;
    // Any text is a valid entry.
    bool IPendingInputEditor.InvalidInput => false;
    string IPendingInputEditor.InvalidMessage => "";
    private event EventHandler? PendingChanged;
    event EventHandler? IPendingInputEditor.PendingChanged
    {
        add => PendingChanged += value;
        remove => PendingChanged -= value;
    }
    void IPendingInputEditor.CommitInput() => Commit();
    void IPendingInputEditor.DiscardInput() => RestoreText();

    static partial void OnStyleInitialized() =>
        FocusableProperty.OverrideMetadata(typeof(CollectionEditor), new FrameworkPropertyMetadata(false));

    public CollectionEditor()
    {
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private void OnSourceChanged(object sender, SourceChangedEventArgs e)
    {
        if (e.NewSource == null)
        {
            if (ItemsSource is INotifyCollectionChanged list)
                CollectionChangedEventManager.RemoveHandler(list, ItemsChanged);
            ReleaseView();
        }
        else
        {
            if (ItemsSource is INotifyCollectionChanged list)
            {
                CollectionChangedEventManager.RemoveHandler(list, ItemsChanged);
                CollectionChangedEventManager.AddHandler(list, ItemsChanged);
            }
            if (view == null && Items != null && ItemsSource != null) ResetList(editingIndex);
        }
    }

    partial void OnEditorTemplateChanged(DataTemplate? value) => UpdateEditor();
    partial void OnCreateItemChanged(Func<object>? value) => UpdateEditor();
    partial void OnPartsApplied() => ResetList(editingIndex);
    partial void OnPartsDetaching() => ReleaseView();

    private void ReleaseView()
    {
        // Our private view subscribes directly to the source. Retired views must stop observing it.
        if (Items != null && ReferenceEquals(Items.ItemsSource, view))
        {
            var wasUpdating = updating;
            updating = true;
            try { Items.ClearValue(ItemsControl.ItemsSourceProperty); }
            finally { updating = wasUpdating; }
        }
        view?.DetachFromSourceCollection();
        view = null;
    }

    private void SourceChanged(IList? previous, IList? current)
    {
        if (previous is INotifyCollectionChanged oldList)
            CollectionChangedEventManager.RemoveHandler(oldList, ItemsChanged);
        if (current is INotifyCollectionChanged newList)
            CollectionChangedEventManager.AddHandler(newList, ItemsChanged);
        ResetList();
    }

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (updating) return;
        // Follow the edited row, so text that is still being typed lands in the right place.
        if (editingIndex >= 0)
        {
            if (args.Action == NotifyCollectionChangedAction.Add && args.NewStartingIndex >= 0 &&
                args.NewItems is { Count: > 0 } added && args.NewStartingIndex <= editingIndex)
                editingIndex += added.Count;
            else if (args.Action == NotifyCollectionChangedAction.Remove && args.OldStartingIndex >= 0 &&
                     args.OldItems is { Count: > 0 } removed && args.OldStartingIndex + removed.Count <= editingIndex)
                editingIndex -= removed.Count;
            else if (args.Action == NotifyCollectionChangedAction.Move &&
                     args.OldStartingIndex >= 0 && args.NewStartingIndex >= 0)
                editingIndex = args.OldStartingIndex == editingIndex ? args.NewStartingIndex
                    : editingIndex - (args.OldStartingIndex < editingIndex ? 1 : 0) +
                      (args.NewStartingIndex <= editingIndex - (args.OldStartingIndex < editingIndex ? 1 : 0) ? 1 : 0);
        }
        // The list box can still report the old index here.
        UpdateEditor(sameRow: original != null && Items?.SelectedItem as string == original && editingIndex >= 0 &&
            editingIndex < ItemsSource?.Count && Equals(ItemsSource[editingIndex], original));
    }

    private void ResetList(int selection = 0)
    {
        ReleaseView();
        // A replacement PART_Text starts empty even when the selected row is unchanged.
        editingIndex = -1;
        original = null;
        if (Items == null) return;
        // Use a private view to keep the editing index independent of filters and sorting in other controls.
        view = ItemsSource is { } list ? new ListCollectionView(list) : null;
        Items.SetCurrentValue(ItemsControl.ItemsSourceProperty, view);
        Items.SetCurrentValue(Selector.SelectedIndexProperty,
            Items.Items.Count > 0 ? Math.Clamp(selection, 0, Items.Items.Count - 1) : -1);
        UpdateEditor();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && e.OriginalSource == Items) UpdateEditor();
    }

    private void UpdateEditor(bool sameRow = false)
    {
        if (Items == null) return;
        var source = ItemsSource;
        int index = sameRow ? editingIndex : Items.SelectedIndex;
        var editable = source is { IsReadOnly: false, IsFixedSize: false };
        Add?.SetCurrentValue(IsEnabledProperty, editable && (CreateItem != null || source is IList<string>));
        Remove?.SetCurrentValue(IsEnabledProperty, editable && index >= 0);
        Up?.SetCurrentValue(IsEnabledProperty, editable && index > 0);
        Down?.SetCurrentValue(IsEnabledProperty, editable && index >= 0 && index + 1 < source!.Count);

        var selected = Items.SelectedItem;
        if (Editor != null)
        {
            Editor.SetCurrentValue(ContentPresenter.ContentProperty, selected);
            Editor.SetCurrentValue(VisibilityProperty, EditorTemplate != null && index >= 0 ? Visibility.Visible : Visibility.Collapsed);
            Editor.SetCurrentValue(IsEnabledProperty, editable);
        }
        string? value = selected as string;
        if (!sameRow && (index != editingIndex || value != original))
        {
            editingIndex = index;
            original = value;
            Text?.SetCurrentValue(TextBox.TextProperty, value ?? "");
        }
        if (Text != null)
        {
            Text.SetCurrentValue(VisibilityProperty, EditorTemplate == null && value != null ? Visibility.Visible : Visibility.Collapsed);
            Text.SetCurrentValue(TextBoxBase.IsReadOnlyProperty, !editable);
        }
        RefreshPending();
    }

    private void TextEdited(object sender, TextChangedEventArgs e) => RefreshPending();

    private void RefreshPending()
    {
        bool value = Text is { IsReadOnly: false } && EditorTemplate == null && original != null && Text.Text != original;
        if (pending == value) return;
        pending = value;
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RestoreText() => Text?.SetCurrentValue(TextBox.TextProperty, original ?? "");

    private void Blur(object sender, KeyboardFocusChangedEventArgs e) => Commit();

    private void EditKey(object sender, KeyEventArgs e)
    {
        // Without an edit, the keys belong to the surrounding form or dialog.
        if (Text == null || Text.Text == (original ?? "")) return;
        if (e.Key == Key.Enter) Commit();
        else if (e.Key == Key.Escape) RestoreText();
        else return;
        e.Handled = true;
    }

    private void Commit()
    {
        if (updating || Text == null || Text.IsReadOnly || EditorTemplate != null || original == null ||
            Text.Text == original || ItemsSource is not { } list || editingIndex < 0 ||
            editingIndex >= list.Count || !Equals(list[editingIndex], original)) return;
        var index = editingIndex;
        UpdateList(() => list[index] = Text.Text, index);
    }

    private void ListKey(object sender, KeyEventArgs e)
    {
        var button = (Keyboard.Modifiers, e.Key == Key.System ? e.SystemKey : e.Key) switch
        {
            (ModifierKeys.None, Key.Delete) => Remove,
            (ModifierKeys.Alt, Key.Up) => Up,
            (ModifierKeys.Alt, Key.Down) => Down,
            (ModifierKeys.Control, Key.N) => Add,
            _ => null
        };
        if (button?.IsEnabled != true) return;
        Act(button);
        e.Handled = true;
    }

    private void Click(object sender, RoutedEventArgs e) => Act(sender);

    private void Act(object sender)
    {
        if (Items == null || ItemsSource is not { IsReadOnly: false, IsFixedSize: false } list) return;
        int index = Items.SelectedIndex;
        if (sender == Add && (CreateItem != null || list is IList<string>))
        {
            object entry = CreateItem == null ? "" : CreateItem();
            UpdateList(() => list.Add(entry), list.Count);
            if (Text?.IsVisible == true) { Text.Focus(); Text.SelectAll(); }
            return;
        }
        if (index < 0 || index >= list.Count) return;
        if (sender == Remove) UpdateList(() => list.RemoveAt(index), Math.Min(index, list.Count - 2));
        else
        {
            int next = sender == Up ? index - 1 : index + 1;
            if (next < 0 || next >= list.Count) return;
            UpdateList(() =>
            {
                var entry = list[index];
                list.RemoveAt(index);
                list.Insert(next, entry);
            }, next);
        }
    }

    private void UpdateList(Action change, int index)
    {
        updating = true;
        try
        {
            change();
            if (ItemsSource is not INotifyCollectionChanged) Items!.Items.Refresh();
            Items!.SetCurrentValue(Selector.SelectedIndexProperty, index);
            if (index >= 0) Items.ScrollIntoView(Items.SelectedItem);
        }
        finally { updating = false; UpdateEditor(); }
    }
}
