using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunTypedStateMatches(RoadmapView view)
    {
        var state = new RoadmapMatchState { Message = "original" };
        var initialCount = RoadmapMatchText.Constructions;
        var typed = CreateHost("RoadmapTypedMatchHost", state);
        var stock = CreateHost("RoadmapStockMatchHost", state);
        Compare("ready", state);
        Require(HasBaml("roadmapmatches.baml") && typed.Style.Triggers.Count == 2 &&
                typed.Style.Triggers.Cast<TriggerBase>().All(trigger => trigger.GetType() == typeof(DataTrigger)) &&
                RoadmapMatchText.Constructions == initialCount + 2,
            "Match should create only the selected default through ordinary packaged WPF objects.");

        state.HasError = true;
        Compare("error", state);
        state.IsLoading = true;
        var loading = Compare("loading", state);
        Require(ReferenceEquals(typed.ContentTemplate, typed.FindResource("RoadmapLocalLoadingTemplate")),
            "Match should resolve a checked template key from the same host's resources.");
        var beforeUpdate = RoadmapMatchText.Constructions;
        state.HasError = false;
        state.Message = "updated loading";
        var observed = Compare("loading", state);
        Require(ReferenceEquals(loading.Typed, observed.Typed) && ReferenceEquals(loading.Stock, observed.Stock) &&
                RoadmapMatchText.Constructions == beforeUpdate,
            "A lower-priority change must not recreate the currently displayed template.");

        state.HasError = true;
        state.IsLoading = false;
        Compare("error", state);
        var replacement = new RoadmapMatchState { Message = "replacement" };
        typed.DataContext = replacement;
        stock.DataContext = replacement;
        state.IsLoading = true;
        Compare("ready", replacement);
        replacement.HasError = true;
        Compare("error", replacement);

        var empty = view.NoFallbackMatch;
        var emptyState = new RoadmapMatchState { Message = "without a default" };
        empty.DataContext = emptyState;
        Require(Refresh(empty) is null && empty.ContentTemplate is not null && ReferenceEquals(empty.Content, emptyState),
            "An unmatched control must show an explicit empty template, without formatting its model as text.");
        emptyState.HasError = true;
        Require(Refresh(empty) is { Tag: "error", Text: "without a default" },
            "A class-backed match without a default must still show a later matching case.");
        emptyState.HasError = false;
        Require(Refresh(empty) is null &&
                PresentationSource.FromVisual(typed) is null && !typed.IsKeyboardFocusWithin,
            "The no-match selection must clear again in a detached WPF view.");

        ContentControl CreateHost(string key, RoadmapMatchState model)
        {
            var template = (DataTemplate)view.FindResource(key);
            var presenter = new ContentPresenter { ContentTemplate = template, Content = model };
            presenter.Measure(new Size(200, 100));
            presenter.ApplyTemplate();
            return (ContentControl)VisualTreeHelper.GetChild(presenter, 0);
        }

        (RoadmapMatchText Typed, RoadmapMatchText Stock) Compare(string tag, RoadmapMatchState model)
        {
            var typedBranch = Refresh(typed);
            var stockBranch = Refresh(stock);
            Require(typedBranch is not null && stockBranch is not null &&
                    Equals(typedBranch.Tag, tag) && Equals(stockBranch.Tag, tag) &&
                    typedBranch.Text == model.Message && stockBranch.Text == model.Message &&
                    ReferenceEquals(typed.Content, model) && ReferenceEquals(stock.Content, model),
                $"Match should equal stock WPF for the '{tag}' state and bind the same model. " +
                $"Typed: {typedBranch?.Tag}/{typedBranch?.Text}. Stock: {stockBranch?.Tag}/{stockBranch?.Text}.");
            return (typedBranch!, stockBranch!);
        }

        static RoadmapMatchText? Refresh(ContentControl host)
        {
            Pump();
            host.ApplyTemplate();
            host.Measure(new Size(200, 100));
            host.Arrange(new Rect(0, 0, 200, 100));
            Pump();
            return FindBranch(host);
        }

        static RoadmapMatchText? FindBranch(DependencyObject parent)
        {
            if (parent is RoadmapMatchText leaf) return leaf;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                if (FindBranch(VisualTreeHelper.GetChild(parent, index)) is { } branch) return branch;
            }
            return null;
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

public sealed class RoadmapMatchText : TextBlock
{
    public RoadmapMatchText() => Constructions++;
    public static int Constructions { get; private set; }
}

public sealed class RoadmapMatchState : INotifyPropertyChanged
{
    private bool isLoading;
    private bool hasError;
    private string message = "";

    public bool IsLoading { get => isLoading; set => Set(ref isLoading, value); }
    public bool HasError { get => hasError; set => Set(ref hasError, value); }
    public string Message { get => message; set => Set(ref message, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
