using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>An editable tag/chip input supporting Enter or comma to add and Backspace to remove.</summary>
[TemplatedControl]
public sealed partial class TagInput : Control
{
    public static readonly RoutedUICommand RemoveTagCommand = new("Remove tag", nameof(RemoveTagCommand), typeof(TagInput));

    [Part]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(OnInputPreviewKeyDown))]
    [PartEvent(nameof(TextBox.PreviewTextInput), nameof(OnInputPreviewTextInput))]
    private partial TextBox? Input { get; }

    /// <summary>Edits the bound collection in place. Use Mode=TwoWay to write back a new collection when the source is null.</summary>
    [DependencyProperty] public partial IList? Tags { get; set; }
    [DependencyProperty("Add tag...")] public partial string? Placeholder { get; set; }
    [DependencyProperty] public partial bool AllowDuplicates { get; set; }
    [DependencyProperty] public partial int MaxTags { get; set; }

    public event EventHandler<string>? TagAdded;
    public event EventHandler<string>? TagRemoved;

    public TagInput()
    {
        CommandBindings.Add(new CommandBinding(RemoveTagCommand, OnRemoveTagExecuted, OnRemoveTagCanExecute));
    }

    partial void OnTagsChanged(IList? value) => CommandManager.InvalidateRequerySuggested();

    private void OnRemoveTagCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = Tags is { IsReadOnly: false, IsFixedSize: false };
    }

    public bool TryAddTag(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return false;

        var list = Tags;
        if (list is null)
        {
            list = new ObservableCollection<string>();
            SetCurrentValue(TagsProperty, list);
        }
        if (list.IsReadOnly || list.IsFixedSize) return false;
        if (MaxTags > 0 && list.Count >= MaxTags) return false;
        if (!AllowDuplicates)
        {
            foreach (var existing in list)
            {
                if (string.Equals(existing?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        list.Add(value);
        RefreshChips(list);
        TagAdded?.Invoke(this, value);
        return true;
    }

    public bool RemoveTag(object? item)
    {
        if (item is null || Tags is not { } list || list.IsReadOnly || list.IsFixedSize) return false;
        var index = list.IndexOf(item);
        if (index < 0) return false;
        RemoveAt(list, index);
        return true;
    }

    private void RemoveAt(IList list, int index)
    {
        var item = list[index];
        list.RemoveAt(index);
        RefreshChips(list);
        TagRemoved?.Invoke(this, item?.ToString() ?? string.Empty);
    }

    private static void RefreshChips(IList list)
    {
        // A plain list does not tell the chips about the change.
        if (list is not INotifyCollectionChanged) CollectionViewSource.GetDefaultView(list)?.Refresh();
    }

    private void OnRemoveTagExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (RemoveTag(e.Parameter))
            e.Handled = true;
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Input is not { } input) return;

        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
            e.Handled = CommitInput(input);
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Back && string.IsNullOrEmpty(input.Text) && Tags is { Count: > 0 } list)
        {
            // Holding Backspace clears the text, but must not continue into the tags.
            e.Handled = true;
            if (e.IsRepeat) return;
            if (list is { IsReadOnly: false, IsFixedSize: false }) RemoveAt(list, list.Count - 1);
        }
    }

    // The comma key types a letter on some keyboards, so read the character instead.
    private void OnInputPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text != "," || Input is not { } input) return;
        CommitInput(input);
        e.Handled = true;
    }

    private bool CommitInput(TextBox input)
    {
        if (string.IsNullOrWhiteSpace(input.Text)) return false;
        var added = false;
        var left = new List<string>();
        foreach (var part in input.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (TryAddTag(part)) added = true;
            else if (MaxTags > 0 && Tags?.Count >= MaxTags) left.Add(part);
        if (!added) return true;
        // Keep what did not fit, so the user can remove a tag and try again.
        input.Text = string.Join(", ", left);
        input.CaretIndex = input.Text.Length;
        return true;
    }
}
