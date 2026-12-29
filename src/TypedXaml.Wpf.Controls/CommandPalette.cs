using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>An in-window overlay. Place it last in a Grid and bind IsOpen or call Open.</summary>
[TemplatedControl]
public sealed partial class CommandPalette : ListBox
{
    [DependencyProperty(TwoWay = true)]
    public partial bool IsOpen { get; set; }

    /// <summary>Ancestor that receives the palette's key gestures. Omit to leave key handling to the host.</summary>
    [DependencyProperty] public partial FrameworkElement? GestureScope { get; set; }

    /// <summary>Opens the palette from within GestureScope.</summary>
    [DependencyProperty] public partial KeyGesture? OpenGesture { get; set; }

    /// <summary>Display text for the opener's tooltip and accessibility information.</summary>
    [DependencyProperty("")] public partial string OpenGestureText { get; private set; }

    [Part]
    private partial TextBox? Search { get; }

    [Part, PartEvent(nameof(Border.MouseLeftButtonDown), nameof(Dismiss))]
    private partial Border? Backdrop { get; }

    [DependencyProperty] public partial bool HasMatches { get; private set; }

    private string query = "";
    private IInputElement? previousFocus;
    private FrameworkElement? keySource;
    private readonly HashSet<PaletteCommand> watched = [];

    public CommandPalette()
    {
        AddHandler(Button.ClickEvent, new RoutedEventHandler(CommandClicked));
        Loaded += (_, _) =>
        {
            AttachGestures(GestureScope);
            if (IsOpen) ShowSearch();
        };
        Unloaded += (_, _) =>
        {
            AttachGestures(null);
            StopWatchingSearch();
            previousFocus = null;
        };
    }

    public void Open() => SetCurrentValue(IsOpenProperty, true);
    public void Close() => SetCurrentValue(IsOpenProperty, false);

    partial void OnGestureScopeChanged(FrameworkElement? value) => AttachGestures(IsLoaded ? value : null);

    partial void OnOpenGestureChanged(KeyGesture? value) =>
        OpenGestureText = value?.GetDisplayStringForCulture(CultureInfo.CurrentUICulture) ?? "";

    private void AttachGestures(FrameworkElement? scope)
    {
        if (ReferenceEquals(scope, keySource)) return;
        if (keySource != null) keySource.KeyDown -= OnScopeKeyDown;
        keySource = scope;
        if (keySource != null) keySource.KeyDown += OnScopeKeyDown;
    }

    private void OnScopeKeyDown(object sender, KeyEventArgs e)
    {
        // Bubble so a focused editor or existing input binding gets first refusal.
        // A closed palette is collapsed by its style. The containing view must still be visible.
        if (e.Handled || e.IsRepeat || !IsLoaded || !IsEnabled || !ReferenceEquals(sender, keySource) ||
            sender is not FrameworkElement { IsVisible: true, IsEnabled: true } scope ||
            VisualTreeHelper.GetParent(this) is not UIElement { IsVisible: true } || !scope.IsAncestorOf(this))
            return;

        if (OpenGesture?.Matches(scope, e) == true)
        {
            e.Handled = true;
            if (!IsOpen) Open();
            return;
        }

        // Use the current view and command properties, even after a replacement or a rebind.
        // Search hides container rows only while the palette is open.
        foreach (var item in Items)
        {
            if (item is not PaletteCommand { Gesture: { } gesture } command ||
                !gesture.Matches(scope, e) || !command.CanInvoke || IsOpen && !Matches(command))
                continue;
            e.Handled = true;
            command.Invoke();
            return;
        }
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            if (IsLoaded) ShowSearch();
            return;
        }

