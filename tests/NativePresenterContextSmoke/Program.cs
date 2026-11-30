using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativePresenterContextSmoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
        {
            Console.Error.WriteLine("Specify one absolute JSON result path.");
            return 2;
        }
        var results = new List<object>();
        var states = new List<object>();
        int failures = 0, loaded = 0;
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        Host? view = null;
        ContentPresenter[] presenters = [];
        void Check(string name, Action action)
        {
            try { action(); results.Add(new { Name = name, Passed = true }); }
            catch (Exception error) { failures++; results.Add(new { Name = name, Passed = false, Error = error.ToString() }); }
        }
        try
        {
            view = new Host();
            var panel = (StackPanel)view.Content;
            presenters = panel.Children.OfType<ContentPresenter>().ToArray();
            Require(presenters.Length == 2, "Expected styled and direct presenters.");
            foreach (var element in new FrameworkElement[] { view, panel }.Concat(presenters))
                element.Loaded += (_, _) => loaded++;
            void Layout()
            {
                Pump();
                panel.Measure(new Size(400, 120));
                panel.Arrange(new Rect(0, 0, 400, 120));
                panel.UpdateLayout();
                foreach (var presenter in presenters) presenter.ApplyTemplate();
                panel.UpdateLayout();
                Pump();
            }
            void Observe(string phase, ChildModel? expected)
            {
                states.Add(new
                {
                    Phase = phase,
                    Source = Snapshot(view.DataContext),
                    Presenters = presenters.Select(presenter => new
                    {
                        presenter.Name,
                        Content = Snapshot(presenter.Content),
                        DataContext = Snapshot(presenter.DataContext),
                        presenter.Tag,
                        Flag = presenter.IsEnabled,
                        ContentIsExpected = ReferenceEquals(presenter.Content, expected),
                        ContextIsContent = ReferenceEquals(presenter.DataContext, presenter.Content),
                        TemplateReady = VisualTreeHelper.GetChildrenCount(presenter) > 0,
                        TemplateText = Visuals(presenter).OfType<TextBlock>().FirstOrDefault()?.Text,
                        TemplateFlag = Visuals(presenter).OfType<TextBlock>().FirstOrDefault()?.Tag,
                        presenter.IsMeasureValid,
                        presenter.IsArrangeValid
                    }).ToArray()
                });
            }
            bool Matches(ChildModel? model) => presenters.All(presenter =>
                ReferenceEquals(presenter.Content, model) && ReferenceEquals(presenter.DataContext, model)
                && Equals(presenter.Tag, model is null ? "no model" : model.Name)
                && presenter.IsEnabled == (model?.Flag ?? true)
                && (model is null || Visuals(presenter).OfType<TextBlock>().Any(text =>
                    text.Text == model.Name && Equals(text.Tag, model.Flag))));
            var first = new ChildModel();
            var second = new ChildModel { Name = "replacement", Flag = true };
            var parent = new ParentModel { Child = first };
            view.DataContext = parent;
            Observe("before-layout", first);
            Layout();
            Observe("after-layout", first);
            Check("Content reads the inherited parent and detached layout establishes the child context", () =>
            {
                Require(Matches(first), "Initial content, context, flags or template values differ.");
                Require(presenters.All(presenter => presenter.IsMeasureValid && presenter.IsArrangeValid), "Layout is not ready.");
                Require(presenters.All(presenter =>
                    BindingOperations.GetBinding(presenter, ContentPresenter.ContentProperty)?.Path.Path == "Child"), "Content binding changed.");
            });
            Check("Child Name and Flag notifications update both presenters and actual templates", () =>
            {
                first.Name = "first notified";
                Layout();
                Require(Matches(first), "Name notification failed.");
                first.Flag = true;
                Layout();
                Observe("child-notified", first);
                Require(Matches(first), "Flag notification failed.");
            });
            Check("Replacing Parent.Child retires the previous child", () =>
            {
                parent.Child = second;
                Layout();
                first.Name = "retired child";
                first.Flag = false;
                Layout();
                Observe("child-replacement", second);
                Require(Matches(second), "Retired child affected a presenter.");
                second.Name = "replacement notified";
                second.Flag = false;
                Layout();
                Require(Matches(second), "Replacement child did not notify.");
            });
            Check("Replacing the parent DataContext retires its Content bindings", () =>
            {
                var third = new ChildModel { Name = "third", Flag = true };
                view.DataContext = new ParentModel { Child = third };
                Layout();
                parent.Child = first;
                second.Name = "retired replacement";
                Layout();
                Observe("parent-replacement", third);
                Require(Matches(third), "Retired parent affected a presenter.");
                view.DataContext = parent;
                Layout();
                Require(Matches(first), "Parent reattachment failed.");
            });
            Check("Null child and null parent fallbacks recover without patching presenter DataContext", () =>
            {
                parent.Child = null;
                Layout();
                Observe("null-child", null);
                Require(Matches(null), "Null child fallback differs.");
                view.DataContext = null;
                parent.Child = second;
                Layout();
                Observe("null-parent", null);
                Require(Matches(null), "Null parent fallback differs.");
                view.DataContext = parent;
                Layout();
                Observe("recovered", second);
                Require(Matches(second), "Content recovery failed.");
            });
            Check("Cleanup remains detached without Application, Window, Loaded, focus or runtime compiler", () =>
            {
                foreach (var presenter in presenters)
                {
                    presenter.Style = null;
                    BindingOperations.ClearAllBindings(presenter);
                }
                view.DataContext = null;
                Layout();
                Observe("cleared", null);
                Require(Application.Current is null && loaded == 0
                    && !PresentationSource.CurrentSources.OfType<HwndSource>().Any(), "Application, Loaded or HwndSource created.");
                Require(new FrameworkElement[] { view, panel }.Concat(presenters).All(element =>
                    !element.IsLoaded && PresentationSource.FromVisual(element) is null
                    && Window.GetWindow(element) is null && !element.IsKeyboardFocusWithin), "An element was presented.");
                Require(ReferenceEquals(focus, Keyboard.FocusedElement) && ReferenceEquals(capture, Mouse.Captured), "Input changed.");
                Require(presenters.All(presenter => BindingOperations.GetBindingBase(presenter, ContentPresenter.ContentProperty) is null
                    && BindingOperations.GetBindingBase(presenter, FrameworkElement.TagProperty) is null
                    && BindingOperations.GetBindingBase(presenter, UIElement.IsEnabledProperty) is null), "A presenter binding survived cleanup.");
                Require(!AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")), "Runtime compiler loaded.");
            });
        }
        catch (Exception error)
        {
            failures++;
            results.Add(new { Name = "Fixture initialization", Passed = false, Error = error.ToString() });
        }
        finally
        {
            foreach (var presenter in presenters) { presenter.Style = null; BindingOperations.ClearAllBindings(presenter); }
            if (view is not null) view.DataContext = null;
        }
        bool passed = failures == 0 && results.Count == 6;
        Directory.CreateDirectory(Path.GetDirectoryName(args[0])!);
        File.WriteAllText(args[0], JsonSerializer.Serialize(new
        {
            Passed = passed, Checks = results.Count, Results = results, States = states,
            LoadedEvents = loaded, ManualPresenterContextAssignments = 0
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Native presenter context smoke: {results.Count - failures}/{results.Count} checks passed.");
        return passed ? 0 : 1;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }
    private static object? Snapshot(object? value) => value switch
    {
        ParentModel parent => new { Kind = "parent", Child = Snapshot(parent.Child) },
        ChildModel child => new { Kind = "child", child.Name, child.Flag },
        null => null,
        _ => new { Kind = "unexpected" }
    };
    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static bool IsCompiler(string name) => name.StartsWith("XamlToCSharpGenerator", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase);
}
