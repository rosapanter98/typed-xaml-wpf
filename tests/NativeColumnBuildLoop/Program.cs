using System.IO;
using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Wxsg.NativeColumnBuildLoop;

internal static class Program
{
    private static int groups, loaded;
    private static readonly List<TextBlock> cells = [];

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 4 || args[0] != "--mode" || args[1] is not ("typed" or "native")
            || args[2] != "--sort" || args[3] is not ("Name" or "Count"))
        { Console.Error.WriteLine("Expected --mode typed|native --sort Name|Count."); return 2; }
        try
        {
            Run(args[1] == "typed", args[3]);
            Console.WriteLine("Native column loop runtime: 6 groups passed.");
            return 0;
        }
        catch (Exception error)
        { Console.Error.WriteLine($"Native column loop runtime failed after {groups} groups: {error}"); return 1; }
        finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    }

    private static void Run(bool typed, string expectedSort)
    {
        var focus = Keyboard.FocusedElement; var mouse = Mouse.Captured; var foreground = GetForegroundWindow();
        Need(Application.Current is null, "No Application is allowed.");
        var view = new ColumnView();
        var grid = (DataGrid)view.FindName("ReadGrid");
        view.Loaded += (_, _) => loaded++; grid.Loaded += (_, _) => loaded++;
        var name = (DataGridTextColumn)grid.Columns[0]; var count = (DataGridTextColumn)grid.Columns[1];
        var first = new ObservableRow { Name = "zeta", Count = 2 };
        var second = new ObservableRow { Name = "alpha", Count = 9 };
        var rows = new ObservableCollection<object> { first, second }; grid.ItemsSource = rows;
        try
        {
            Layout(view);
            Check(HasColumnBaml() && grid.Columns.Count == 2 && grid.IsReadOnly && name.IsReadOnly && count.IsReadOnly
                && name.SortMemberPath == "Name" && count.SortMemberPath == expectedSort
                && BindingContract(name, typed, "Name") && BindingContract(count, typed, "Count")
                && Equals(((Binding)name.Binding).FallbackValue, "missing")
                && ((Binding)count.Binding).StringFormat == "{0:D2}",
                "BAML column routes, OneWay modes, read-only policy, literal sorts and options must match the phase.");

            var originalName = Cell(name, first); var originalCount = Cell(count, first);
            Need(originalName.Text == "zeta" && originalCount.Text == "02", "Initial native cells or format differ.");
            first.Name = "notified"; first.Count = 7; Pump();
            Check(originalName.Text == "notified" && originalCount.Text == "07"
                && BindingOperations.IsDataBound(originalName, TextBlock.TextProperty), "Actual cells must observe INPC and formatting.");

            var originalRow = grid.ItemContainerGenerator.ContainerFromItem(first);
            Need(originalRow is DataGridRow, "Original DataGridRow is missing.");
            var replacement = new ObservableRow { Name = "replacement", Count = 5 };
            rows[0] = replacement; Layout(view);
            var recycledName = Cell(name, replacement); var recycledCount = Cell(count, replacement);
            first.Name = "retired"; first.Count = 99; Pump();
            Check(ReferenceEquals(originalRow, grid.ItemContainerGenerator.ContainerFromItem(replacement))
                && ReferenceEquals(originalName, recycledName) && ReferenceEquals(originalCount, recycledCount)
                && recycledName.Text == "replacement" && recycledCount.Text == "05",
                "Replacing the item must physically recycle its row/cells and isolate retired notifications.");

            var sorted = new ListCollectionView(new List<ObservableRow> { replacement, second }); grid.ItemsSource = sorted;
            // WPF clears view sorting on ItemsSource replacement, so attach first and then sort.
            sorted.SortDescriptions.Add(new SortDescription(count.SortMemberPath, ListSortDirection.Ascending)); Layout(view);
            var expected = expectedSort == "Name" ? second : replacement;
            Check(ReferenceEquals(expected, sorted.GetItemAt(0)) && Cell(name, expected).Text == expected.Name
                && Cell(count, expected).Text == expected.Count.ToString("D2"),
                $"Sort={expectedSort}; actual order=[{string.Join(",", sorted.Cast<ObservableRow>().Select(row => row.Name))}].");

            grid.ItemsSource = rows; Layout(view);
            Need(ReferenceEquals(name.ClipboardContentBinding, name.Binding)
                && Equals(name.OnCopyingCellClipboardContent(replacement), "replacement"), "Native clipboard-content fallback differs.");
            replacement.Name = null; Pump(); Need(Cell(name, replacement).Text == "", "A null leaf must retain WPF's empty text.");
            var unrelated = new object(); rows[0] = unrelated; Layout(view);
            Need(Cell(name, unrelated).Text == "missing", "An incompatible row must use the native fallback value.");
            replacement.Name = "restored"; rows[0] = replacement; Layout(view);
            var readCell = Cell(count, replacement); var expression = BindingOperations.GetBindingExpression(readCell, TextBlock.TextProperty)!;
            var writes = replacement.CountWrites; readCell.SetCurrentValue(TextBlock.TextProperty, "99"); expression.UpdateSource(); Pump();
            Check(replacement.Count == 5 && replacement.CountWrites == writes
                && Cell(name, replacement).Text == "restored" && name.IsReadOnly && count.IsReadOnly,
                "Fallback/recovery and displayed reads must not write the source or use the OS clipboard.");
        }
        finally
        {
            foreach (var cell in cells) BindingOperations.ClearAllBindings(cell);
            grid.ItemsSource = null; grid.Columns.Clear(); view.Content = null; Pump();
        }
        Check(Application.Current is null && loaded == 0 && ReferenceEquals(focus, Keyboard.FocusedElement)
            && ReferenceEquals(mouse, Mouse.Captured) && foreground == GetForegroundWindow()
            && !PresentationSource.CurrentSources.OfType<HwndSource>().Any()
            && new FrameworkElement[] { view, grid }.Concat(cells).All(element => !element.IsLoaded
                && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null && PresentationSource.FromVisual(element) is null)
            && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? ""))
            && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll", SearchOption.AllDirectories).Any(file => IsCompiler(Path.GetFileNameWithoutExtension(file))),
            "Cleanup must remain detached without Application/Window/HWND, Loaded/input changes or runtime compiler dependencies.");
        Need(groups == 6, "Exactly six groups must run.");
    }

    private static bool BindingContract(DataGridTextColumn column, bool typed, string member)
    {
        if (column.Binding is not Binding { Mode: BindingMode.OneWay } binding) return false;
        if (!typed) return binding.Path.Path == member && binding.Path.PathParameters.Count == 0;
        return binding.Path.Path == "(0)" && binding.Path.PathParameters.Count == 1
            && binding.Path.PathParameters[0] is PropertyDescriptor descriptor && descriptor.Name == member
            && descriptor.ComponentType == typeof(ObservableRow) && descriptor.IsReadOnly;
    }
    private static TextBlock Cell(DataGridTextColumn column, object row)
    {
        var text = column.GetCellContent(row) as TextBlock ?? throw new InvalidOperationException("A native displayed cell is missing.");
        if (!cells.Contains(text)) cells.Add(text); return text;
    }
    private static bool HasColumnBaml()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NativeColumnBuildLoop.g.resources");
        if (stream is null) return false; using var reader = new ResourceReader(stream);
        return reader.Cast<DictionaryEntry>().Any(item => Equals(item.Key, "columnview.baml") && item.Value is Stream baml && baml.Length > 0);
    }
    private static void Layout(FrameworkElement root)
    { root.ApplyTemplate(); root.Measure(new Size(480, 180)); root.Arrange(new Rect(0, 0, 480, 180)); root.UpdateLayout(); Pump(); root.UpdateLayout(); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static bool IsCompiler(string name) => name.StartsWith("XamlToCSharpGenerator", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal);
    private static void Check(bool condition, string message) { Need(condition, message); groups++; }
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
