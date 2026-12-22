using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>A themed two-pane resizable split container with horizontal or vertical orientation and collapsible panes.</summary>
[TemplatedControl]
public sealed partial class SplitContainer : Control
{
    [Part] private partial Grid? LayoutGrid { get; }
    [Part] private partial ContentPresenter? Pane1Host { get; }
    [Part] private partial ContentPresenter? Pane2Host { get; }
    [Part] private partial GridSplitter? Splitter { get; }

    [DependencyProperty(Orientation.Horizontal)] public partial Orientation Orientation { get; set; }
    [DependencyProperty] public partial object? Pane1 { get; set; }
    [DependencyProperty] public partial object? Pane2 { get; set; }
    [DependencyProperty] public partial GridLength Pane1Length { get; set; }
    [DependencyProperty(80.0, Validate = nameof(ValidSize))] public partial double MinPane1Length { get; set; }
    [DependencyProperty(80.0, Validate = nameof(ValidSize))] public partial double MinPane2Length { get; set; }
    [DependencyProperty(false)] public partial bool IsPane1Collapsed { get; set; }
    [DependencyProperty(false)] public partial bool IsPane2Collapsed { get; set; }
    [DependencyProperty(5.0, Validate = nameof(ValidSize))] public partial double SplitterThickness { get; set; }

    private static bool ValidSize(double value) => double.IsFinite(value);

    public SplitContainer()
    {
        Focusable = false;
        SetCurrentValue(Pane1LengthProperty, new GridLength(1, GridUnitType.Star));
    }

    private Orientation? activeOrientation;
    private GridLength? savedPane1Length;
    private GridLength? savedPane2Length;

    partial void OnOrientationChanged(Orientation value) => RebuildLayout();
    partial void OnPane1LengthChanged(GridLength value)
    {
        savedPane1Length = null;
        savedPane2Length = null;
        // The grid still holds the previous length, or one the user dragged. The new one replaces it.
        RebuildLayout(keepSizes: false);
    }
    partial void OnMinPane1LengthChanged(double value) => RebuildLayout();
    partial void OnMinPane2LengthChanged(double value) => RebuildLayout();
    partial void OnIsPane1CollapsedChanged(bool value) => RebuildLayout();
    partial void OnIsPane2CollapsedChanged(bool value) => RebuildLayout();
    partial void OnSplitterThicknessChanged(double value) => RebuildLayout();
    partial void OnPartsApplied()
    {
        activeOrientation = null;
        RebuildLayout();
    }

    private void RebuildLayout(bool keepSizes = true)
    {
        if (LayoutGrid is not { } grid || Pane1Host is not { } p1 || Pane2Host is not { } p2 || Splitter is not { } splitter)
            return;

        if (keepSizes && activeOrientation is { } prevOrientation &&
            p1.Visibility == Visibility.Visible &&
            p2.Visibility == Visibility.Visible)
        {
            if (prevOrientation == Orientation.Horizontal && grid.ColumnDefinitions.Count == 3)
            {
                savedPane1Length = grid.ColumnDefinitions[0].Width;
                savedPane2Length = grid.ColumnDefinitions[2].Width;
            }
            else if (prevOrientation == Orientation.Vertical && grid.RowDefinitions.Count == 3)
            {
                savedPane1Length = grid.RowDefinitions[0].Height;
                savedPane2Length = grid.RowDefinitions[2].Height;
            }
        }

        var pane1Visible = !IsPane1Collapsed;
        var pane2Visible = !IsPane2Collapsed;
        var showSplitter = pane1Visible && pane2Visible;

        p1.Visibility = pane1Visible ? Visibility.Visible : Visibility.Collapsed;
        p2.Visibility = pane2Visible ? Visibility.Visible : Visibility.Collapsed;
        splitter.Visibility = showSplitter ? Visibility.Visible : Visibility.Collapsed;

        var defaultLen1 = Pane1Length.Value <= 0 && Pane1Length.GridUnitType == GridUnitType.Pixel
            ? new GridLength(1, GridUnitType.Star)
            : Pane1Length;
        var len1 = savedPane1Length ?? defaultLen1;
        var len2 = savedPane2Length ?? new GridLength(1, GridUnitType.Star);
        var splitSize = Math.Max(1.0, SplitterThickness);

        var pane1Length = pane1Visible ? (pane2Visible ? len1 : new GridLength(1, GridUnitType.Star)) : new GridLength(0);
        var pane2Length = pane2Visible ? (pane1Visible ? len2 : new GridLength(1, GridUnitType.Star)) : new GridLength(0);
        var splitterLength = showSplitter ? new GridLength(splitSize) : new GridLength(0);
        var min1 = pane1Visible ? Math.Max(0, MinPane1Length) : 0;
        var min2 = pane2Visible ? Math.Max(0, MinPane2Length) : 0;

        if (Orientation == Orientation.Horizontal)
        {
            if (activeOrientation != Orientation.Horizontal || grid.ColumnDefinitions.Count != 3)
            {
                grid.RowDefinitions.Clear();
                grid.ColumnDefinitions.Clear();
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition());

                Grid.SetRow(p1, 0); Grid.SetColumn(p1, 0);
                Grid.SetRow(splitter, 0); Grid.SetColumn(splitter, 1);
                Grid.SetRow(p2, 0); Grid.SetColumn(p2, 2);

                splitter.Height = double.NaN;
                splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                splitter.VerticalAlignment = VerticalAlignment.Stretch;
                splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
                splitter.ResizeDirection = GridResizeDirection.Columns;
                activeOrientation = Orientation.Horizontal;
            }

            grid.ColumnDefinitions[0].Width = pane1Length;
            grid.ColumnDefinitions[0].MinWidth = min1;
            grid.ColumnDefinitions[1].Width = splitterLength;
            grid.ColumnDefinitions[2].Width = pane2Length;
            grid.ColumnDefinitions[2].MinWidth = min2;
            splitter.Width = splitSize;
        }
        else
        {
            if (activeOrientation != Orientation.Vertical || grid.RowDefinitions.Count != 3)
            {
                grid.RowDefinitions.Clear();
                grid.ColumnDefinitions.Clear();
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition());

                Grid.SetRow(p1, 0); Grid.SetColumn(p1, 0);
                Grid.SetRow(splitter, 1); Grid.SetColumn(splitter, 0);
                Grid.SetRow(p2, 2); Grid.SetColumn(p2, 0);

                splitter.Width = double.NaN;
                splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                splitter.VerticalAlignment = VerticalAlignment.Stretch;
                splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
                splitter.ResizeDirection = GridResizeDirection.Rows;
                activeOrientation = Orientation.Vertical;
            }

            grid.RowDefinitions[0].Height = pane1Length;
            grid.RowDefinitions[0].MinHeight = min1;
            grid.RowDefinitions[1].Height = splitterLength;
            grid.RowDefinitions[2].Height = pane2Length;
            grid.RowDefinitions[2].MinHeight = min2;
            splitter.Height = splitSize;
        }
    }
}
