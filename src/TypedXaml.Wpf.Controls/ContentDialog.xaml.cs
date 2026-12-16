using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public partial class ContentDialog : Control
{
    private Window? host;
    private bool pending;

    [Part, PartEvent(nameof(Button.Click), nameof(Accept))]
    private partial Button? Confirm { get; }

    [Part, PartEvent(nameof(Button.Click), nameof(Decline))]
    private partial Button? Cancel { get; }

    [DependencyProperty] public partial string? Title { get; set; }
    [DependencyProperty] public partial object? Body { get; set; }
    [DependencyProperty(Default = "OK")] public partial string PrimaryText { get; set; }
    [DependencyProperty(Default = "Cancel")] public partial string CloseText { get; set; }

    public event EventHandler<bool>? Completed;

    partial void OnPartsApplied() => ConfigureKeys(host != null);

    private void ConfigureKeys(bool showing)
    {
        Confirm?.SetCurrentValue(Button.IsDefaultProperty, showing);
        Cancel?.SetCurrentValue(Button.IsCancelProperty, showing);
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
    }

    private bool ShowCore(Window owner, CancellationToken token)
    {
        var focus = Keyboard.FocusedElement as UIElement;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!owner.IsVisible) return false;
            var window = new Window
            {
                Owner = owner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight
            };
            // Owned windows have a separate resource scope. Share the owner's
            // local palettes, including live changes, without exporting its styles.
            if (owner.Resources is Theme theme) window.Resources.MergedDictionaries.Add(theme);
            else
                foreach (var palette in owner.Resources.MergedDictionaries.OfType<Theme>())
                    window.Resources.MergedDictionaries.Add(palette);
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
            if (host != null) host.Content = null;
            host = null;
            pending = false;
            if (focus is { IsEnabled: true, IsVisible: true, Focusable: true } &&
                owner.IsActive && Window.GetWindow(focus) == owner && !owner.IsKeyboardFocusWithin)
                focus.Focus();
        }
    }

    private void Accept(object sender, RoutedEventArgs args) => Close(true);
    private void Decline(object sender, RoutedEventArgs args) => Close(false);
    private void Close(bool accepted)
    {
        if (host != null) host.DialogResult = accepted;
        else Completed?.Invoke(this, accepted);
    }
}
