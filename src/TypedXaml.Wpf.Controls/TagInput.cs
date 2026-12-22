using System.Collections;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>An editable tag/chip input supporting Enter or comma to add and Backspace to remove.</summary>
[TemplatedControl]
public sealed partial class TagInput : Control
{
    public static readonly RoutedUICommand RemoveTagCommand = new("Remove tag", nameof(RemoveTagCommand), typeof(TagInput));

    [Part]
    [PartEvent(nameof(TextBox.PreviewKeyDown), nameof(OnInputPreviewKeyDown))]
    private partial TextBox? Input { get; }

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
        TagAdded?.Invoke(this, value);
        return true;
    }

    public bool RemoveTag(object? item)
    {
        if (item is null || Tags is not { } list || list.IsReadOnly || list.IsFixedSize || !list.Contains(item)) return false;
        list.Remove(item);
        TagRemoved?.Invoke(this, item.ToString() ?? string.Empty);
        return true;
    }

    private void OnRemoveTagExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (RemoveTag(e.Parameter))
            e.Handled = true;
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Input is not { } input) return;

        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Enter or Key.OemComma)
        {
            var raw = input.Text.Trim();
            if (raw.Length > 0)
            {
                var addedAny = false;
                foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (TryAddTag(part))
                        addedAny = true;
                }
                if (addedAny)
                    input.Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.OemComma)
            {
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Back && string.IsNullOrEmpty(input.Text) && Tags is { Count: > 0 } list)
        {
            // Holding Backspace clears the text, but must not continue into the tags.
            e.Handled = true;
            if (e.IsRepeat) return;
            var last = list[list.Count - 1];
            RemoveTag(last);
        }
    }
}
