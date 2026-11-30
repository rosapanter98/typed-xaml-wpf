using System.ComponentModel;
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
    private static void RunExpressions()
    {
        var focus = Keyboard.FocusedElement;
        var assembly = Assembly.GetExecutingAssembly();
        var uri = new Uri($"/{assembly.GetName().Name};component/Expressions.xaml", UriKind.Relative);
        var dictionary = (ResourceDictionary)Application.LoadComponent(uri);
        var template = (DataTemplate)dictionary["ModelExpressions"];
        var otherTemplate = (DataTemplate)dictionary["OtherExpressions"];
        Check(dictionary.Count == 2 && template.DataType == typeof(Model) && otherTemplate.DataType == typeof(OtherModel),
            "Expression dictionary loads by its own component URI with distinct native model types");

        var first = ExpressionRow.Load(template);
        var second = ExpressionRow.Load(template);
        var otherRow = (TextBlock)otherTemplate.LoadContent();
        Check(!ReferenceEquals(first.Root, second.Root) && first.HasMixedRoutes() && second.HasMixedRoutes()
            && BindingOperations.GetMultiBinding(otherRow, TextBlock.TextProperty) is { Mode: BindingMode.OneWay }
            && !ReferenceEquals(BindingOperations.GetMultiBindingExpression(first.Caption, TextBlock.TextProperty),
                BindingOperations.GetMultiBindingExpression(second.Caption, TextBlock.TextProperty))
            && !ReferenceEquals(BindingOperations.GetBindingExpression(first.Caption, FrameworkElement.TagProperty),
                BindingOperations.GetBindingExpression(second.Caption, FrameworkElement.TagProperty)),
            "Compact and explicit MultiBindings coexist with independent typed Bind descriptors");

        var one = new Model();
        var two = new Model { Name = "second", IsBusy = true, Count = 9 };
        var other = new OtherModel();
        first.Root.DataContext = one; second.Root.DataContext = two; otherRow.DataContext = other; Pump();
        Check(first.Is(true, 1, "initial", "initial") && second.Is(false, 10, "second", "second") && otherRow.Text == "other",
            "Two expression instances and the other template read their initial models");

        one.IsBusy = true; one.Count = 4; one.Name = "changed"; other.Caption = "other changed"; Pump();
        bool changed = first.Is(false, 5, "changed", "changed");
        one.IsBusy = false; Pump();
        Check(changed && first.Is(true, 5, "changed", "changed") && second.Is(false, 10, "second", "second") && otherRow.Text == "other changed",
            "Busy Count Name and Caption notifications update only their own expression instance");

        var replacement = new Model { Name = "replacement", Count = 20 };
        first.Root.DataContext = replacement;
        one.Name = "retired"; one.Count = 99; one.IsBusy = true; Pump();
        Check(first.Is(true, 21, "replacement", "replacement") && second.Is(false, 10, "second", "second"),
            "Root replacement detaches every expression and typed Bind from the retired model");

        replacement.Name = null; Pump();
        Check(first.Is(true, 21, "Unnamed", null) && second.Is(false, 10, "second", "second"),
            "A reached null Name coalesces in the expression while typed Bind retains null");

        first.Root.DataContext = null; Pump();
        Check(first.Is(true, 0, "no model", null) && second.Is(false, 10, "second", "second"),
            "Null root uses explicit fallbacks and the compact expression native default");

        first.Root.DataContext = new { IsBusy = true, Count = 88, Name = "duck" }; Pump();
        Check(first.Is(true, 0, "no model", null) && second.Is(false, 10, "second", "second"),
            "Matching duck properties cannot bypass the declared Model root");

        replacement.Name = "recovered"; replacement.Count = 30; replacement.IsBusy = true;
        first.Root.DataContext = replacement; Pump();
        Check(first.Is(false, 31, "recovered", "recovered") && second.Is(false, 10, "second", "second"),
            "All mixed bindings recover after null and incompatible roots");

        otherRow.DataContext = two; other.Caption = "retired other"; Pump();
        bool otherRejectedModel = otherRow.Text == "no other";
        otherRow.DataContext = null; Pump();
        bool otherNullFallback = otherRow.Text == "no other";
        var otherReplacement = new OtherModel { Caption = "other replacement" };
        otherRow.DataContext = otherReplacement; Pump();
        Check(otherRejectedModel && otherNullFallback && otherRow.Text == "other replacement"
            && first.Is(false, 31, "recovered", "recovered") && second.Is(false, 10, "second", "second"),
            "The OtherModel expression keeps its own root contract fallback and recovery");

        first.Root.DataContext = null; second.Root.DataContext = null; otherRow.DataContext = null;
        foreach (var element in first.Controls.Concat(second.Controls).Append(otherRow)) BindingOperations.ClearAllBindings(element);
        Pump();
        Check(first.HasNoBindings() && second.HasNoBindings() && BindingOperations.GetBindingBase(otherRow, TextBlock.TextProperty) is null,
            "Mixed expression and typed Bind lifetimes can be cleared independently");

        var elements = first.Controls.Concat(second.Controls).Append(otherRow).Append(first.Root).Append(second.Root);
        Check(Application.Current is null && ReferenceEquals(focus, Keyboard.FocusedElement)
            && first.Action.Command is null && second.Action.Command is null
            && elements.All(element => !element.IsLoaded && PresentationSource.FromVisual(element) is null
                && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null)
            && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path)))
            && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
            "Expression templates need no Application Window Loaded input focus or runtime compiler");
    }

    private sealed record ExpressionRow(StackPanel Root, Button Action, ProgressBar Progress, TextBlock Caption)
    {
        internal FrameworkElement[] Controls => [Action, Progress, Caption];
        internal static ExpressionRow Load(DataTemplate template)
        {
            var root = (StackPanel)template.LoadContent();
            return new(root, root.Children.OfType<Button>().Single(), root.Children.OfType<ProgressBar>().Single(),
                root.Children.OfType<TextBlock>().Single());
        }
        internal bool Is(bool enabled, double value, string text, object? tag)
        {
            bool matches = Action.IsEnabled == enabled && Progress.Value == value && Caption.Text == text && Equals(Caption.Tag, tag);
            if (!matches) Console.Error.WriteLine("ExpressionRow mismatch: " + JsonSerializer.Serialize(new {
                Expected = new { IsEnabled = enabled, Progress = value, Text = text,
                    TagType = tag?.GetType().FullName, TagValue = tag?.ToString() },
                Actual = new { Action.IsEnabled, Progress = Progress.Value, Text = Caption.Text,
                    TagType = Caption.Tag?.GetType().FullName, TagValue = Caption.Tag?.ToString() },
                RootType = Root.DataContext?.GetType().FullName
            }));
            return matches;
        }
        internal bool HasMixedRoutes() =>
            BindingOperations.GetMultiBinding(Action, UIElement.IsEnabledProperty) is { Mode: BindingMode.OneWay }
            && BindingOperations.GetMultiBinding(Progress, ProgressBar.ValueProperty) is { Mode: BindingMode.OneWay }
            && BindingOperations.GetMultiBinding(Caption, TextBlock.TextProperty) is { Mode: BindingMode.OneWay }
            && BindingOperations.GetBinding(Caption, FrameworkElement.TagProperty) is { Mode: BindingMode.OneWay } binding
            && binding.Path.Path == "(0)" && binding.Path.PathParameters.Count == 1
            && binding.Path.PathParameters[0] is PropertyDescriptor { Name: "Name" };
        internal bool HasNoBindings() =>
            BindingOperations.GetBindingBase(Action, UIElement.IsEnabledProperty) is null
            && BindingOperations.GetBindingBase(Progress, ProgressBar.ValueProperty) is null
            && BindingOperations.GetBindingBase(Caption, TextBlock.TextProperty) is null
            && BindingOperations.GetBindingBase(Caption, FrameworkElement.TagProperty) is null;
    }
}