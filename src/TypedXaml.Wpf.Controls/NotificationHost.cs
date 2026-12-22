using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Shows one announcement at a time. Mouse hover and keyboard focus pause automatic dismissal.</summary>
public sealed class NotificationHost : InfoBar
{
    private sealed record Entry(string Message, Severity Severity, TimeSpan Duration,
        string? ActionText, ICommand? Command, object? Parameter);

    private readonly Queue<Entry> queue = new();
    private readonly DispatcherTimer timer;
    private TimeSpan duration;
    private Entry? current;
    private readonly FocusReturn focus;

    static NotificationHost() =>
        IsOpenProperty.OverrideMetadata(typeof(NotificationHost), new FrameworkPropertyMetadata(false));

    public NotificationHost()
    {
        focus = new FocusReturn(this);
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        timer.Tick += (_, _) => Dismiss();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnActionClick));
        MouseEnter += (_, _) => UpdateTimer();
        MouseLeave += (_, _) => UpdateTimer();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => Clear();
    }

    public void Show(string message, Severity severity = Severity.Information, TimeSpan? duration = null)
        => Enqueue(message, severity, duration, null, null, null);

    public void ShowAction(string message, string actionText, ICommand command, object? parameter = null,
        Severity severity = Severity.Information, TimeSpan? duration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionText);
        ArgumentNullException.ThrowIfNull(command);
        Enqueue(message, severity, duration, actionText, command, parameter);
    }

    private void Enqueue(string message, Severity severity, TimeSpan? duration, string? actionText,
        ICommand? command, object? parameter)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var delay = duration ?? TimeSpan.FromSeconds(5);
        if (delay < TimeSpan.Zero || delay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(duration));
        queue.Enqueue(new(message, severity, delay, actionText, command, parameter));
        if (!IsOpen) ShowNext();
    }

    private void OnActionClick(object sender, RoutedEventArgs args)
    {
        if (current is not { Command: { } command } entry || args.OriginalSource is not ButtonBase button || button.Command != command) return;
        // WPF raises Click before it runs the command. Close afterwards, before more input can repeat the action.
        Dispatcher.InvokeAsync(() => { if (ReferenceEquals(current, entry)) Dismiss(); }, DispatcherPriority.Send);
    }

    public void Clear()
    {
        VerifyAccess();
        queue.Clear();
        timer.Stop();
        Dismiss();
    }

    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        focus.Entering(e.OldFocus);
        base.OnPreviewGotKeyboardFocus(e);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if (args.Property == IsOpenProperty && !IsOpen) ShowNext();
    }

    private void ShowNext()
    {
        timer.Stop();
        queue.TryDequeue(out var entry);
        current = entry;
        SetCurrentValue(ActionCommandProperty, null);
        SetCurrentValue(ActionTextProperty, entry?.ActionText);
        SetCurrentValue(ActionParameterProperty, entry?.Parameter);
        if (entry == null)
        {
            focus.Restore();
            return;
        }
        SetCurrentValue(ActionCommandProperty, entry.Command);
        duration = entry.Duration;
        SetCurrentValue(SeverityProperty, entry.Severity);
        SetCurrentValue(MessageProperty, entry.Message);
        SetCurrentValue(IsOpenProperty, true);
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        timer.Stop();
        if (!IsLoaded || !IsOpen || duration == TimeSpan.Zero || IsMouseOver || IsKeyboardFocusWithin) return;
        timer.Interval = duration;
        timer.Start();
    }
}
