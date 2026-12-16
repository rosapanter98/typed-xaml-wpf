using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

public enum Severity { Information, Success, Warning, Error }

[TemplatedControl]
public partial class StatusBadge : Control
{
    [DependencyProperty] public partial string? Text { get; set; }

    [DependencyProperty(Default = Severity.Information)]
    public partial Severity Severity { get; set; }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new FeedbackPeer(this, () => $"{Severity}: {Text}", AutomationControlType.Text);
}

internal sealed class FeedbackPeer(Control owner, Func<string> text, AutomationControlType type)
    : FrameworkElementAutomationPeer(owner)
{
    protected override string GetClassNameCore() => Owner.GetType().Name;
    protected override AutomationControlType GetAutomationControlTypeCore() => type;

    protected override string GetNameCore()
    {
        var explicitName = base.GetNameCore();
        return string.IsNullOrEmpty(explicitName) ? text() : explicitName;
    }
}
