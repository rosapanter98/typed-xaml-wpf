using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

internal static class RecycleLifetimeProbe
{
    private const int RowCount = 200;
    private static readonly Size Viewport = new(400, 180);

    internal static void Run()
    {
        Verify(new StockRecyclingView(), typed: false);
        Verify(new TypedRecyclingView(), typed: true);
        Verify(new StockRecyclingGrid(), typed: false);
        Verify(new TypedRecyclingGrid(), typed: true);
    }

    private static void Verify(ItemsControl view, bool typed)
    {
        var implementation = typed ? "Typed XAML" : "Stock WPF";
        var control = view is DataGrid ? "DataGrid" : "ListView";
        var mode = $"{implementation} {control}";
        var focusBefore = Keyboard.FocusedElement;
        var rows = new ObservableCollection<RecyclingRow>(
            Enumerable.Range(0, RowCount).Select(index => new RecyclingRow($"Row {index}")));
        view.DataContext = new RecyclingModel(rows);

        var (retiredRow, retiredEntries) = ExerciseRecycling(view, rows, typed, mode);
        RequireCollected(view.Dispatcher, mode, retiredRow, retiredEntries);

        if (PresentationSource.FromVisual(view) is not null || view.IsKeyboardFocusWithin ||
            !ReferenceEquals(focusBefore, Keyboard.FocusedElement) || view.Items.Count != RowCount - 1)
            throw new InvalidOperationException($"{mode}: the live recycling fixture must stay detached and leave focus alone.");

        // Keep the target and collection alive through the weak-reference check.
        GC.KeepAlive(view);
        GC.KeepAlive(rows);
        Console.WriteLine($"{mode}: virtualized container recycled and retired row collected.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Row, WeakReference Entries) ExerciseRecycling(
        ItemsControl view, ObservableCollection<RecyclingRow> rows, bool typed, string mode)
    {
        Arrange(view);
        var panel = view is DataGrid
            ? Descendants(view).OfType<DataGridRowsPresenter>().Single()
            : Descendants(view).OfType<VirtualizingStackPanel>().Single();
        if (panel.ExtentHeight != RowCount || panel.ViewportHeight <= 0 || panel.ViewportHeight >= RowCount ||
            VirtualizingPanel.GetVirtualizationMode(view) != VirtualizationMode.Recycling)
            throw new InvalidOperationException($"{mode}: expected a virtualized, item-scrolling recycling panel.");

        var retired = rows[0];
        var original = view.ItemContainerGenerator.ContainerFromItem(retired) as FrameworkElement
            ?? throw new InvalidOperationException($"{mode}: the initial row container was not generated.");
        var originalLabels = FindLabels(view, original);
        if (!BindingsDisplay(originalLabels, retired, typed, mode) || retired.PropertyChangedSubscribers == 0)
            throw new InvalidOperationException($"{mode}: the initial template did not observe the original row.");

        var templateLabel = originalLabels[^1];
        var countBinding = BindingOperations.GetBindingExpressionBase(templateLabel, FrameworkElement.TagProperty);
        if (countBinding is null || templateLabel.Tag is not 0 || CountSubscribers(retired.Entries, typed) == 0)
            throw new InvalidOperationException($"{mode}: the initial template did not observe its row's collection.");

        var originalBindings = originalLabels.Select(label => label.GetBindingExpression(TextBlock.TextProperty)
            ?? throw new InvalidOperationException($"{mode}: the initial template label had no active binding.")).ToArray();

        var current = RecycleContainer(view, panel, original, retired, mode);
        var labels = FindLabels(view, original);
        if (!originalLabels.SequenceEqual(labels, ReferenceEqualityComparer.Instance) ||
            !originalBindings.SequenceEqual(labels.Select(label => label.GetBindingExpression(TextBlock.TextProperty)),
                ReferenceEqualityComparer.Instance) ||
            !ReferenceEquals(countBinding, BindingOperations.GetBindingExpressionBase(templateLabel, FrameworkElement.TagProperty)))
            throw new InvalidOperationException($"{mode}: recycling did not reuse the bound cells or their binding expressions.");
        if (!BindingsDisplay(labels, current, typed, mode))
            throw new InvalidOperationException($"{mode}: the recycled template did not bind to the current row.");

        retired.Caption = "Retired update";
        retired.Entries.Add("Retired entry");
        Arrange(view);
        if (templateLabel.Tag is not 0 || retired.Entries.PropertySubscribers != 0 ||
            retired.Entries.CollectionSubscribers != 0 ||
            CountSubscribers(current.Entries, typed) == 0)
            throw new InvalidOperationException($"{mode}: the recycled template did not detach from the old collection and observe the new one.");
        if (labels.Any(label => label.Text != current.Caption) || retired.PropertyChangedSubscribers != 0)
            throw new InvalidOperationException($"{mode}: the recycled template retained the original row's subscription.");

        current.Caption = "Current update";
        if (typed)
            current.Entries.AddWithCollectionNotification("Current entry");
        else
            current.Entries.Add("Current entry");
        Arrange(view);
        if (labels.Any(label => label.Text != current.Caption) || templateLabel.Tag is not 1)
            throw new InvalidOperationException($"{mode}: the recycled template did not observe its current row and collection.");

        rows.RemoveAt(0);
        Arrange(view);
        if (view.ItemContainerGenerator.ContainerFromItem(retired) is not null)
            throw new InvalidOperationException($"{mode}: the removed row still owns a container.");
        return (new WeakReference(retired), new WeakReference(retired.Entries));
    }

    private static int CountSubscribers(LifetimeEntries entries, bool typed) =>
        typed ? entries.CollectionSubscribers : entries.PropertySubscribers;

    private static RecyclingRow RecycleContainer(ItemsControl view, IScrollInfo panel, FrameworkElement original,
        RecyclingRow retired, string mode)
    {
        // Move through disjoint viewports. A recycled container may enter the pool
        // on one layout pass and be assigned to a different row on the next.
        for (int position = 32; position < RowCount; position += 32)
        {
            panel.SetVerticalOffset(Math.Min(position, panel.ExtentHeight - panel.ViewportHeight));
            Arrange(view);
            if (view.ItemContainerGenerator.ContainerFromItem(retired) is null &&
                view.ItemContainerGenerator.ItemFromContainer(original) is RecyclingRow current &&
                !ReferenceEquals(retired, current) &&
                ReferenceEquals(original, view.ItemContainerGenerator.ContainerFromItem(current)))
                return current;
        }

        throw new InvalidOperationException($"{mode}: the original row was not retired and its container reused by virtualization.");
    }

    private static void AssertBinding(TextBlock label, bool typed, string mode)
    {
        var path = BindingOperations.GetBinding(label, TextBlock.TextProperty)?.Path;
        if (path is null || path.Path != (typed ? "(0)" : nameof(RecyclingRow.Caption)) ||
            path.PathParameters.Count != (typed ? 1 : 0) ||
            (typed && path.PathParameters[0] is not PropertyDescriptor { Name: nameof(RecyclingRow.Caption) }))
            throw new InvalidOperationException($"{mode}: the cell did not use its expected binding path.");
    }

    private static TextBlock[] FindLabels(ItemsControl view, FrameworkElement container)
    {
        var templateLabel = Descendants(container).OfType<TextBlock>().Single(label => label.Name == "RowLabel");
        if (view is not DataGrid grid)
            return [templateLabel];

        var boundColumnLabel = grid.Columns[0].GetCellContent((DataGridRow)container) as TextBlock
            ?? throw new InvalidOperationException("The DataGrid text column did not realize its cell.");
        return [boundColumnLabel, templateLabel];
    }

    private static bool BindingsDisplay(TextBlock[] labels, RecyclingRow row, bool typed, string mode)
    {
        foreach (var label in labels)
            AssertBinding(label, typed, mode);
        return labels.All(label => label.Text == row.Caption);
    }

    private static void Arrange(ItemsControl view)
    {
        view.Measure(Viewport);
        view.Arrange(new Rect(Viewport));
        view.UpdateLayout();
        view.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
        view.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private static void RequireCollected(Dispatcher dispatcher, string mode, params WeakReference[] retired)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (retired.All(reference => !reference.IsAlive))
                return;
        }
        throw new InvalidOperationException($"{mode}: the live control retained the retired row or its collection.");
    }
}

public sealed record RecyclingModel(ObservableCollection<RecyclingRow> Rows);

public sealed class RecyclingRow(string caption) : INotifyPropertyChanged
{
    private string captionValue = caption;
    private PropertyChangedEventHandler? propertyChanged;

    public string Caption
    {
        get => captionValue;
        set
        {
            captionValue = value;
            propertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caption)));
        }
    }

    public LifetimeEntries Entries { get; } = new();

    internal int PropertyChangedSubscribers => propertyChanged?.GetInvocationList().Length ?? 0;

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => propertyChanged += value;
        remove => propertyChanged -= value;
    }
}

public partial class StockRecyclingView : ListView
{
    public StockRecyclingView() => InitializeComponent();
}

public partial class TypedRecyclingView : ListView
{
    public TypedRecyclingView() => InitializeComponent();
}

public partial class StockRecyclingGrid : DataGrid
{
    public StockRecyclingGrid() => InitializeComponent();
}

public partial class TypedRecyclingGrid : DataGrid
{
    public TypedRecyclingGrid() => InitializeComponent();
}
