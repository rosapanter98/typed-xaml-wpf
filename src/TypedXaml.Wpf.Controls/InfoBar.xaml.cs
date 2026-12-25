using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
[RoutedEvent("Dismissed")]
public partial class InfoBar : Control
{
    [Part("PART_Dismiss")]
    private partial ButtonBase? DismissButton { get; }

    [DependencyProperty] public partial string? Message { get; set; }
    [DependencyProperty] public partial string? ActionText { get; set; }
    [DependencyProperty] public partial ICommand? ActionCommand { get; set; }
    [DependencyProperty] public partial object? ActionParameter { get; set; }

    [DependencyProperty(true, TwoWay = true)]
    public partial bool IsOpen { get; set; }

    public static readonly DependencyProperty SeverityProperty = StatusBadge.SeverityProperty.AddOwner(typeof(InfoBar));
    public Severity Severity { get => (Severity)GetValue(SeverityProperty); set => SetValue(SeverityProperty, value); }

    private bool initializing;

    public override void BeginInit()
    {
        initializing = true;
        base.BeginInit();
    }

    public override void EndInit()
    {
        try { base.EndInit(); }
        finally { initializing = false; }
    }

    public void Dismiss()
    {
        dismissing = true;
        try { SetCurrentValue(IsOpenProperty, false); }
        finally { dismissing = false; }
    }

    private bool dismissing;

    partial void OnIsOpenChanged(bool value)
    {
        // Notify listeners while the closing message is still current. A value that arrives
        // from XAML or a binding before the bar is shown dismisses nothing.
        if (!value && !initializing && (IsLoaded || dismissing)) RaiseDismissed();
    }

    [OnClick(nameof(DismissButton))]
    private void OnDismiss() => Dismiss();

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new FeedbackPeer(this, () => $"{Severity}: {Message}", AutomationControlType.StatusBar);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if ((args.Property == MessageProperty || args.Property == SeverityProperty || args.Property == IsOpenProperty) &&
            IsOpen && IsLoaded && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
