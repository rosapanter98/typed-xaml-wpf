using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Wxsg.NativePackageSmoke.Models;

namespace Wxsg.NativePackageSmoke
{
internal static partial class Program
{
    private static void RunColumnReadBindings()
    {
        var focusedBefore = Keyboard.FocusedElement;
        var selected = new SelectedView();
        var grid = Find<DataGrid>(selected, "ReactiveColumns");
        var snapshots = Find<DataGrid>(selected, "SnapshotColumns");
        var name = (DataGridTextColumn)grid.Columns[0];
        var count = (DataGridTextColumn)grid.Columns[1];
        var value = (DataGridTextColumn)snapshots.Columns[0];
        var first = new SmokeModel { Name = "first", Count = 2 };
        var second = new SmokeModel { Name = "second", Count = 3 };
        var rows = new ObservableCollection<object> { first, second };
        var plain = new PlainColumnRow { Value = 12.5 };
        var plainRows = new ObservableCollection<object> { plain };
        var observedCells = new List<TextBlock>();
        grid.ItemsSource = rows;
        snapshots.ItemsSource = plainRows;
        try
        {
            LayoutColumns(selected);
            Check(HasBaml("selectedview.baml", "nativeview.baml", "resources.baml")
                    && name.Binding is Binding { Mode: BindingMode.OneWay }
                    && count.Binding is Binding { Mode: BindingMode.OneWay }
                    && value.Binding is Binding { Mode: BindingMode.OneTime }
                    && name.SortMemberPath == "Name" && count.SortMemberPath == "Name"
                    && value.SortMemberPath == "Value" && snapshots.IsReadOnly,
                "BAML-created columns must retain inferred/explicit sort paths, grid/own row contracts and read modes.");

            TextBlock Cell(DataGrid owner, object row, DataGridTextColumn column)
            {
                var cell = column.GetCellContent(row) as TextBlock
                    ?? throw new InvalidOperationException("Native DataGrid cell content was not materialized.");
                if (!observedCells.Contains(cell)) observedCells.Add(cell);
                return cell;
            }
            var firstCell = Cell(grid, first, name);
            var countCell = Cell(grid, first, count);
            var initialNativeCells = firstCell.Text == "first" && countCell.Text == "02";
            first.Name = "notified";
            first.Count = 7;
            Pump();
            Check(initialNativeCells && firstCell.Text == "notified" && countCell.Text == "07"
                    && BindingOperations.IsDataBound(firstCell, TextBlock.TextProperty),
                "Native displayed TextBlocks must execute compiled reads, formatting and INPC notifications.");

            var originalContainer = grid.ItemContainerGenerator.ContainerFromItem(first) as DataGridRow
                ?? throw new InvalidOperationException("Native DataGridRow was not generated.");
            var replacement = new SmokeModel { Name = "replacement", Count = 5 };
            rows[0] = replacement;
            LayoutColumns(selected);
            var replacementCell = Cell(grid, replacement, name);
            first.Name = "retired";
            first.Count = 99;
            Pump();
            Check(ReferenceEquals(originalContainer, grid.ItemContainerGenerator.ContainerFromItem(replacement))
                    && ReferenceEquals(firstCell, replacementCell)
                    && replacementCell.Text == "replacement" && Cell(grid, replacement, count).Text == "05",
                "Replacing a row must recycle its native cell, rebind the new item and ignore retired notifications.");

            var sortA = new SmokeModel { Name = "zeta", Count = 1 };
            var sortB = new SmokeModel { Name = "alpha", Count = 9 };
            var sortView = new ListCollectionView(new List<SmokeModel> { sortA, sortB });
            grid.ItemsSource = sortView;
            // Native DataGrid resets the view sorting when ItemsSource changes.
            sortView.SortDescriptions.Add(new SortDescription(count.SortMemberPath, ListSortDirection.Ascending));
            LayoutColumns(selected);
            Check(ReferenceEquals(sortView.GetItemAt(0), sortB)
                    && Cell(grid, sortB, name).Text == "alpha" && Cell(grid, sortB, count).Text == "09"
                    && name.SortMemberPath == "Name" && count.SortMemberPath == "Name",
                "ListCollectionView must sort on the literal CLR member retained by the column, including explicit overrides. "
                    + $"Sorts=[{string.Join(",", sortView.SortDescriptions.Select(sort => sort.PropertyName))}]; "
                    + $"order=[{string.Join(",", sortView.Cast<SmokeModel>().Select(row => row.Name))}]; "
                    + $"paths={name.SortMemberPath}/{count.SortMemberPath}; "
                    + $"cells={Cell(grid, sortB, name).Text}/{Cell(grid, sortB, count).Text}.");

            var implicitClipboard = name.OnCopyingCellClipboardContent(sortB);
            name.ClipboardContentBinding = new Binding(nameof(SmokeModel.Count));
            var explicitClipboard = name.OnCopyingCellClipboardContent(sortB);
            Check(Equals(implicitClipboard, "alpha") && Equals(explicitClipboard, 9)
                    && !ReferenceEquals(name.ClipboardContentBinding, name.Binding),
                "Native clipboard-content extraction must fall back to Binding and respect an explicit binding without accessing the OS clipboard.");

            var snapshotCell = Cell(snapshots, plain, value);
            var initialSnapshot = snapshotCell.Text == "12.5";
            plain.Value = 99.5;
            Pump();
            var unchangedSnapshot = snapshotCell.Text == "12.5";
            var newPlain = new PlainColumnRow { Value = 27.5 };
            plainRows[0] = newPlain;
            LayoutColumns(selected);
            Check(initialSnapshot && unchangedSnapshot && Cell(snapshots, newPlain, value).Text == "27.5"
                    && snapshots.IsReadOnly && value.IsReadOnly,
                "An explicitly read-only OneTime POCO column must retain its snapshot and read a replacement row.");

            var nullPlain = new PlainColumnRow { Value = null };
            plainRows[0] = nullPlain;
            LayoutColumns(selected);
            var nullText = Cell(snapshots, nullPlain, value).Text;
            var wrong = new WrongRoot();
            plainRows[0] = wrong;
            LayoutColumns(selected);
            Check(nullText == "(null)" && Cell(snapshots, wrong, value).Text == "missing",
                "Native TargetNullValue and FallbackValue must distinguish a nullable leaf from an incompatible row root.");

            var readCell = Cell(grid, sortB, count);
            var expression = BindingOperations.GetBindingExpression(readCell, TextBlock.TextProperty)
                ?? throw new InvalidOperationException("The native displayed cell lost its BindingExpression.");
            readCell.SetCurrentValue(TextBlock.TextProperty, "write-attempt");
            expression.UpdateSource();
            Pump();
            Check(sortB.Count == 9 && count.IsReadOnly && name.IsReadOnly
                    && Keyboard.FocusedElement == focusedBefore && Application.Current is null
                    && new FrameworkElement[] { selected, grid, snapshots }.Concat(observedCells)
                        .All(element => PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin)
                    && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
                "Column reads must not write the row or create a Window/Application, presentation source, focus or runtime compiler dependency.");
        }
        finally
        {
            foreach (var cell in observedCells) BindingOperations.ClearAllBindings(cell);
            grid.ItemsSource = null;
            snapshots.ItemsSource = null;
            grid.Columns.Clear();
            snapshots.Columns.Clear();
            selected.Content = null;
            Pump();
        }
    }

    private static void LayoutColumns(FrameworkElement root)
    {
        root.ApplyTemplate();
        root.Measure(new Size(480, 360));
        root.Arrange(new Rect(0, 0, 480, 360));
        root.UpdateLayout();
        Pump();
        root.UpdateLayout();
    }
}
}

namespace Wxsg.NativePackageSmoke.Models
{
    // OneTime intentionally admits a POCO; mutating Value must not refresh an existing cell.
    public sealed class PlainColumnRow
    {
        public double? Value { get; set; }
    }
}
