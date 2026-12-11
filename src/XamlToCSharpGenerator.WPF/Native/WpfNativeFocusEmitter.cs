using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeFocusEmitter
{
    internal static string Emit(string classNamespace, string attachedOwner)
    {
        var escapedNamespace = string.Join(".", classNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        var source = $$"""
            public static class {{attachedOwner}}
            {
                public static readonly global::System.Windows.DependencyProperty WhenProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("When", typeof(bool), typeof({{attachedOwner}}),
                        new global::System.Windows.PropertyMetadata(false, OnWhenChanged));

                private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                    global::System.Windows.FrameworkElement, PendingFocus> Requests = new();

                public static bool GetWhen(global::System.Windows.FrameworkElement element) => (bool)element.GetValue(WhenProperty);

                public static void SetWhen(global::System.Windows.FrameworkElement element, bool value) => element.SetValue(WhenProperty, value);

                private static void OnWhenChanged(global::System.Windows.DependencyObject owner,
                    global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    if (!(owner is global::System.Windows.FrameworkElement element))
                        return;

                    if (!(bool)args.NewValue)
                    {
                        if (Requests.TryGetValue(element, out var pending))
                            pending.Stop(element);
                        return;
                    }

                    if (global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(element))
                        return;

                    var request = new PendingFocus(element);
                    Requests.Add(element, request);
                    request.Start(element);
                }

                private sealed class PendingFocus
                {
                    private readonly global::System.WeakReference<global::System.Windows.FrameworkElement> target;
                    private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                    private global::System.WeakReference<global::System.Windows.Window> window;
                    private global::System.Windows.Threading.DispatcherOperation operation;
                    private bool stopped;

                    internal PendingFocus(global::System.Windows.FrameworkElement element)
                    {
                        target = new global::System.WeakReference<global::System.Windows.FrameworkElement>(element);
                        dispatcher = element.Dispatcher;
                    }

                    internal void Start(global::System.Windows.FrameworkElement element)
                    {
                        element.Loaded += OnLoaded;
                        element.Unloaded += OnUnloaded;
                        element.IsVisibleChanged += OnTargetChanged;
                        element.IsEnabledChanged += OnTargetChanged;
                        element.FocusableChanged += OnTargetChanged;
                        global::System.Windows.PresentationSource.AddSourceChangedHandler(element, OnSourceChanged);
                        QueueEvaluation();
                    }

                    internal void Stop(global::System.Windows.FrameworkElement element)
                    {
                        stopped = true;
                        operation?.Abort();
                        operation = null;
                        TrackWindow(null);

                        if (element == null)
                            return;

                        Requests.Remove(element);
                        element.Loaded -= OnLoaded;
                        element.Unloaded -= OnUnloaded;
                        element.IsVisibleChanged -= OnTargetChanged;
                        element.IsEnabledChanged -= OnTargetChanged;
                        element.FocusableChanged -= OnTargetChanged;
                        global::System.Windows.PresentationSource.RemoveSourceChangedHandler(element, OnSourceChanged);
                    }

                    private void QueueEvaluation()
                    {
                        if (stopped || operation != null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                            return;

                        operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Input,
                            new global::System.Action(Evaluate));
                    }

                    private void Evaluate()
                    {
                        operation = null;
                        if (stopped)
                            return;

                        if (!target.TryGetTarget(out var element) || !GetWhen(element) ||
                            global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(element))
                        {
                            Stop(element);
                            return;
                        }

                        var source = element.IsLoaded ? global::System.Windows.PresentationSource.FromVisual(element) : null;
                        var owner = source == null ? null : global::System.Windows.Window.GetWindow(element);
                        if (owner == null || !global::System.Object.ReferenceEquals(
                                source, global::System.Windows.PresentationSource.FromVisual(owner)))
                        {
                            TrackWindow(null);
                            return;
                        }

                        TrackWindow(owner);
                        if (!owner.IsActive || !element.IsVisible || !element.IsEnabled || !element.Focusable)
                            return;

                        // A refused WPF focus request still consumes this rising edge.
                        Stop(element);
                        global::System.Windows.Input.Keyboard.Focus(element);
                    }

                    private void TrackWindow(global::System.Windows.Window owner)
                    {
                        if (window != null && window.TryGetTarget(out var previous))
                        {
                            if (global::System.Object.ReferenceEquals(owner, previous))
                                return;

                            global::System.Windows.WeakEventManager<global::System.Windows.Window, global::System.EventArgs>
                                .RemoveHandler(previous, nameof(global::System.Windows.Window.Activated), OnWindowActivated);
                        }

                        window = owner == null ? null : new global::System.WeakReference<global::System.Windows.Window>(owner);
                        if (owner != null)
                            global::System.Windows.WeakEventManager<global::System.Windows.Window, global::System.EventArgs>
                                .AddHandler(owner, nameof(global::System.Windows.Window.Activated), OnWindowActivated);
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args) => QueueEvaluation();

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        TrackWindow(null);
                        QueueEvaluation();
                    }

                    private void OnTargetChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs args) =>
                        QueueEvaluation();

                    private void OnSourceChanged(object sender, global::System.Windows.SourceChangedEventArgs args) => QueueEvaluation();

                    private void OnWindowActivated(object sender, global::System.EventArgs args) => QueueEvaluation();
                }
            }
            """;

        return string.IsNullOrEmpty(classNamespace)
            ? "#nullable disable\n" + source + "\n"
            : "#nullable disable\nnamespace " + escapedNamespace + "\n{\n" + source + "\n}\n";
    }
}
