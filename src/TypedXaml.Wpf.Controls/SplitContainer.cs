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

    partial void OnOrientationChanged(Orientation value) => RebuildLayout();
    partial void OnPane1LengthChanged(GridLength value) => RebuildLayout();
    partial void OnMinPane1LengthChanged(double value) => RebuildLayout();
    partial void OnMinPane2LengthChanged(double value) => RebuildLayout();
    partial void OnIsPane1CollapsedChanged(bool value) => RebuildLayout();
    partial void OnIsPane2CollapsedChanged(bool value) => RebuildLayout();
    partial void OnSplitterThicknessChanged(double value) => RebuildLayout();
    partial void OnPartsApplied() => RebuildLayout();

    private void RebuildLayout()
    {
        if (LayoutGrid is not { } grid || Pane1Host is not { } p1 || Pane2Host is not { } p2 || Splitter is not { } splitter)
            return;

        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();

        var pane1Visible = !IsPane1Collapsed;
        var pane2Visible = !IsPane2Collapsed;
        var showSplitter = pane1Visible && pane2Visible;

        p1.Visibility = pane1Visible ? Visibility.Visible : Visibility.Collapsed;
        p2.Visibility = pane2Visible ? Visibility.Visible : Visibility.Collapsed;
        splitter.Visibility = showSplitter ? Visibility.Visible : Visibility.Collapsed;

        var len1 = Pane1Length.Value <= 0 && Pane1Length.GridUnitType == GridUnitType.Pixel
            ? new GridLength(1, GridUnitType.Star)
            : Pane1Length;
        var splitSize = Math.Max(1.0, SplitterThickness);

        if (Orientation == Orientation.Horizontal)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = pane1Visible ? (pane2Visible ? len1 : new GridLength(1, GridUnitType.Star)) : new GridLength(0),
                MinWidth = pane1Visible ? Math.Max(0, MinPane1Length) : 0
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = showSplitter ? new GridLength(splitSize) : new GridLength(0)
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = pane2Visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0),
                MinWidth = pane2Visible ? Math.Max(0, MinPane2Length) : 0
            });

            Grid.SetRow(p1, 0); Grid.SetColumn(p1, 0);
            Grid.SetRow(splitter, 0); Grid.SetColumn(splitter, 1);
            Grid.SetRow(p2, 0); Grid.SetColumn(p2, 2);

            splitter.Width = splitSize;
            splitter.Height = double.NaN;
            splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            splitter.VerticalAlignment = VerticalAlignment.Stretch;
            splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
            splitter.ResizeDirection = GridResizeDirection.Columns;
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = pane1Visible ? (pane2Visible ? len1 : new GridLength(1, GridUnitType.Star)) : new GridLength(0),
                MinHeight = pane1Visible ? Math.Max(0, MinPane1Length) : 0
            });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = showSplitter ? new GridLength(splitSize) : new GridLength(0)
            });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = pane2Visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0),
                MinHeight = pane2Visible ? Math.Max(0, MinPane2Length) : 0
            });

            Grid.SetRow(p1, 0); Grid.SetColumn(p1, 0);
            Grid.SetRow(splitter, 1); Grid.SetColumn(splitter, 0);
            Grid.SetRow(p2, 2); Grid.SetColumn(p2, 0);

            splitter.Height = splitSize;
            splitter.Width = double.NaN;
            splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            splitter.VerticalAlignment = VerticalAlignment.Stretch;
            splitter.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
            splitter.ResizeDirection = GridResizeDirection.Rows;
        }
    }
}
