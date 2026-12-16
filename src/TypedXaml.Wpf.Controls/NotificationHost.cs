using System.Windows;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>Shows one announcement at a time. Mouse hover and keyboard focus pause automatic dismissal.</summary>
public sealed class NotificationHost : InfoBar
{
    private readonly Queue<(string Message, Severity Severity, TimeSpan Duration)> queue = new();
    private readonly DispatcherTimer timer;
    private TimeSpan duration;

    static NotificationHost() =>
        IsOpenProperty.OverrideMetadata(typeof(NotificationHost), new FrameworkPropertyMetadata(false));

    public NotificationHost()
    {
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        timer.Tick += (_, _) => Dismiss();
        MouseEnter += (_, _) => UpdateTimer();
        MouseLeave += (_, _) => UpdateTimer();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => Clear();
    }

    public void Show(string message, Severity severity = Severity.Information, TimeSpan? duration = null)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var delay = duration ?? TimeSpan.FromSeconds(5);
        if (delay < TimeSpan.Zero || delay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(duration));
        queue.Enqueue((message, severity, delay));
        if (!IsOpen) ShowNext();
    }

    public void Clear()
    {
        VerifyAccess();
        queue.Clear();
        timer.Stop();
        Dismiss();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if (args.Property == IsOpenProperty && !IsOpen) ShowNext();
    }

    private void ShowNext()
    {
        timer.Stop();
        if (!queue.TryDequeue(out var entry)) return;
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
