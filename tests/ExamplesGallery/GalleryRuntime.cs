using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Gallery;

internal static class GalleryRuntime
{
    [STAThread]
    private static int Main()
    {
        try
        {
            CheckGrids();
            CheckExpressions();
            CheckRows();
            CheckResources();
            CheckVisibility();
            CheckCorrectedBinding();
            Console.WriteLine("Gallery runtime: 6 checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void CheckGrids()
    {
        var stock = (Grid)new Grid_stock().Content;
        var typed = (Grid)new Grid_typed().Content;

        Require(stock.RowDefinitions.Count == 2 && stock.ColumnDefinitions.Count == 2 &&
                stock.RowDefinitions.Select(row => row.Height).SequenceEqual(typed.RowDefinitions.Select(row => row.Height)) &&
                stock.ColumnDefinitions.Select(column => column.Width).SequenceEqual(typed.ColumnDefinitions.Select(column => column.Width)) &&
                Cells(stock).SequenceEqual(Cells(typed)),
            "The compact grid must preserve the stock grid lengths and child placement.");

        static (int Row, int Column, int RowSpan, int ColumnSpan)[] Cells(Grid grid) =>
            grid.Children.Cast<UIElement>().Select(child =>
                (Grid.GetRow(child), Grid.GetColumn(child), Grid.GetRowSpan(child), Grid.GetColumnSpan(child))).ToArray();
    }

    private static void CheckExpressions()
    {
        var stockModel = new StockExpressionModel();
        var typedModel = new TypedExpressionModel();
        var stock = (TextBlock)new Expressions_stock { DataContext = stockModel }.Content;
        var typed = (TextBlock)new Expressions_typed { DataContext = typedModel }.Content;

        Pump();
        Require(stock.Text == "No items" && typed.Text == stock.Text, "Both expressions must show the empty state.");
        stockModel.ItemCount = 2;
        typedModel.ItemCount = 2;
        Pump();
        Require(stock.Text == "Items ready" && typed.Text == stock.Text, "Changing the count must refresh both labels.");
    }

    private static void CheckRows()
    {
        var row = new CheckoutRow { Equipment = "Camera" };
        var model = new CheckoutViewModel();
        model.Rows.Add(row);
        var stock = (DataGrid)new Rows_stock { DataContext = model }.Content;
        var typed = (DataGrid)new Rows_typed { DataContext = model }.Content;

        foreach (var grid in new[] { stock, typed })
        {
            var viewport = new Size(320, 180);
            grid.Measure(viewport);
            grid.Arrange(new Rect(viewport));
            grid.UpdateLayout();
            Pump();
            grid.UpdateLayout();
            Require(ReferenceEquals(grid.ItemsSource, model.Rows) && grid.Columns.Count == 1,
                "Both grids must use the same rows and authored column.");
        }

        var stockCell = stock.Columns[0].GetCellContent(row) as TextBlock;
        var typedCell = typed.Columns[0].GetCellContent(row) as TextBlock;
        Require(stockCell?.Text == "Camera" && typedCell?.Text == stockCell.Text, "Both columns must display the row.");
        row.Equipment = "Spare lens";
        Pump();
        Require(stockCell?.Text == "Spare lens" && typedCell?.Text == stockCell.Text, "An edited row must refresh both cells.");
    }

    private static void CheckResources()
    {
        var stock = (StackPanel)new Resources_stock().Content;
        var typed = (StackPanel)new Resources_typed().Content;

        foreach (var panel in new[] { stock, typed })
        {
            var border = (Border)panel.Children[0];
            Require(border.Background is SolidColorBrush brush && brush.Color == Colors.SteelBlue &&
                    ReferenceEquals(brush, panel.Resources["AccentBrush"]),
                "Both resource expressions must use the declared shared brush.");
        }
    }

    private static void CheckVisibility()
    {
        var model = new CheckoutViewModel();
        var stock = new Visibility_stock { DataContext = model };
        var typed = new Visibility_typed { DataContext = model };
        try
        {
            stock.ApplyTemplate();
            typed.ApplyTemplate();
            var stockBorder = (Border)stock.Content;
            var typedBorder = (Border)typed.Content;
            var localModel = new CheckoutViewModel { ShowDetails = true };
            stockBorder.DataContext = localModel;
            typedBorder.DataContext = localModel;
            Pump();
            Require(stockBorder.Visibility == Visibility.Collapsed && typedBorder.Visibility == stockBorder.Visibility,
                "Both variants must collapse details when the Window flag is off.");
            model.ShowDetails = true;
            localModel.ShowDetails = false;
            Pump();
            Require(stockBorder.Visibility == Visibility.Visible && typedBorder.Visibility == stockBorder.Visibility,
                "Both variants must respond to the Window flag instead of the local model.");
            Require(PresentationSource.FromVisual(stock) is null && PresentationSource.FromVisual(typed) is null,
                "The gallery windows must stay detached.");
        }
        finally
        {
            stock.Close();
            typed.Close();
        }
    }

    private static void CheckCorrectedBinding()
    {
        var view = new View { DataContext = new EditorModel() };
        Pump();
        Require(view.Content is TextBlock { Text: "Checkout" }, "The corrected binding must display the title.");
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
