using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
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

    [DependencyProperty]
    public partial IEnumerable? ItemsSource { get; set; }

    [DependencyProperty("")]
    public partial string DisplayMemberPath { get; set; }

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

    private bool _syncing;
    private bool CanEdit => SelectedItems is { IsReadOnly: false, IsFixedSize: false };

    public MultiSelectComboBox()
    {
        SetCurrentValue(SelectedItemsProperty, new ObservableCollection<object>());
        Unloaded += (_, _) => SetCurrentValue(IsDropDownOpenProperty, false);
    }

    partial void OnPartsDetaching()
    {
        if (Options != null) CollectionChangedEventManager.RemoveHandler(Options.Items, ItemsChanged);
        Chips?.RemoveHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RemoveChip));
    }

    partial void OnPartsApplied()
    {
        if (Options != null)
        {
            Options.SetCurrentValue(ListBox.SelectionModeProperty, SelectionMode.Multiple);
            CollectionChangedEventManager.AddHandler(Options.Items, ItemsChanged);
        }
        Chips?.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RemoveChip));
        Synchronize();
    }

    private void SelectionSourceChanged(IList? previous, IList? current)
    {
        if (previous is INotifyCollectionChanged oldList)
            CollectionChangedEventManager.RemoveHandler(oldList, SelectedItemsChanged);
        if (current is INotifyCollectionChanged newList)
            CollectionChangedEventManager.AddHandler(newList, SelectedItemsChanged);
        Synchronize();
    }

    partial void OnItemsSourceChanged(IEnumerable? value) => Synchronize();
    partial void OnDisplayMemberPathChanged(string value) => Synchronize();

    private void SelectedItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => Synchronize();

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_syncing || Options == null) return;
        _syncing = true;
        try { ProjectSelection(); }
        finally { _syncing = false; }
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
            if (item != null && Options.Items.Contains(item) && !Options.SelectedItems.Contains(item))
                Options.SelectedItems.Add(item);
    }

    private void Synchronize()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            Arrow?.SetCurrentValue(IsEnabledProperty, CanEdit);
            if (Options != null)
            {
                Options.SetCurrentValue(ItemsControl.ItemsSourceProperty, ItemsSource);
                Options.SetCurrentValue(ItemsControl.DisplayMemberPathProperty, DisplayMemberPath ?? "");
                Options.SetCurrentValue(IsEnabledProperty, CanEdit);
                ProjectSelection();
            }
            if (Chips == null) return;
            Chips.Children.Clear();
            if (SelectedItems == null) return;
            foreach (var item in SelectedItems)
            {
                if (item is null) continue;
                var text = ItemText.Get(item, DisplayMemberPath);
                var remove = new Button
                {
                    Content = new TextBlock { Text = text + "  ×", TextTrimming = TextTrimming.CharacterEllipsis },
                    Margin = new Thickness(2), Padding = new Thickness(6, 2, 6, 2),
                    ToolTip = "Remove " + text, IsEnabled = CanEdit, Tag = item
                };
                remove.SetResourceReference(StyleProperty, Theme.Key("Button"));
                AutomationProperties.SetName(remove, "Remove " + text);
                Chips.Children.Add(remove);
            }
        }
        finally { _syncing = false; }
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
        if (!CanEdit || args.Source is not Button { Tag: { } item }) return;
        args.Handled = true;
        bool restoreFocus = Chips?.IsKeyboardFocusWithin == true;
        SelectedItems!.Remove(item);
        if (SelectedItems is not INotifyCollectionChanged) Synchronize();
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
            if (Options.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first) first.Focus();
            else Options.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OptionsKey(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Escape or Key.Enter or Key.Tab)) return;
        SetCurrentValue(IsDropDownOpenProperty, false);
        Arrow?.Focus();
        if (args.Key == Key.Tab)
            Arrow?.MoveFocus(new TraversalRequest(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
                ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
        args.Handled = true;
    }
}
