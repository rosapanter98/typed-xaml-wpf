using System.Globalization;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>Overlays a notification counter or status dot on the top-right corner of its content.</summary>
[TemplatedControl]
public sealed partial class Badge : ContentControl
{
    [DependencyProperty] public partial int Count { get; set; }
    [DependencyProperty(99)] public partial int MaxCount { get; set; }
    [DependencyProperty] public partial string? Text { get; set; }
    [DependencyProperty] public partial bool ShowZero { get; set; }
    [DependencyProperty] public partial bool IsDot { get; set; }
    [DependencyProperty(Severity.Error)] public partial Severity Severity { get; set; }
    [DependencyProperty("")] public partial string DisplayText { get; private set; }
    [DependencyProperty] public partial bool IsBadgeVisible { get; private set; }

    public Badge() => Refresh();

    partial void OnCountChanged(int value) => Refresh();
    partial void OnMaxCountChanged(int value) => Refresh();
    partial void OnTextChanged(string? value) => Refresh();
    partial void OnShowZeroChanged(bool value) => Refresh();
    partial void OnIsDotChanged(bool value) => Refresh();

    private void Refresh()
    {
        if (IsDot)
        {
            DisplayText = string.Empty;
            IsBadgeVisible = true;
            return;
        }
        if (!string.IsNullOrEmpty(Text))
        {
            DisplayText = Text;
            IsBadgeVisible = true;
            return;
        }
        if (Count <= 0 && !ShowZero)
        {
            DisplayText = string.Empty;
            IsBadgeVisible = false;
            return;
        }
        var clamped = Math.Max(0, Count);
        DisplayText = MaxCount > 0 && clamped > MaxCount
            ? MaxCount.ToString(CultureInfo.InvariantCulture) + "+"
            : clamped.ToString(CultureInfo.InvariantCulture);
        IsBadgeVisible = true;
    }
}
