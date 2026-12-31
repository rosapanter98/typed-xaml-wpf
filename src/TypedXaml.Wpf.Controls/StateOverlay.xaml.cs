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
    private readonly Dictionary<UIElement, AnimationClock> blocked = new(ReferenceEqualityComparer.Instance);
    private WeakReference<UIElement>? previous;
    private bool active;

    public StateOverlay()
    {
        InitializeComponent();
        SetBinding(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = Message });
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

        if (busy && string.IsNullOrWhiteSpace(text)) ControlText.Bind(Message, TextBlock.TextProperty, "LoadingMessage", "Loading…");
        else Message.Text = text ?? "";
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
        // LayoutUpdated is dispatcher-wide. A matching count alone misses replacements,
        // so verify the existing children and allocate only when a child leaves.
        List<UIElement>? detached = null;
        foreach (var child in blocked.Keys)
            if (VisualTreeHelper.GetParent(child) != host)
                (detached ??= []).Add(child);
        if (detached != null)
        {
            foreach (var child in detached)
            {
                blocked[child].Controller!.Remove();
                blocked.Remove(child);
            }
        }

        // The overlay itself is the only other child in the steady state.
        if (host.Children.Count == blocked.Count + 1) return;

        // Compose a temporary value over IsEnabled. A binding or command may
        // change underneath it while loading. Never overwrite the source.
        foreach (UIElement child in host.Children)
        {
            if (child is StateOverlay || blocked.ContainsKey(child)) continue;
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

    // The loading property can already be false while its IsEnabled animation is
    // still applied. Wait only for our outgoing clock, never for a disabled control.
    private static readonly DependencyProperty DismissalProperty = DependencyProperty.RegisterAttached(
        "Dismissal", typeof(Task), typeof(StateOverlay));

    internal static async Task WaitForDismissal(UIElement element)
    {
        for (DependencyObject? node = element; !element.IsEnabled && node != null; node = VisualTreeHelper.GetParent(node))
            if (node is Grid && node.GetValue(DismissalProperty) is Task pending)
                await pending;
    }

    internal void Dismiss(Grid host, bool restoreFocus)
    {
        active = false;
        LayoutUpdated -= OnLayoutUpdated;
        // Removing an animation is asynchronous. Posting input work before
        // the timing pass can leave the editor disabled when Focus runs.
        var restore = restoreFocus && IsKeyboardFocusWithin && previous is not null && blocked.Count > 0;
        if (blocked.Count > 0 && restoreFocus)
        {
            var dismissal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.SetValue(DismissalProperty, dismissal.Task);
            blocked.Values.First().RemoveRequested += (_, _) =>
            {
                if (host.GetValue(DismissalProperty) == dismissal.Task) host.ClearValue(DismissalProperty);
                dismissal.TrySetResult();
                if (restore) RestoreFocus();
            };
        }
        foreach (var clock in blocked.Values) clock.Controller!.Remove();
        blocked.Clear();
        if (!restore) host.Children.Remove(this);

        void RestoreFocus()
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
