using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>An in-window overlay. Place it last in a Grid and bind IsOpen or call Open.</summary>
[TemplatedControl]
public sealed partial class CommandPalette : ListBox
{
    [DependencyProperty(TwoWay = true)]
    public partial bool IsOpen { get; set; }

    [Part, PartEvent(nameof(TextBox.TextChanged), nameof(SearchChanged))]
    private partial TextBox? Search { get; }

    [Part, PartEvent(nameof(Border.MouseLeftButtonDown), nameof(Dismiss))]
    private partial Border? Backdrop { get; }

    [DependencyProperty] public partial bool HasMatches { get; private set; }

    private string query = "";
    private IInputElement? previousFocus;

    public CommandPalette()
    {
        AddHandler(Button.ClickEvent, new RoutedEventHandler(CommandClicked));
        Loaded += (_, _) => { if (IsOpen) ShowSearch(); };
        Unloaded += (_, _) => previousFocus = null;
    }

    public void Open() => SetCurrentValue(IsOpenProperty, true);
    public void Close() => SetCurrentValue(IsOpenProperty, false);

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            if (IsLoaded) ShowSearch();
            return;
        }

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

    private void SearchChanged(object sender, TextChangedEventArgs args)
        => Filter(((TextBox)sender).Text.Trim());

    private bool Matches(object item) => item is PaletteCommand command &&
        (query.Length == 0 || command.Title?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
         command.Shortcut?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ListBoxItem row)
            row.Visibility = Matches(item) ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnItemsChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        if (IsOpen && IsLoaded) Filter(query);
    }

    private void Filter(string text)
    {
        // Items.Filter would replace the filter on a view shared with the host.
        query = text;
        bool any = false;
        for (int i = 0; i < Items.Count; i++)
        {
            bool match = Matches(Items[i]);
            any |= match && Items[i] is PaletteCommand { Visibility: Visibility.Visible };
            if (ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem row)
                row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
        HasMatches = any;
        SelectedIndex = -1;
        MoveSelection(1);
    }

    private void MoveSelection(int step)
    {
        int start = SelectedIndex == -1 && step < 0 ? Items.Count : SelectedIndex;
        for (int i = start + step; i >= 0 && i < Items.Count; i += step)
        {
            if (Items[i] is not PaletteCommand { CanInvoke: true } command || !Matches(command)) continue;
            SelectedIndex = i;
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

/// <summary>A command button for a CommandPalette. Shortcut is a display and search hint.</summary>
[TemplatedControl]
public sealed partial class PaletteCommand : Button
{
    [DependencyProperty(Default = "")] public partial string Title { get; set; }
    [DependencyProperty] public partial string? Shortcut { get; set; }

    internal bool CanInvoke => Visibility == Visibility.Visible && IsEnabled && Command != null;

    internal void Invoke()
    {
        if (CanInvoke) OnClick();
    }
}