        StopWatchingSearch();
        var focus = previousFocus;
        previousFocus = null;
        if (focus is DependencyObject target && Window.GetWindow(this) is { IsActive: true } owner &&
            Window.GetWindow(target) == owner && (IsKeyboardFocusWithin || !owner.IsKeyboardFocusWithin))
            Keyboard.Focus(focus);
    }

    private void ShowSearch()
    {
        previousFocus = Keyboard.FocusedElement;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsOpen || !IsVisible || Search == null) return;
            if (Search.Text.Length == 0) Filter("");
            else Search.Clear();
            Search.Focus();
        }, DispatcherPriority.Input);
    }

    [OnTextChanged(nameof(Search))]
    private void SearchChanged()
    {
        if (Search is { } search) Filter(search.Text.Trim());
    }

    private bool Matches(object item) => item is PaletteCommand command &&
        (query.Length == 0 || command.Title?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
         command.DisplayShortcut?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ListBoxItem row)
            row.Visibility = Matches(item) ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnItemsChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        StopWatchingSearch();
        if (IsOpen && IsLoaded) Filter(query, keepSelection: true);
    }

    // Watch the items, including commands in collapsed or unrealized rows. The
    // host may keep an ItemsSource long after the palette leaves the window.
    private void StopWatchingSearch()
    {
        foreach (var item in watched) item.SearchPropertyChanged -= RefreshSearch;
        watched.Clear();
    }

    private void RefreshSearch(DependencyProperty property)
    {
        // Visibility also changes the empty state when no search text is entered.
        if (property == VisibilityProperty || query.Length != 0)
            Filter(query, keepSelection: true);
    }

    private void Filter(string text, bool keepSelection = false)
    {
        // Items.Filter would replace the filter on a view shared with the host.
        query = text;
        bool watch = IsOpen && IsLoaded && watched.Count == 0;
        bool any = false;
        for (int i = 0; i < Items.Count; i++)
        {
            if (watch && Items[i] is PaletteCommand command && watched.Add(command))
                command.SearchPropertyChanged += RefreshSearch;
            bool match = Matches(Items[i]);
            any |= match && Items[i] is PaletteCommand { Visibility: Visibility.Visible };
            if (ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem row)
                row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
        // A host can hide or disable several commands in one update. Never redirect
        // Enter to another match midway through that change. A new query or the
        // first result of an empty search still gets a keyboard target.
        bool selectFirst = !keepSelection || !HasMatches;
        HasMatches = any;
        if (!selectFirst && SelectedItem is PaletteCommand { Visibility: Visibility.Visible } selected && Matches(selected)) return;
        SetCurrentValue(SelectedIndexProperty, -1);
        if (selectFirst) MoveSelection(1);
    }

    private void MoveSelection(int step)
    {
        int start = SelectedIndex == -1 && step < 0 ? Items.Count : SelectedIndex;
        for (int i = start + step; i >= 0 && i < Items.Count; i += step)
        {
            if (Items[i] is not PaletteCommand { CanInvoke: true } command || !Matches(command)) continue;
            SetCurrentValue(SelectedIndexProperty, i);
            ScrollIntoView(command);
            break;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsOpen || e.Handled) return;
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Up:
            case Key.Down:
                MoveSelection(e.Key == Key.Up ? -1 : 1);
                break;
            case Key.Enter:
                if (SelectedItem is PaletteCommand command && Matches(command)) command.Invoke();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Dismiss(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Close();
    }

    private void CommandClicked(object sender, RoutedEventArgs e)
    {
        // Restore focus before WPF dispatches the command. Its handler may focus a new editor.
        if (e.OriginalSource is PaletteCommand) Close();
    }
}

/// <summary>A command button for a CommandPalette. Shortcut remains a display and search hint.</summary>
[TemplatedControl]
public sealed partial class PaletteCommand : Button
{
    [DependencyProperty("")] public partial string Title { get; set; }
    [DependencyProperty] public partial string? Shortcut { get; set; }
    /// <summary>A key gesture active in the owning palette's GestureScope.</summary>
    [DependencyProperty] public partial KeyGesture? Gesture { get; set; }
    /// <summary>The gesture's display text, or the legacy Shortcut hint when Gesture is unset.</summary>
    [DependencyProperty] public partial string? DisplayShortcut { get; private set; }

    internal event Action<DependencyProperty>? SearchPropertyChanged;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        // Watch the command's own visibility. IsVisible also changes when search hides its container.
        if (args.Property == VisibilityProperty || args.Property == TitleProperty || args.Property == DisplayShortcutProperty)
            SearchPropertyChanged?.Invoke(args.Property);
    }

    partial void OnGestureChanged(KeyGesture? value) => UpdateShortcut();
    partial void OnShortcutChanged(string? value) => UpdateShortcut();

    private void UpdateShortcut()
    {
        var text = Gesture?.GetDisplayStringForCulture(CultureInfo.CurrentUICulture) ?? Shortcut;
        if (DisplayShortcut == text) return;
        DisplayShortcut = text;
    }

    internal bool CanInvoke => Visibility == Visibility.Visible && IsEnabled && Command != null;

    internal void Invoke()
    {
        if (CanInvoke) OnClick();
    }
}
