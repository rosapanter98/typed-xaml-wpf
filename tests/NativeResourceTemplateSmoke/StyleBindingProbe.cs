using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private static void RunStyleBindings()
    {
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        var rows = new List<StyleBindingRow>();
        int loadedEvents = 0;
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var dictionary = (ResourceDictionary)Application.LoadComponent(new Uri(
                $"/{assembly.GetName().Name};component/StyleBindings.xaml", UriKind.Relative));
            var native = (Style)dictionary["NativePath"];
            var compiled = (Style)dictionary["CompiledPath"];
            var nativeDerived = (Style)dictionary["NativeDerived"];
            var compiledDerived = (Style)dictionary["CompiledDerived"];
            var nativeOneTime = (Style)dictionary["NativeOneTime"];
            var compiledOneTime = (Style)dictionary["CompiledOneTime"];
            rows.AddRange([StyleBindingRow.Create(native, compiled), StyleBindingRow.Create(native, compiled)]);
            foreach (var element in rows.SelectMany(row => row.Elements)) element.Loaded += (_, _) => loadedEvents++;
            var one = new StyleBindingModel { Child = new() { Name = "first" } };
            var two = new StyleBindingModel { Child = new() { Name = "second" } };
            rows[0].SetContext(one);
            rows[1].SetContext(two);
            Pump();
            var original = BindingOperations.GetBindingExpression(rows[0].Compiled, TextBlock.TextProperty);
            var textRoute = BindingOperations.GetBinding(rows[0].Compiled, TextBlock.TextProperty);
            var tagRoute = BindingOperations.GetBinding(rows[0].Compiled, FrameworkElement.TagProperty);
            Check(dictionary.Count == 6 && dictionary.Values.Cast<Style>().All(style => style.TargetType == typeof(TextBlock))
                && native.IsSealed && compiled.IsSealed && rows[0].HasName("first") && rows[1].HasName("second")
                && ReferenceEquals(rows[0].Compiled.Style, rows[1].Compiled.Style) && original is not null
                && !ReferenceEquals(original, BindingOperations.GetBindingExpression(rows[1].Compiled, TextBlock.TextProperty))
                && textRoute is { Mode: BindingMode.OneWay } && tagRoute is { Mode: BindingMode.OneWay }
                && textRoute.Path.PathParameters.Cast<object>().OfType<PropertyDescriptor>().Select(property => property.Name)
                    .SequenceEqual(["Child", "Name"])
                && BindingOperations.GetBinding(rows[0].Native, TextBlock.TextProperty) is { Mode: BindingMode.Default }
                    nativeRoute && nativeRoute.Path.Path == "Child.Name",
                "Shared sealed styles lower default and explicit OneWay setters to independent typed nested bindings");

            one.Child!.Name = "first notified";
            Pump();
            bool firstOnly = rows[0].HasName("first notified") && rows[1].HasName("second");
            two.Child!.Name = "second notified";
            Pump();
            Check(firstOnly && rows[0].HasName("first notified") && rows[1].HasName("second notified"),
                "Nested INPC leaf notifications update each native and compiled style target independently");

            var oldChild = one.Child;
            var child = new StyleBindingChild { Name = "child replacement" };
            one.Child = child;
            Pump();
            oldChild!.Name = "retired child";
            Pump();
            bool childReplacement = rows[0].HasName("child replacement") && rows[1].HasName("second notified");
            var replacement = new StyleBindingModel { Child = new() { Name = "root replacement" } };
            rows[0].SetContext(replacement);
            Pump();
            one.Child = new() { Name = "retired root" };
            child.Name = "retired replacement";
            Pump();
            bool retiredRoots = rows[0].HasName("root replacement");
            replacement.Child!.Name = "replacement notified";
            Pump();
            Check(childReplacement && retiredRoots && rows[0].HasName("replacement notified")
                && rows[1].HasName("second notified"),
                "Child and root replacement retire old paths and observe the compatible current receivers");

            replacement.Child!.Name = null;
            Pump();
            bool nullLeaf = rows[0].HasValues("no name", "no tag");
            replacement.Child = null;
            Pump();
            bool nullIntermediate = rows[0].HasValues("path unavailable", "tag unavailable");
            rows[0].SetContext(null);
            Pump();
            bool nullRoot = rows[0].HasValues("path unavailable", "tag unavailable");
            replacement.Child = new() { Name = "recovered" };
            rows[0].SetContext(replacement);
            Pump();
            Check(nullLeaf && nullIntermediate && nullRoot && rows[0].HasName("recovered")
                && rows[1].HasName("second notified"),
                "Null leaves use TargetNullValue while null intermediates and roots use fallback and recover");

            foreach (var row in rows) row.RemoveStyles();
            Pump();
            bool removed = rows.All(row => row.HasDefaults() && row.HasNoBindings());
            replacement.Child!.Name = "changed without style";
            two.Child!.Name = "second without style";
            Pump();
            bool ignoredWithoutStyles = rows.All(row => row.HasDefaults());
            foreach (var row in rows) row.SetStyles(native, compiled);
            Pump();
            Check(removed && ignoredWithoutStyles && rows[0].HasName("changed without style")
                && rows[1].HasName("second without style")
                && BindingOperations.GetBindingExpression(rows[0].Compiled, TextBlock.TextProperty) is { } fresh
                && !ReferenceEquals(original, fresh),
                "Style removal retires setters and reattachment creates fresh bindings using current values");

            rows[0].SetStyles(nativeDerived, compiledDerived);
            Pump();
            bool inherited = rows[0].HasValues("changed without style", "derived tag")
                && ReferenceEquals(nativeDerived.BasedOn, native) && ReferenceEquals(compiledDerived.BasedOn, compiled)
                && nativeDerived.IsSealed && compiledDerived.IsSealed;
            foreach (var element in rows[0].Elements)
            {
                element.Text = "local caption";
                element.Tag = "local tag";
            }
            replacement.Child!.Name = "precedence source";
            Pump();
            bool localWins = rows[0].HasValues("local caption", "local tag");
            foreach (var element in rows[0].Elements)
            {
                element.ClearValue(TextBlock.TextProperty);
                element.ClearValue(FrameworkElement.TagProperty);
            }
            Pump();
            Check(inherited && localWins && rows[0].HasValues("precedence source", "derived tag")
                && rows[1].HasName("second without style"),
                "BasedOn preserves the base binding while derived and local values retain native precedence");

            var plainOne = new StyleBindingPoco { Child = new() { Name = "first snapshot" } };
            var plainTwo = new StyleBindingPoco { Child = new() { Name = "second snapshot" } };
            foreach (var row in rows) row.SetStyles(nativeOneTime, compiledOneTime);
            rows[0].SetContext(plainOne);
            rows[1].SetContext(plainTwo);
            Pump();
            bool snapshots = rows[0].HasName("first snapshot") && rows[1].HasName("second snapshot")
                && nativeOneTime.IsSealed && compiledOneTime.IsSealed
                && BindingOperations.GetBinding(rows[0].Compiled, TextBlock.TextProperty) is { Mode: BindingMode.OneTime }
                && BindingOperations.GetBinding(rows[0].Compiled, FrameworkElement.TagProperty) is { Mode: BindingMode.OneTime };
            plainOne.Child!.Name = "ignored leaf";
            plainOne.Child = new() { Name = "ignored intermediate" };
            plainTwo.Child!.Name = "ignored sibling";
            Pump();
            bool frozen = rows[0].HasName("first snapshot") && rows[1].HasName("second snapshot");
            var plainReplacement = new StyleBindingPoco { Child = new() { Name = "replacement snapshot" } };
            rows[0].SetContext(plainReplacement);
            Pump();
            bool newRoot = rows[0].HasName("replacement snapshot") && rows[1].HasName("second snapshot");
            rows[0].SetContext(new StyleBindingPoco { Child = new() { Name = null } });
            Pump();
            bool plainNullLeaf = rows[0].HasValues("no name", "no tag");
            rows[0].SetContext(new StyleBindingPoco { Child = null });
            Pump();
            bool plainNullIntermediate = rows[0].HasValues("path unavailable", "tag unavailable");
            rows[0].SetContext(plainReplacement);
            Pump();
            Check(snapshots && frozen && newRoot && plainNullLeaf && plainNullIntermediate
                && nativeOneTime.IsSealed && compiledOneTime.IsSealed
                && rows[0].HasName("replacement snapshot") && rows[1].HasName("second snapshot")
                && !typeof(INotifyPropertyChanged).IsAssignableFrom(typeof(StyleBindingPoco))
                && !typeof(INotifyPropertyChanged).IsAssignableFrom(typeof(StyleBindingPocoLeaf)),
                "OneTime style setters snapshot plain nested models, ignore mutations and refresh on new roots");

            foreach (var row in rows) row.Clear();
            Pump();
            Check(rows.All(row => row.HasDefaults() && row.HasNoBindings()) && Application.Current is null
                && loadedEvents == 0 && ReferenceEquals(focus, Keyboard.FocusedElement)
                && ReferenceEquals(capture, Mouse.Captured) && rows.SelectMany(row => row.Elements).All(element =>
                    element.Style is null && element.DataContext is null && !element.IsLoaded
                    && PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin
                    && Window.GetWindow(element) is null)
                && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path)))
                && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
                "Style binding cleanup needs no Application Window Loaded presentation input or runtime compiler");
        }
        finally { foreach (var row in rows) row.Clear(); }
    }

    private sealed record StyleBindingRow(TextBlock Native, TextBlock Compiled)
    {
        internal TextBlock[] Elements => [Native, Compiled];
        internal static StyleBindingRow Create(Style native, Style compiled) =>
            new(new TextBlock { Style = native }, new TextBlock { Style = compiled });
        internal void SetContext(object? context) { Native.DataContext = context; Compiled.DataContext = context; }
        internal void SetStyles(Style native, Style compiled) { Native.Style = native; Compiled.Style = compiled; }
        internal void RemoveStyles() { Native.Style = null; Compiled.Style = null; }
        internal void Clear() { RemoveStyles(); Native.DataContext = null; Compiled.DataContext = null; }
        internal bool HasName(string value) => HasValues(value, value);
        internal bool HasValues(string text, object? tag) => Native.Text == text && Compiled.Text == text
            && Equals(Native.Tag, tag) && Equals(Compiled.Tag, tag);
        internal bool HasDefaults() => HasValues("", null) && Elements.All(element =>
            element.ReadLocalValue(TextBlock.TextProperty) == DependencyProperty.UnsetValue
            && element.ReadLocalValue(FrameworkElement.TagProperty) == DependencyProperty.UnsetValue);
        internal bool HasNoBindings() => Elements.All(element =>
            BindingOperations.GetBindingBase(element, TextBlock.TextProperty) is null
            && BindingOperations.GetBindingBase(element, FrameworkElement.TagProperty) is null);
    }
}

internal sealed class StyleBindingModel : INotifyPropertyChanged
{
    private StyleBindingChild? child;
    public StyleBindingChild? Child
    {
        get => child;
        set { if (ReferenceEquals(child, value)) return; child = value; PropertyChanged?.Invoke(this, new(nameof(Child))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class StyleBindingChild : INotifyPropertyChanged
{
    private string? name;
    public string? Name
    {
        get => name;
        set { if (name == value) return; name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class StyleBindingPoco
{
    public StyleBindingPocoLeaf? Child { get; set; }
}

internal sealed class StyleBindingPocoLeaf
{
    public string? Name { get; set; }
}
