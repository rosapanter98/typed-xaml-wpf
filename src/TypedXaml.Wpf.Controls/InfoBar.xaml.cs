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
    [Part("PART_Dismiss"), PartEvent(nameof(ButtonBase.Click), nameof(OnDismiss))]
    private partial ButtonBase? DismissButton { get; }

    [DependencyProperty] public partial string? Message { get; set; }
    [DependencyProperty] public partial string? ActionText { get; set; }
    [DependencyProperty] public partial ICommand? ActionCommand { get; set; }
    [DependencyProperty] public partial object? ActionParameter { get; set; }

    [DependencyProperty(Default = true, TwoWay = true)]
    public partial bool IsOpen { get; set; }

    public static readonly DependencyProperty SeverityProperty = StatusBadge.SeverityProperty.AddOwner(typeof(InfoBar));
    public Severity Severity { get => (Severity)GetValue(SeverityProperty); set => SetValue(SeverityProperty, value); }

    public void Dismiss() => SetCurrentValue(IsOpenProperty, false);

    partial void OnIsOpenChanged(bool value)
    {
        // Notify listeners while the closing message is still current.
        if (!value) RaiseDismissed();
    }

    private void OnDismiss(object sender, RoutedEventArgs args) => Dismiss();

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new FeedbackPeer(this, () => $"{Severity}: {Message}", AutomationControlType.StatusBar);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if ((args.Property == MessageProperty || args.Property == IsOpenProperty) && IsOpen && IsLoaded &&
            AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
