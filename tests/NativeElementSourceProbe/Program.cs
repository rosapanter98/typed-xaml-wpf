using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NativeElementSourceProbe;

internal static class Program
{
    private static readonly List<object> Checks = [], States = [];
    private static readonly List<Pair> Pairs = [];
    private static int failures, loaded;
    private static object? focus;
    private static nint foreground;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
            throw new ArgumentException("Pass an absolute path for a fresh result JSON file.");
        string output = Path.GetFullPath(args[0]);
        if (!Path.GetExtension(output).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The result file must have a .json extension.");
        string bindingErrors = Path.ChangeExtension(output, ".binding-errors.log");
        if (Path.Exists(output) || Path.Exists(bindingErrors))
            throw new ArgumentException("The result and its binding error log must not already exist.");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        focus = Keyboard.FocusedElement;
        foreground = GetForegroundWindow();
        using var log = new StringWriter();
        using var listener = new TextWriterTraceListener(log);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        try
        {
            var first = new Pair(); var second = new Pair();
            Pairs.Add(first); Pairs.Add(second);
            var original = new Model();
            var other = new Model();
            first.Context(original); second.Context(other);
            Check("Forward page names resolve to each view's own Editor with native and compiled routes", () =>
            {
                foreach (var pair in Pairs)
                {
                    foreach (var label in new[] { pair.Native.Placeholder, pair.Native.Focus, pair.Native.NamedOnly, pair.Native.Nested, pair.Native.Qualified })
                    {
                        var binding = (MultiBinding)label.Style.Setters.OfType<Setter>().Single().Value;
                        Need(binding.Bindings.OfType<Binding>().Any(item => item.ElementName == "Editor"), "Named observations missing.");
                    }
                    Equal(1, pair.Stock.Placeholder.Style.Triggers.OfType<MultiDataTrigger>().Count());
                    Expect(pair, "initial");
                }
            });
            Check("Name notifications and Editor IsEnabled DP notifications update both label routes", () =>
            {
                first.Enabled(false); Expect(first, "disabled-empty");
                original.Name = "text"; Expect(first, "disabled-text");
                first.Enabled(true); Expect(first, "enabled-text");
                original.Name = ""; Expect(first, "enabled-empty");
                first.Enabled(false); Expect(first, "disabled-empty-restored");
            });
            Check("Two instances with identical element names retain independent models and named sources", () =>
            {
                Need(!ReferenceEquals(first.Native.Editor, second.Native.Editor), "Native Editors must be distinct.");
                Need(!ReferenceEquals(first.Stock.Editor, second.Stock.Editor), "Stock Editors must be distinct.");
                second.Enabled(true); Expect(second, "second-enabled-empty");
                other.Name = "second"; Expect(second, "second-text"); Expect(first, "first-still-disabled-empty");
                first.Enabled(true); Expect(first, "first-enabled"); Expect(second, "second-isolated");
            });
            Check("Inherited dependency objects use the runtime property and replace intermediate sources", () =>
            {
                CheckFileSelection(first.Stock.View);
                CheckFileSelection(first.Native.View);
            });
            Check("Replacing a model detaches old notifications and observes the replacement", () =>
            {
                var replacement = new Model();
                first.Context(replacement); first.Enabled(false); Expect(first, "replacement-empty");
                original.Name = "retired"; original.Name = ""; Expect(first, "retired-model-isolated");
                replacement.Name = "new"; Expect(first, "replacement-text");
                replacement.Name = ""; Expect(first, "replacement-empty-again");
            });
            Check("Null DataContext collapses model-dependent routes while named-only reads remain independent", () =>
            {
                var replacement = (Model)first.Native.View.DataContext;
                first.Context(null); Expect(first, "null-root");
                first.Enabled(true); Expect(first, "null-root-named-only-enabled");
                first.Enabled(false); Expect(first, "null-root-named-only-disabled");
                replacement.Name = "detached"; Expect(first, "old-root-while-detached");
                replacement.Name = ""; first.Context(replacement); Expect(first, "root-restored");
            });
            Check("Local Hidden has priority and ClearValue restores current native and compiled style values", () =>
            {
                foreach (var label in first.Labels) label.Visibility = Visibility.Hidden;
                ((Model)first.Native.View.DataContext).Name = "hidden";
                first.Enabled(true); Pump();
                foreach (var label in first.Labels) Equal(Visibility.Hidden, label.Visibility);
                foreach (var label in first.Labels) label.ClearValue(UIElement.VisibilityProperty);
                Expect(first, "local-cleared-text");
                ((Model)first.Native.View.DataContext).Name = "";
                first.Enabled(false); Expect(first, "local-cleared-empty");
            });
            Check("Nested receivers notify, replace, ignore retired notifications and recover from null with the named control unchanged", () =>
            {
                var model = (Model)first.Native.View.DataContext;
                var nativeEditor = first.Native.Editor;
                var stockEditor = first.Stock.Editor;
                first.Enabled(false);
                var child = new ChildModel { Name = "initial" };
                model.Child = child; Expect(first, "nested-initial");
                child.Name = ""; Expect(first, "nested-empty");
                child.Name = "filtered"; Expect(first, "nested-text");

                var replacement = new ChildModel { Name = "replacement" };
                model.Child = replacement; Expect(first, "nested-replaced");
                int reads = replacement.NameReadCount;
                child.Name = ""; Pump();
                Equal(reads, replacement.NameReadCount);
                Expect(first, "nested-retired-isolated");

                model.Child = null; Expect(first, "nested-null");
                replacement.Name = "";
                Expect(first, "nested-null-retired-isolated");
                model.Child = replacement; Expect(first, "nested-null-recovered");
                replacement.Name = "again"; Expect(first, "nested-recovered-notification");
                replacement.Name = ""; Expect(first, "nested-empty-again");
                Need(ReferenceEquals(nativeEditor, first.Native.View.FindName("Editor")) &&
                    ReferenceEquals(stockEditor, first.Stock.View.FindName("Editor")),
                    "Replacing the child must not replace either named control.");
            });
            Check("Readonly keyboard-focus DP stays false while model and enabled states change", () =>
            {
                Need(UIElement.IsKeyboardFocusWithinProperty.ReadOnly, "Focus DP must be readonly.");
                var model = (Model)first.Native.View.DataContext;
                foreach (var name in new[] { "focus control", "", "done", "" })
                {
                    model.Name = name; first.Enabled(!first.Native.Editor.IsEnabled);
                    Expect(first, "readonly-focus-" + name);
                }
            });
            Check("Ordinary attached NameScope data and explicit framework Style retain stock BAML identity", () =>
            {
                Need(!ReferenceEquals(OrdinaryScopeData.NameScopeProperty, NameScope.NameScopeProperty),
                    "Ordinary string DP must not alias the canonical scope DP.");
                Equal(typeof(string), OrdinaryScopeData.NameScopeProperty.PropertyType);
                foreach (var pair in Pairs)
                    foreach (var slot in new[] { pair.Native, pair.Stock })
                    {
                        var grid = (Grid)slot.View.Content;
                        Equal("data", OrdinaryScopeData.GetNameScope(grid));
                        Need(ReferenceEquals(slot.Editor, slot.View.FindName("Editor")), "Ordinary data changed the page name lookup.");
                        var scope = NameScope.GetNameScope(grid);
                        States.Add(new { Phase = "scope-identity", View = slot.View.GetType().Name,
                            OrdinaryValue = OrdinaryScopeData.GetNameScope(grid), CanonicalScopeType = scope?.GetType().FullName });
                    }
                var model = (Model)first.Native.View.DataContext;
                model.Name = ""; first.Enabled(false); Expect(first, "qualified-disabled-empty");
                first.Enabled(true); Expect(first, "qualified-enabled-empty");
                model.Name = "qualified text"; first.Enabled(false); Expect(first, "qualified-text");
                model.Name = ""; Expect(first, "qualified-empty-restored");
                Equal(0, ShadowStyleTextBlock.AccessCount);
            });
        }
        catch (Exception error) { failures++; Checks.Add(new { Name = "Fixture completion", Passed = false, Error = error.ToString() }); }
        finally
        {
            foreach (var pair in Pairs)
            {
                pair.Context(null);
                foreach (var label in pair.Labels) label.Style = null;
            }
            Pump();
        }
        Check("Cleanup preserves detached no-Application no-focus safety and has no binding errors", () =>
        {
            Safe(); Equal("", log.ToString());
            Need(!AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
                (assembly.GetName().Name ?? "").StartsWith("XamlToCSharpGenerator", StringComparison.Ordinal)), "Compiler runtime leaked.");
        });
        PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        using (var errors = new StreamWriter(new FileStream(bindingErrors, FileMode.CreateNew, FileAccess.Write)))
            errors.Write(log.ToString());
        using var result = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(result, new
        {
            Passed = failures == 0, Checks, States, LoadedEvents = loaded,
            ApplicationCreated = Application.Current is not null,
            FocusUnchanged = ReferenceEquals(focus, Keyboard.FocusedElement),
            ForegroundUnchanged = foreground == GetForegroundWindow(),
            ShadowStyleAccessCount = ShadowStyleTextBlock.AccessCount,
            Scope = "Detached synthetic class-backed Native and unselected stock UserControls, forward page ElementName observations. No Application/Window/layout/focus/input/commands or external state."
        }, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine($"Native element source probe: {Checks.Count - failures}/{Checks.Count} checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static void Expect(Pair pair, string phase)
    {
        Pump();
        var model = pair.Native.View.DataContext as Model;
        Equal(model, pair.Stock.View.DataContext);
        Equal(pair.Native.Editor.IsEnabled, pair.Stock.Editor.IsEnabled);
        bool empty = model is not null && model.Name == "";
        var placeholder = empty && !pair.Native.Editor.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        var focusLabel = empty ? Visibility.Visible : Visibility.Collapsed;
        Equal(placeholder, pair.Native.Placeholder.Visibility); Equal(placeholder, pair.Stock.Placeholder.Visibility);
        Equal(placeholder, pair.Native.Qualified.Visibility); Equal(placeholder, pair.Stock.Qualified.Visibility);
        Equal(focusLabel, pair.Native.Focus.Visibility); Equal(focusLabel, pair.Stock.Focus.Visibility);
        var namedOnly = pair.Native.Editor.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Equal(namedOnly, pair.Native.NamedOnly.Visibility); Equal(namedOnly, pair.Stock.NamedOnly.Visibility);
        var nested = model?.Child?.Name == "" && !pair.Native.Editor.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Equal(nested, pair.Native.Nested.Visibility); Equal(nested, pair.Stock.Nested.Visibility);
        States.Add(new { Phase = phase, ModelName = model?.Name, EditorEnabled = pair.Native.Editor.IsEnabled,
            Native = pair.Native.Placeholder.Visibility.ToString(), Stock = pair.Stock.Placeholder.Visibility.ToString(),
            NativeFocus = pair.Native.Focus.Visibility.ToString(), StockFocus = pair.Stock.Focus.Visibility.ToString(),
            NativeNamedOnly = pair.Native.NamedOnly.Visibility.ToString(), StockNamedOnly = pair.Stock.NamedOnly.Visibility.ToString(),
            NativeNested = pair.Native.Nested.Visibility.ToString(), StockNested = pair.Stock.Nested.Visibility.ToString(),
            NativeQualified = pair.Native.Qualified.Visibility.ToString(), StockQualified = pair.Stock.Qualified.Visibility.ToString() });
        Safe();
    }

    private static void Safe()
    {
        Equal(null, Application.Current); Equal(0, loaded); Equal(0, ShadowStyleTextBlock.AccessCount);
        Equal(foreground, GetForegroundWindow());
        Need(ReferenceEquals(focus, Keyboard.FocusedElement), "Keyboard focus changed.");
        foreach (var pair in Pairs)
            foreach (var slot in new[] { pair.Native, pair.Stock })
            {
                Equal(false, slot.Editor.IsKeyboardFocusWithin);
                foreach (var element in new FrameworkElement[] { slot.View, slot.Editor, slot.Placeholder, slot.Focus, slot.NamedOnly, slot.Nested, slot.Qualified })
                {
                    Equal(false, element.IsLoaded); Equal(null, Window.GetWindow(element));
                    Equal(null, PresentationSource.FromVisual(element));
                }
            }
    }

    private sealed class Pair
    {
        internal readonly Slot Native = new(new NativeView());
        internal readonly Slot Stock = new(new StockView());
        internal IEnumerable<TextBlock> Labels => new[] { Native.Placeholder, Native.Focus, Native.NamedOnly, Native.Nested, Native.Qualified, Stock.Placeholder, Stock.Focus, Stock.NamedOnly, Stock.Nested, Stock.Qualified };
        internal void Context(Model? model) { Native.View.DataContext = model; Stock.View.DataContext = model; }
        internal void Enabled(bool value) { Native.Editor.IsEnabled = value; Stock.Editor.IsEnabled = value; }
    }

    private sealed class Slot
    {
        internal readonly UserControl View;
        internal readonly TextBlock Placeholder, Focus, NamedOnly, Nested, Qualified;
        internal readonly TextBox Editor;
        internal Slot(UserControl view)
        {
            View = view;
            Placeholder = (TextBlock)view.FindName("Placeholder");
            Focus = (TextBlock)view.FindName("FocusLabel");
            NamedOnly = (TextBlock)view.FindName("NamedOnlyLabel");
            Nested = (TextBlock)view.FindName("NestedLabel");
            Qualified = (TextBlock)view.FindName("QualifiedLabel");
            Editor = (TextBox)view.FindName("Editor");
            foreach (var element in new FrameworkElement[] { View, Placeholder, Focus, NamedOnly, Nested, Qualified, Editor })
                element.Loaded += (_, _) => loaded++;
        }
    }

    private static void CheckFileSelection(UserControl view)
    {
        var host = (Border)view.FindName("PickerHost");
        var editor = (TextBox)view.FindName("FileEditor");
        var first = new DerivedFileSelection { SelectedFile = "first" };
        var root = new FileSelection { Child = first };
        host.DataContext = root;
        Pump();
        Equal("first", editor.Text);
        first.SelectedFile = "source edit";
        Pump();
        Equal("source edit", editor.Text);
        editor.SetCurrentValue(TextBox.TextProperty, "target edit");
        Pump();
        Equal("target edit", first.SelectedFile);
        Equal(null, first.GetValue(FileSelection.SelectedFileProperty));

        root.Child = new FileSelection { SelectedFile = "replacement" };
        first.SelectedFile = "retired";
        Pump();
        Equal("replacement", editor.Text);
        host.DataContext = null;

        var files = (ListBox)view.FindName("PickerFiles");
        first.Files = [new ChildModel { Name = "survey.csv" }];
        files.DataContext = first;
        Pump();
        var text = (TextBlock)files.ItemTemplate.LoadContent();
        text.DataContext = files.Items[0];
        Pump();
        Equal("survey.csv", text.Text);
        first.Files[0].Name = "updated.csv";
        Pump();
        Equal("updated.csv", text.Text);
        files.DataContext = null;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Check(string name, Action action)
    {
        try { action(); Checks.Add(new { Name = name, Passed = true }); }
        catch (Exception error) { failures++; Checks.Add(new { Name = name, Passed = false, Error = error.ToString() }); }
    }
    private static void Equal(object? expected, object? actual) => Need(Equals(expected, actual),
        $"Expected [{expected ?? "null"}]; actual [{actual ?? "null"}].");
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
