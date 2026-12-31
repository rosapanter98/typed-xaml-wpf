using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>A keyboard-accessible page navigator for paged lists and tables.</summary>
[TemplatedControl]
public sealed partial class Pagination : Control
{
    private bool synchronizing;
    private bool publishing;
    private bool settling;

    [Part] private partial Button? FirstButton { get; }
    [Part] private partial Button? PreviousButton { get; }
    [Part] private partial Button? NextButton { get; }
    [Part] private partial Button? LastButton { get; }

    [DependencyProperty(1, TwoWay = true, Coerce = nameof(CoercePage))] public partial int Page { get; set; }
    [DependencyProperty(1)] public partial int TotalPages { get; set; }
    [DependencyProperty(0)] public partial int TotalItems { get; set; }
    [DependencyProperty(25)] public partial int PageSize { get; set; }
    [DependencyProperty("Page 1 of 1")] public partial string PageSummary { get; private set; }
    [DependencyProperty] public partial bool CanGoPrevious { get; private set; }
    [DependencyProperty] public partial bool CanGoNext { get; private set; }

    public event EventHandler<int>? PageChanged;

    // Coercion keeps the requested page, so Page can be set or bound before TotalPages.
    private int CoercePage(int value) => settling ? value : Math.Clamp(value, 1, Math.Max(1, TotalPages));

    public Pagination() => Synchronize(raiseEvent: false);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == LanguageProperty || e.Property == ControlText.SourceProperty)
            UpdateSummary(Page, TotalPages);
    }

    private void UpdateSummary(int current, int total) =>
        PageSummary = ControlText.Get(this, "PageSummary", "Page {0} of {1}", current, total);

    partial void OnPageChanged(int value) => Synchronize(raiseEvent: true);
    partial void OnTotalPagesChanged(int value) => Synchronize(raiseEvent: false);
    partial void OnTotalItemsChanged(int value) => Synchronize(raiseEvent: false, fromTotalItems: true);
    partial void OnPageSizeChanged(int value) => Synchronize(raiseEvent: false);

    [OnClick(nameof(FirstButton))]
    private void OnFirstClick() => this.SetEntered(PageProperty, 1);

    [OnClick(nameof(PreviousButton))]
    private void OnPreviousClick() => this.SetEntered(PageProperty, Math.Max(1, Page - 1));

    [OnClick(nameof(NextButton))]
    private void OnNextClick() => this.SetEntered(PageProperty, Math.Min(Math.Max(1, TotalPages), Page + 1));

    [OnClick(nameof(LastButton))]
    private void OnLastClick() => this.SetEntered(PageProperty, Math.Max(1, TotalPages));

    // Coercion does not update a bound source. After the page count shrinks, tell the source which page is
    // shown, but only once a batch of bindings has settled. Replacing a model can lower the count first.
    private void PublishPage()
    {
        if (publishing) return;
        publishing = true;
        Dispatcher.InvokeAsync(() =>
        {
            publishing = false;
            var shown = Page;
            if (synchronizing) return;
            synchronizing = settling = true;
            try
            {
                // A binding only writes when the effective value changes. Lift the coercion, then settle on the shown page.
                CoerceValue(PageProperty);
                settling = false;
                if (Page != shown) this.SetEntered(PageProperty, shown);
            }
            finally { synchronizing = settling = false; }
        }, DispatcherPriority.Loaded);
    }

    private void Synchronize(bool raiseEvent, bool fromTotalItems = false)
    {
        if (synchronizing) return;
        synchronizing = true;
        var pageClamped = false;
        try
        {
            var size = Math.Max(1, PageSize);
            if (PageSize != size) SetCurrentValue(PageSizeProperty, size);
            var total = TotalItems > 0
                ? Math.Max(1, (int)Math.Ceiling(TotalItems / (double)size))
                : fromTotalItems ? 1 : Math.Max(1, TotalPages);
            if (TotalPages != total) SetCurrentValue(TotalPagesProperty, total);
            var previous = Page;
            CoerceValue(PageProperty);
            var current = Page;
            pageClamped = current != previous;
            if (current < previous) PublishPage();

            CanGoPrevious = current > 1;
            CanGoNext = current < total;
            UpdateSummary(current, total);
        }
        finally
        {
            synchronizing = false;
        }

        if (raiseEvent || pageClamped) PageChanged?.Invoke(this, Page);
    }
}
