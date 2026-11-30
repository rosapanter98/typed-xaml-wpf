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
    private static void RunStyleContexts()
    {
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        var rows = new List<ContextRow>();
        int loadedEvents = 0;
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var dictionary = (ResourceDictionary)Application.LoadComponent(new Uri(
                $"/{assembly.GetName().Name};component/StyleContexts.xaml", UriKind.Relative));
            var nativeStyle = (Style)dictionary["NativeContext"];
            var compiledStyle = (Style)dictionary["CompiledContext"];
            rows.AddRange([ContextRow.Create(nativeStyle, compiledStyle), ContextRow.Create(nativeStyle, compiledStyle)]);
            foreach (var element in rows.SelectMany(row => row.Elements)) element.Loaded += (_, _) => loadedEvents++;
            var one = new Model { Name = "first", IsBusy = false };
            var two = new Model { Name = "second", IsBusy = true };
            var parentOne = new ContextParent { Child = one };
            var parentTwo = new ContextParent { Child = two };
            rows[0].Host.DataContext = parentOne;
            rows[1].Host.DataContext = parentTwo;
            Pump();
            var originalExpression = BindingOperations.GetMultiBindingExpression(rows[0].Compiled, FrameworkElement.TagProperty);
            Check(dictionary.Count == 3 && rows[0].Is(one) && rows[1].Is(two)
                && ReferenceEquals(rows[0].Native.Style, rows[1].Native.Style)
                && ReferenceEquals(rows[0].Compiled.Style, rows[1].Compiled.Style)
                && BindingOperations.GetBinding(rows[0].Compiled, FrameworkElement.DataContextProperty)?.Path.Path == "Child"
                && BindingOperations.GetBinding(rows[0].Native, FrameworkElement.TagProperty)?.Path.Path == "Name"
                && originalExpression is not null && !ReferenceEquals(originalExpression,
                    BindingOperations.GetMultiBindingExpression(rows[1].Compiled, FrameworkElement.TagProperty)),
                "Shared styles keep inherited-parent DataContext bindings and independent child-typed expression routes");

            one.Name = "first notified";
            Pump();
            bool nameOnly = rows[0].Is(one) && rows[1].Is(two);
            one.IsBusy = true;
            two.Name = "second notified";
            two.IsBusy = false;
            Pump();
            Check(nameOnly && rows[0].Is(one) && rows[1].Is(two),
                "Name and IsBusy notifications update each native and compiled child independently");

            var replacement = new Model { Name = "replacement", IsBusy = false };
            parentOne.Child = replacement;
            Pump();
            one.Name = "retired child";
            one.IsBusy = false;
            Pump();
            bool retiredChildIgnored = rows[0].Is(replacement) && rows[1].Is(two);
            replacement.Name = "replacement notified";
            replacement.IsBusy = true;
            Pump();
            Check(retiredChildIgnored && rows[0].Is(replacement) && rows[1].Is(two),
                "Parent.Child replacement rebinds both styles and retires old child notifications");

            var activeParent = new ContextParent { Child = new Model { Name = "new parent child", IsBusy = false } };
            rows[0].Host.DataContext = activeParent;
            Pump();
            parentOne.Child = one;
            replacement.Name = "retired replacement";
            replacement.IsBusy = false;
            Pump();
            bool retiredParentIgnored = rows[0].Is(activeParent.Child) && rows[1].Is(two);
            activeParent.Child = new Model { Name = "current parent notified", IsBusy = true };
            Pump();
            Check(retiredParentIgnored && rows[0].Is(activeParent.Child) && rows[1].Is(two),
                "Replacing the inherited parent detaches the retired parent and observes the current Child property");

            activeParent.Child = null;
            Pump();
            bool nullChild = rows[0].Is(null);
            rows[0].Host.DataContext = null;
            activeParent.Child = new Model { Name = "recovered child", IsBusy = false };
            Pump();
            bool nullParent = rows[0].Is(null);
            rows[0].Host.DataContext = activeParent;
            parentTwo.Child = null;
            Pump();
            bool independentNull = rows[0].Is(activeParent.Child) && rows[1].Is(null);
            parentTwo.Child = two;
            Pump();
            Check(nullChild && nullParent && independentNull && rows[0].Is(activeParent.Child) && rows[1].Is(two),
                "Null child and null inherited parent use explicit fallbacks and recover without affecting the sibling");

            foreach (var row in rows) row.RemoveStyles();
            Pump();
            bool removed = rows.All(row => row.Native.Visibility == Visibility.Visible && row.Compiled.Visibility == Visibility.Visible
                && row.Native.Tag is null && row.Compiled.Tag is null && row.HasNoBindings());
            activeParent.Child = new Model { Name = "changed without style", IsBusy = true };
            foreach (var row in rows) { row.Native.Style = nativeStyle; row.Compiled.Style = compiledStyle; }
            Pump();
            bool reapplied = rows[0].Is(activeParent.Child) && rows[1].Is(two)
                && BindingOperations.GetMultiBindingExpression(rows[0].Compiled, FrameworkElement.TagProperty) is { } fresh
                && !ReferenceEquals(originalExpression, fresh);
            foreach (var row in rows) row.Clear();
            Pump();
            Check(removed && reapplied && rows.All(row => row.HasNoBindings()) && Application.Current is null
                && loadedEvents == 0 && ReferenceEquals(focus, Keyboard.FocusedElement) && ReferenceEquals(capture, Mouse.Captured)
                && rows.SelectMany(row => row.Elements).All(element => !element.IsLoaded
                    && PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null)
                && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path)))
                && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
                "Style removal, reapplication and cleanup preserve lifetimes without Application, presentation, input or compiler");
        }
        finally { foreach (var row in rows) row.Clear(); }
    }

    private sealed record ContextRow(StackPanel Host, Border Native, Border Compiled)
    {
        internal FrameworkElement[] Elements => [Host, Native, Compiled];
        internal static ContextRow Create(Style nativeStyle, Style compiledStyle)
        {
            var host = new StackPanel();
            var native = new Border { Style = nativeStyle };
            var compiled = new Border { Style = compiledStyle };
            host.Children.Add(native); host.Children.Add(compiled);
            return new(host, native, compiled);
        }
        internal bool Is(Model? model) => ReferenceEquals(Native.DataContext, model) && ReferenceEquals(Compiled.DataContext, model)
            && Equals(Native.Tag, model is null ? "no model" : model.Name) && Equals(Compiled.Tag, Native.Tag)
            && Native.Visibility == (model?.IsBusy == true ? Visibility.Visible : Visibility.Collapsed)
            && Compiled.Visibility == Native.Visibility;
        internal bool HasNoBindings() => new[] { Native, Compiled }.All(element =>
            BindingOperations.GetBindingBase(element, FrameworkElement.DataContextProperty) is null
            && BindingOperations.GetBindingBase(element, FrameworkElement.TagProperty) is null
            && BindingOperations.GetBindingBase(element, UIElement.VisibilityProperty) is null);
        internal void RemoveStyles() { Native.Style = null; Compiled.Style = null; }
        internal void Clear() { RemoveStyles(); Host.DataContext = null; Native.DataContext = null; Compiled.DataContext = null; }
    }
}

internal sealed class ContextParent : INotifyPropertyChanged
{
    private Model? child;
    public Model? Child { get => child; set { child = value; PropertyChanged?.Invoke(this, new(nameof(Child))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
