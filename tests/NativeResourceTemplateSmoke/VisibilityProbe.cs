using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private static void RunVisibility()
    {
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        var assembly = Assembly.GetExecutingAssembly();
        var uri = new Uri($"/{assembly.GetName().Name};component/Visibility.xaml", UriKind.Relative);
        var dictionary = (ResourceDictionary)Application.LoadComponent(uri);
        var nativeTemplate = (DataTemplate)dictionary["NativeVisibility"];
        var compiledTemplate = (DataTemplate)dictionary["CompiledVisibility"];
        var explicitTemplate = (DataTemplate)dictionary["ExplicitVisibility"];
        var converter = (BooleanToVisibilityConverter)dictionary["BooleanVisibility"];
        Check(dictionary.Count == 4 && nativeTemplate.DataType == typeof(Model)
            && compiledTemplate.DataType == typeof(Model) && explicitTemplate.DataType == typeof(Model),
            "Visibility dictionary loads four native resources by its own component URI");

        var nativeOne = VisibilityRow.Load(nativeTemplate);
        var nativeTwo = VisibilityRow.Load(nativeTemplate);
        var compiledOne = VisibilityRow.Load(compiledTemplate);
        var compiledTwo = VisibilityRow.Load(compiledTemplate);
        var explicitOne = (Border)explicitTemplate.LoadContent();
        var explicitTwo = (Border)explicitTemplate.LoadContent();
        VisibilityRow[] rows = [nativeOne, nativeTwo, compiledOne, compiledTwo];
        var elements = rows.SelectMany(row => row.Elements).Concat([explicitOne, explicitTwo]).ToArray();
        int loadedEvents = 0;
        foreach (var element in elements) element.Loaded += (_, _) => loadedEvents++;
        Check(rows.Select(row => row.Root).Distinct().Count() == 4 && !ReferenceEquals(explicitOne, explicitTwo)
            && nativeOne.HasNativeRoutes(converter) && nativeTwo.HasNativeRoutes(converter)
            && compiledOne.HasCompiledRoutes() && compiledTwo.HasCompiledRoutes()
            && BindingOperations.GetMultiBinding(explicitOne, UIElement.VisibilityProperty) is { Mode: BindingMode.OneWay }
            && BindingOperations.GetMultiBinding(explicitTwo, UIElement.VisibilityProperty) is { Mode: BindingMode.OneWay }
            && !ReferenceEquals(BindingOperations.GetMultiBindingExpression(compiledOne.Busy, UIElement.VisibilityProperty),
                BindingOperations.GetMultiBindingExpression(compiledTwo.Busy, UIElement.VisibilityProperty))
            && !ReferenceEquals(BindingOperations.GetMultiBindingExpression(explicitOne, UIElement.VisibilityProperty),
                BindingOperations.GetMultiBindingExpression(explicitTwo, UIElement.VisibilityProperty)),
            "Two native and compiled visibility instances retain independent actual Binding and MultiBinding routes");

        var one = new Model { IsBusy = false, NullableFlag = null };
        var two = new Model { IsBusy = true, NullableFlag = true };
        nativeOne.Root.DataContext = one; compiledOne.Root.DataContext = one; explicitOne.DataContext = one;
        nativeTwo.Root.DataContext = two; compiledTwo.Root.DataContext = two; explicitTwo.DataContext = two; Pump();
        Check(nativeOne.Is(Visibility.Collapsed, Visibility.Collapsed, "initial native one")
            && compiledOne.Is(Visibility.Collapsed, Visibility.Collapsed, "initial compiled one")
            && nativeTwo.Is(Visibility.Visible, Visibility.Visible, "initial native two")
            && compiledTwo.Is(Visibility.Visible, Visibility.Visible, "initial compiled two")
            && IsVisibility(explicitOne, Visibility.Visible, "initial explicit one")
            && IsVisibility(explicitTwo, Visibility.Collapsed, "initial explicit two"),
            "Known Boolean false true and nullable null yield the expected actual Visibility values");

        one.IsBusy = true; one.NullableFlag = true; two.IsBusy = false; two.NullableFlag = false; Pump();
        Check(nativeOne.Is(Visibility.Visible, Visibility.Visible, "notified native one")
            && compiledOne.Is(Visibility.Visible, Visibility.Visible, "notified compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "notified native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "notified compiled two")
            && IsVisibility(explicitOne, Visibility.Collapsed, "notified explicit one")
            && IsVisibility(explicitTwo, Visibility.Visible, "notified explicit two"),
            "IsBusy and NullableFlag notifications update only their own independent instances");

        one.NullableFlag = null; two.NullableFlag = null; Pump();
        Check(nativeOne.Is(Visibility.Visible, Visibility.Collapsed, "nullable native one")
            && compiledOne.Is(Visibility.Visible, Visibility.Collapsed, "nullable compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "nullable native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "nullable compiled two"),
            "Nullable null explicitly coalesces to false and matches the native Boolean converter");

        var replacement = new Model { IsBusy = false, NullableFlag = true };
        nativeOne.Root.DataContext = replacement; compiledOne.Root.DataContext = replacement; explicitOne.DataContext = replacement;
        one.IsBusy = false; one.NullableFlag = false; Pump(); one.IsBusy = true; Pump();
        Check(nativeOne.Is(Visibility.Collapsed, Visibility.Visible, "replacement native one")
            && compiledOne.Is(Visibility.Collapsed, Visibility.Visible, "replacement compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "replacement native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "replacement compiled two")
            && IsVisibility(explicitOne, Visibility.Visible, "replacement explicit one")
            && IsVisibility(explicitTwo, Visibility.Visible, "replacement explicit two"),
            "Root replacement isolates the retired model in native compiled and explicit visibility bindings");

        nativeOne.Root.DataContext = null; compiledOne.Root.DataContext = null; explicitOne.DataContext = null; Pump();
        Check(nativeOne.Is(Visibility.Visible, Visibility.Visible, "null native one")
            && compiledOne.Is(Visibility.Visible, Visibility.Visible, "null compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "null native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "null compiled two"),
            "Null roots preserve native parity and the actual default Visible rather than automatic Collapsed");

        var duck = new { IsBusy = false, NullableFlag = (bool?)false };
        nativeOne.Root.DataContext = duck; compiledOne.Root.DataContext = duck; explicitOne.DataContext = duck; Pump();
        Check(nativeOne.Is(Visibility.Collapsed, Visibility.Collapsed, "duck native one")
            && compiledOne.Is(Visibility.Visible, Visibility.Visible, "duck compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "duck native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "duck compiled two"),
            "Wrong-root negative control is native duck Collapsed versus declared-Model compiled default Visible");

        bool explicitMissingRootsHidden = IsVisibility(explicitOne, Visibility.Hidden, "wrong-root explicit fallback");
        explicitTwo.DataContext = null; Pump();
        explicitMissingRootsHidden &= IsVisibility(explicitTwo, Visibility.Hidden, "null explicit fallback");
        explicitOne.DataContext = replacement; Pump();
        bool negationVisible = IsVisibility(explicitOne, Visibility.Visible, "explicit negation false");
        replacement.IsBusy = true; Pump();
        Check(explicitMissingRootsHidden && negationVisible
            && IsVisibility(explicitOne, Visibility.Collapsed, "explicit negation true")
            && IsVisibility(explicitTwo, Visibility.Hidden, "independent explicit fallback"),
            "Explicit Code negates Boolean values and Hidden fallback handles null and incompatible roots");

        nativeOne.Root.DataContext = replacement; compiledOne.Root.DataContext = replacement; explicitOne.DataContext = replacement;
        nativeTwo.Root.DataContext = two; compiledTwo.Root.DataContext = two; explicitTwo.DataContext = two; Pump();
        Check(nativeOne.Is(Visibility.Visible, Visibility.Visible, "recovered native one")
            && compiledOne.Is(Visibility.Visible, Visibility.Visible, "recovered compiled one")
            && nativeTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "recovered native two")
            && compiledTwo.Is(Visibility.Collapsed, Visibility.Collapsed, "recovered compiled two")
            && IsVisibility(explicitOne, Visibility.Collapsed, "recovered explicit one")
            && IsVisibility(explicitTwo, Visibility.Visible, "recovered explicit two"),
            "All visibility forms recover after missing and incompatible contexts");

        foreach (var row in rows) row.Root.DataContext = null;
        explicitOne.DataContext = null; explicitTwo.DataContext = null;
        foreach (var element in elements) BindingOperations.ClearAllBindings(element);
        Pump();
        Check(rows.All(row => row.HasNoBindings())
            && BindingOperations.GetBindingBase(explicitOne, UIElement.VisibilityProperty) is null
            && BindingOperations.GetBindingBase(explicitTwo, UIElement.VisibilityProperty) is null,
            "Native compact and explicit visibility bindings clear without sharing lifetimes");

        replacement.IsBusy = false; replacement.NullableFlag = false;
        two.IsBusy = true; two.NullableFlag = true; one.IsBusy = false; Pump();
        Check(elements.All(element => element.ReadLocalValue(UIElement.VisibilityProperty) == DependencyProperty.UnsetValue)
            && elements.All(element => IsVisibility(element, Visibility.Visible, "cleared default")),
            "Cleared targets retain default Visible despite subsequent changes to retired models");

        Check(Application.Current is null && loadedEvents == 0 && ReferenceEquals(focus, Keyboard.FocusedElement)
            && ReferenceEquals(capture, Mouse.Captured) && rows.All(row => row.Busy.Command is null)
            && elements.All(element => !element.IsLoaded && PresentationSource.FromVisual(element) is null
                && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null)
            && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path)))
            && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
            "Visibility templates need no Application Window Loaded input capture focus command or runtime compiler");
    }

    private static bool IsVisibility(FrameworkElement element, Visibility expected, string stage)
    {
        bool matches = element.Visibility == expected;
        if (!matches) Console.Error.WriteLine("Visibility mismatch: " + JsonSerializer.Serialize(new {
            Stage = stage, Element = element.GetType().Name, element.Name,
            Expected = expected.ToString(), Actual = element.Visibility.ToString(),
            ContextType = element.DataContext?.GetType().FullName
        }));
        return matches;
    }

    private sealed record VisibilityRow(StackPanel Root, Button Busy, Border Nullable)
    {
        internal FrameworkElement[] Elements => [Root, Busy, Nullable];
        internal static VisibilityRow Load(DataTemplate template)
        {
            var root = (StackPanel)template.LoadContent();
            return new(root, root.Children.OfType<Button>().Single(), root.Children.OfType<Border>().Single());
        }
        internal bool Is(Visibility busy, Visibility nullable, string stage) =>
            IsVisibility(Busy, busy, stage + " busy") && IsVisibility(Nullable, nullable, stage + " nullable");
        internal bool HasNativeRoutes(BooleanToVisibilityConverter converter) =>
            BindingOperations.GetBinding(Busy, UIElement.VisibilityProperty) is { Path.Path: "IsBusy" } busy
            && ReferenceEquals(busy.Converter, converter)
            && BindingOperations.GetBinding(Nullable, UIElement.VisibilityProperty) is { Path.Path: "NullableFlag" } nullable
            && ReferenceEquals(nullable.Converter, converter);
        internal bool HasCompiledRoutes() =>
            BindingOperations.GetMultiBinding(Busy, UIElement.VisibilityProperty) is { Mode: BindingMode.OneWay }
            && BindingOperations.GetMultiBinding(Nullable, UIElement.VisibilityProperty) is { Mode: BindingMode.OneWay };
        internal bool HasNoBindings() =>
            BindingOperations.GetBindingBase(Busy, UIElement.VisibilityProperty) is null
            && BindingOperations.GetBindingBase(Nullable, UIElement.VisibilityProperty) is null;
    }
}
