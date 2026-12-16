using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Displays the current loading or error state above a grid's existing content.</summary>
public static class State
{
    public static readonly DependencyProperty LoadingProperty = DependencyProperty.RegisterAttached(
        "Loading", typeof(bool), typeof(State), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty LoadingTextProperty = DependencyProperty.RegisterAttached(
        "LoadingText", typeof(string), typeof(State), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty ErrorProperty = DependencyProperty.RegisterAttached(
        "Error", typeof(string), typeof(State), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty RetryCommandProperty = DependencyProperty.RegisterAttached(
        "RetryCommand", typeof(ICommand), typeof(State), new PropertyMetadata(null, Changed));

    [AttachedPropertyBrowsableForType(typeof(Grid))]
    public static bool GetLoading(Grid grid) => (bool)grid.GetValue(LoadingProperty);
    public static void SetLoading(Grid grid, bool value) => grid.SetValue(LoadingProperty, value);

    [AttachedPropertyBrowsableForType(typeof(Grid))]
    public static string? GetLoadingText(Grid grid) => (string?)grid.GetValue(LoadingTextProperty);
    public static void SetLoadingText(Grid grid, string? value) => grid.SetValue(LoadingTextProperty, value);

    [AttachedPropertyBrowsableForType(typeof(Grid))]
    public static string? GetError(Grid grid) => (string?)grid.GetValue(ErrorProperty);
    public static void SetError(Grid grid, string? value) => grid.SetValue(ErrorProperty, value);

    [AttachedPropertyBrowsableForType(typeof(Grid))]
    public static ICommand? GetRetryCommand(Grid grid) => (ICommand?)grid.GetValue(RetryCommandProperty);
    public static void SetRetryCommand(Grid grid, ICommand? value) => grid.SetValue(RetryCommandProperty, value);

    private static readonly DependencyProperty OverlayProperty = DependencyProperty.RegisterAttached(
        "Overlay", typeof(StateOverlay), typeof(State));

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not Grid grid) return;
        grid.Loaded -= Refresh;
        if (grid.IsLoaded) Refresh(grid, EventArgs.Empty);
        else if (GetLoading(grid) || !string.IsNullOrWhiteSpace(GetError(grid))) grid.Loaded += Refresh;
    }

    private static void Refresh(object sender, EventArgs args)
    {
        var grid = (Grid)sender;
        grid.Loaded -= Refresh;
        var overlay = (StateOverlay?)grid.GetValue(OverlayProperty);
        var busy = GetLoading(grid);
        var error = GetError(grid);
        if (!busy && string.IsNullOrWhiteSpace(error))
        {
            if (overlay is null) return;
            grid.Unloaded -= Unload;
            grid.ClearValue(OverlayProperty);
            overlay.Dismiss(grid, restoreFocus: true);
            return;
        }

        if (overlay is null)
        {
            overlay = new StateOverlay();
            grid.SetValue(OverlayProperty, overlay);
            grid.Unloaded += Unload;
            grid.Children.Add(overlay);
        }
        overlay.ShowState(grid, busy, busy ? GetLoadingText(grid) : error, busy ? null : GetRetryCommand(grid));
    }

    private static void Unload(object sender, RoutedEventArgs args)
    {
        var grid = (Grid)sender;
        grid.Unloaded -= Unload;
        if (grid.GetValue(OverlayProperty) is StateOverlay overlay)
        {
            grid.ClearValue(OverlayProperty);
            overlay.Dismiss(grid, restoreFocus: false);
        }
        grid.Loaded += Refresh;
    }
}
