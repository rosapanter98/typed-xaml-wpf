using System.Globalization;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>A keyboard-accessible page navigator for paged lists and tables.</summary>
[TemplatedControl]
public sealed partial class Pagination : Control
{
    private bool synchronizing;

    [Part] private partial Button? FirstButton { get; }
    [Part] private partial Button? PreviousButton { get; }
    [Part] private partial Button? NextButton { get; }
    [Part] private partial Button? LastButton { get; }

    [DependencyProperty(1)] public partial int Page { get; set; }
    [DependencyProperty(1)] public partial int TotalPages { get; set; }
    [DependencyProperty("Page 1 of 1")] public partial string PageSummary { get; private set; }
    [DependencyProperty] public partial bool CanGoPrevious { get; private set; }
    [DependencyProperty] public partial bool CanGoNext { get; private set; }

    public event EventHandler<int>? PageChanged;

    public Pagination() => Synchronize(raiseEvent: false);

    partial void OnPageChanged(int value) => Synchronize(raiseEvent: true);
    partial void OnTotalPagesChanged(int value) => Synchronize(raiseEvent: false);

    [OnClick(nameof(FirstButton))]
    private void OnFirstClick() => SetCurrentValue(PageProperty, 1);

    [OnClick(nameof(PreviousButton))]
    private void OnPreviousClick() => SetCurrentValue(PageProperty, Math.Max(1, Page - 1));

    [OnClick(nameof(NextButton))]
    private void OnNextClick() => SetCurrentValue(PageProperty, Math.Min(Math.Max(1, TotalPages), Page + 1));

    [OnClick(nameof(LastButton))]
    private void OnLastClick() => SetCurrentValue(PageProperty, Math.Max(1, TotalPages));

    private void Synchronize(bool raiseEvent)
    {
        if (synchronizing) return;
        synchronizing = true;
        try
        {
            var total = Math.Max(1, TotalPages);
            if (TotalPages != total) TotalPages = total;
            var current = Math.Clamp(Page, 1, total);
            if (Page != current) Page = current;

            CanGoPrevious = current > 1;
            CanGoNext = current < total;
            PageSummary = string.Create(CultureInfo.InvariantCulture, $"Page {current} of {total}");
        }
        finally
        {
            synchronizing = false;
        }

        if (raiseEvent) PageChanged?.Invoke(this, Page);
    }
}
