using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class ContentDialog : Control
{
    private Window? host;
    private bool pending;

    [Part]
    private partial Button? Confirm { get; }

    [Part]
    private partial Button? Cancel { get; }

    [Part]
    private partial Button? Secondary { get; }

    internal string? SecondaryText { get; init; }
    internal bool SecondaryChosen { get; private set; }

    [DependencyProperty] public partial string? Title { get; set; }
    [DependencyProperty] public partial object? Body { get; set; }
    [DependencyProperty("OK")] public partial string PrimaryText { get; set; }
    [DependencyProperty("Cancel")] public partial string CloseText { get; set; }

    public event EventHandler<bool>? Completed;

    partial void OnPartsApplied() => ConfigureKeys(host != null);

    private void ConfigureKeys(bool showing)
    {
        Confirm?.SetCurrentValue(Button.IsDefaultProperty, showing);
        Cancel?.SetCurrentValue(Button.IsCancelProperty, showing);
        if (SecondaryText != null && Secondary != null)
        {
            Secondary.SetCurrentValue(Button.ContentProperty, SecondaryText);
            Secondary.SetCurrentValue(VisibilityProperty, Visibility.Visible);
        }
    }

    public bool ShowDialog(Window owner)
    {
        Reserve(owner);
        return ShowCore(owner, default);
    }

    /// <summary>Queues a native owned modal on the UI dispatcher. Await the result on the UI thread.</summary>
    public Task<bool> ShowAsync(Window owner, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<bool>(cancellationToken);
        Reserve(owner);
        // Keep the cancellation cleanup inside the dispatcher operation, including
        // the case where the token was cancelled before the window could open.
        return Dispatcher.InvokeAsync(() => ShowCore(owner, cancellationToken), DispatcherPriority.Normal).Task;
    }

    private void Reserve(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        VerifyAccess();
        owner.VerifyAccess();
        // IsLoaded can stay true until the next dispatcher turn after detaching.
        if (pending || Parent != null || System.Windows.Media.VisualTreeHelper.GetParent(this) != null)
            throw new InvalidOperationException("A dialog can only be shown when unparented and idle.");
        if (!owner.IsVisible)
            throw new InvalidOperationException("A dialog needs a visible owner.");
        pending = true;
        SecondaryChosen = false;
    }

    private bool ShowCore(Window owner, CancellationToken token)
    {
        var focus = Keyboard.FocusedElement as UIElement;
        Window? window = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!owner.IsVisible) return false;
            window = new Window
            {
                Owner = owner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight
            };
            // Owned windows have a separate resource scope. Share the owner's
            // local palettes, including live changes, without exporting its styles.
            if (WindowAppearance.FindLocalTheme(owner) is { } theme) window.Resources.MergedDictionaries.Add(theme);
            ControlText.Inherit(window, owner);
            window.SetBinding(FlowDirectionProperty, new Binding(nameof(FlowDirection)) { Source = owner });
            window.SetResourceReference(BackgroundProperty, Theme.Key("Surface"));
            window.SetBinding(Window.TitleProperty, new Binding(nameof(Title)) { Source = this, TargetNullValue = "" });
            window.SetBinding(DataContextProperty, new Binding(nameof(DataContext)) { Source = owner });
            AutomationProperties.SetIsDialog(window, true);
            host = window;
            window.Content = this;
            ConfigureKeys(true);
            using var registration = token.Register(() =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ReferenceEquals(host, window) && window.IsVisible) window.Close();
                })));
            var accepted = window.ShowDialog() == true;
            token.ThrowIfCancellationRequested();
            Completed?.Invoke(this, accepted);
            return accepted;
        }
        finally
        {
            ConfigureKeys(false);
            if (window != null)
            {
                window.Content = null;
                BindingOperations.ClearAllBindings(window);
                window.Owner = null;
            }
            host = null;
            pending = false;
            if (focus is { IsEnabled: true, IsVisible: true, Focusable: true } &&
                owner.IsActive && Window.GetWindow(focus) == owner && !owner.IsKeyboardFocusWithin)
                focus.Focus();
        }
    }

    [OnClick(nameof(Confirm))]
    private void Accept() => Close(true);
    [OnClick(nameof(Cancel))]
    private void Decline() => Close(false);
    [OnClick(nameof(Secondary))]
    private void ChooseSecondary()
    {
        SecondaryChosen = true;
        Close(false);
    }
    private void Close(bool accepted)
    {
        if (host is { IsVisible: true }) host.DialogResult = accepted;
        else if (host is null) Completed?.Invoke(this, accepted);
    }
}
