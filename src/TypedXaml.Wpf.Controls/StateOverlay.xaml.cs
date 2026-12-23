using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

internal partial class StateOverlay : UserControl
{
    private readonly Dictionary<UIElement, AnimationClock> blocked = new();
    private WeakReference<UIElement>? previous;
    private bool active;

    public StateOverlay()
    {
        InitializeComponent();
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private void OnSourceChanged(object? sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null)
            LayoutUpdated -= OnLayoutUpdated;
        else if (active)
        {
            LayoutUpdated -= OnLayoutUpdated;
            LayoutUpdated += OnLayoutUpdated;
        }
    }

    internal void ShowState(Grid host, bool busy, string? text, ICommand? command)
    {
        var moveFocus = host.IsKeyboardFocusWithin;
        if (moveFocus && !IsKeyboardFocusWithin && Keyboard.FocusedElement is UIElement focused)
        {
            // A state that returns at once can find its retiring overlay focused. Keep the editor that it remembers.
            var retiring = host.Children.OfType<StateOverlay>().FirstOrDefault(o => o != this && o.IsKeyboardFocusWithin);
            previous = retiring?.previous ?? new WeakReference<UIElement>(focused);
        }

        Message.Text = busy && string.IsNullOrWhiteSpace(text) ? "Loading…" : text ?? "";
        AutomationProperties.SetName(this, Message.Text);
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Retry.Command = command;
        Retry.Visibility = command is null ? Visibility.Collapsed : Visibility.Visible;
        if (moveFocus)
        {
            ApplyTemplate();
            if (command is null || !Retry.IsEnabled || !Retry.Focus()) Focus();
        }

        active = true;
        UpdateChildren(host);
        LayoutUpdated -= OnLayoutUpdated;
        LayoutUpdated += OnLayoutUpdated;
    }

    private void OnLayoutUpdated(object? sender, EventArgs args)
    {
        if (Parent is Grid host) UpdateChildren(host);
    }

    private void UpdateChildren(Grid host)
    {
        int nonOverlayCount = 0;
        foreach (UIElement child in host.Children)
            if (child is not StateOverlay) nonOverlayCount++;
        if (blocked.Count != nonOverlayCount || blocked.Keys.Any(child => VisualTreeHelper.GetParent(child) != host))
        {
            foreach (var child in blocked.Keys.Where(child => VisualTreeHelper.GetParent(child) != host).ToArray())
            {
                blocked[child].Controller!.Remove();
                blocked.Remove(child);
            }

            // Compose a temporary value over IsEnabled. A binding or command may
            // change underneath it while loading. Never overwrite the source.
            foreach (UIElement child in host.Children)
            {
                if (child == this || child is StateOverlay || blocked.ContainsKey(child)) continue;
                var animation = new BooleanAnimationUsingKeyFrames
                {
                    KeyFrames = { new DiscreteBooleanKeyFrame(false, KeyTime.FromTimeSpan(TimeSpan.Zero)) }
                };
                var clock = animation.CreateClock();
                blocked.Add(child, clock);
                child.ApplyAnimationClock(IsEnabledProperty, clock, HandoffBehavior.Compose);
                clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
            }
        }
    }

    internal void Dismiss(Grid host, bool restoreFocus)
    {
        active = false;
        LayoutUpdated -= OnLayoutUpdated;
        // Removing an animation is asynchronous. Posting input work before
        // the timing pass can leave the editor disabled when Focus runs.
        var restore = restoreFocus && IsKeyboardFocusWithin && previous is not null && blocked.Count > 0;
        if (restore) blocked.Values.First().RemoveRequested += OnRemoved;
        foreach (var clock in blocked.Values) clock.Controller!.Remove();
        blocked.Clear();
        if (!restore) host.Children.Remove(this);

        void OnRemoved(object? sender, EventArgs args)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsKeyboardFocusWithin && previous!.TryGetTarget(out var editor) &&
                    host.IsAncestorOf(editor) && editor.IsVisible && editor.IsEnabled && editor.Focusable &&
                    Window.GetWindow(host)?.IsActive == true)
                    editor.Focus();
                host.Children.Remove(this);
            }));
        }
    }
}
