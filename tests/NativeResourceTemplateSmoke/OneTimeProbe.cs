using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private static void RunOneTime()
    {
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        var controls = new List<TextBox>();
        var models = new List<OneTimeSignal>();
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var dictionary = (ResourceDictionary)Application.LoadComponent(new Uri(
                $"/{assembly.GetName().Name};component/OneTime.xaml", UriKind.Relative));
            var signalTemplate = (DataTemplate)dictionary["SignalOneTime"];
            var plainTemplate = (DataTemplate)dictionary["PlainOneTime"];
            var first = (TextBox)signalTemplate.LoadContent();
            var second = (TextBox)signalTemplate.LoadContent();
            var plain = (TextBox)plainTemplate.LoadContent();
            var live = (TextBox)((DataTemplate)dictionary["SignalOneWay"]).LoadContent();
            var nativeFirst = OneTimeOracle("Name");
            var nativeSecond = OneTimeOracle("Name");
            var nativePlain = OneTimeOracle("Child.Name");
            var nativeLive = OneTimeOracle("Name", BindingMode.OneWay);
            controls.AddRange([first, second, plain, live, nativeFirst, nativeSecond, nativePlain, nativeLive]);
            bool templateRoutes = dictionary.Count == 3 && signalTemplate.DataType == typeof(OneTimeSignal)
                && plainTemplate.DataType == typeof(OneTimeRoot)
                && BindingOperations.GetBinding(first, TextBox.TextProperty) is { Mode: BindingMode.OneTime }
                && BindingOperations.GetBinding(plain, TextBox.TextProperty) is { Mode: BindingMode.OneTime }
                && BindingOperations.GetBinding(live, TextBox.TextProperty) is { Mode: BindingMode.OneWay };

            var one = new OneTimeSignal { Name = "first snapshot" };
            var two = new OneTimeSignal { Name = "second snapshot" };
            models.AddRange([one, two]);
            var originalChild = new OneTimePlain { Name = "plain snapshot" };
            var originalRoot = new OneTimeRoot { Child = originalChild };
            first.DataContext = nativeFirst.DataContext = one;
            second.DataContext = nativeSecond.DataContext = two;
            plain.DataContext = nativePlain.DataContext = originalRoot;
            Pump();
            Check(templateRoutes && first.Text == nativeFirst.Text && first.Text == "first snapshot"
                && second.Text == nativeSecond.Text && second.Text == "second snapshot"
                && plain.Text == nativePlain.Text && plain.Text == "plain snapshot"
                && !typeof(INotifyPropertyChanged).IsAssignableFrom(typeof(OneTimeRoot))
                && !typeof(INotifyPropertyChanged).IsAssignableFrom(typeof(OneTimePlain)),
                "Typed OneTime routes snapshot signal and nested plain receivers; omitted Mode stays OneWay");

            one.Name = "ignored signal mutation";
            originalChild.Name = "ignored leaf mutation";
            originalRoot.Child = new OneTimePlain { Name = "ignored parent replacement" };
            Pump();
            Check(templateRoutes && first.Text == nativeFirst.Text && first.Text == "first snapshot"
                && plain.Text == nativePlain.Text && plain.Text == "plain snapshot"
                && second.Text == nativeSecond.Text && second.Text == "second snapshot"
                && one.SubscriberCount == 0 && two.SubscriberCount == 0,
                "OneTime ignores property and nested-parent mutations without subscribing to INPC");

            var replacement = new OneTimeSignal { Name = "replacement snapshot" };
            models.Add(replacement);
            var replacementRoot = new OneTimeRoot { Child = new() { Name = "replacement plain" } };
            first.DataContext = nativeFirst.DataContext = replacement;
            plain.DataContext = nativePlain.DataContext = replacementRoot;
            one.Name = "retired signal";
            originalRoot.Child!.Name = "retired plain";
            Pump();
            Check(first.Text == nativeFirst.Text && first.Text == "replacement snapshot"
                && plain.Text == nativePlain.Text && plain.Text == "replacement plain"
                && replacement.SubscriberCount == 0,
                "Compatible DataContext replacement takes a fresh snapshot and isolates retired sources");

            first.DataContext = nativeFirst.DataContext = null;
            plain.DataContext = nativePlain.DataContext = null;
            Pump();
            bool nullRoots = first.Text == nativeFirst.Text && first.Text == "unavailable"
                && plain.Text == nativePlain.Text && plain.Text == "unavailable";
            plain.DataContext = nativePlain.DataContext = new OneTimeRoot { Child = null };
            Pump();
            bool nullParent = plain.Text == nativePlain.Text && plain.Text == "unavailable";
            plain.DataContext = nativePlain.DataContext = new OneTimeRoot { Child = new() { Name = null } };
            first.DataContext = nativeFirst.DataContext = new OneTimeSignal { Name = null };
            Pump();
            bool nullLeaves = plain.Text == nativePlain.Text && plain.Text == "none"
                && first.Text == nativeFirst.Text && first.Text == "none";
            replacement.Name = "recovered snapshot";
            replacementRoot.Child!.Name = "recovered plain";
            first.DataContext = nativeFirst.DataContext = replacement;
            plain.DataContext = nativePlain.DataContext = replacementRoot;
            Pump();
            Check(nullRoots && nullParent && nullLeaves && first.Text == nativeFirst.Text
                && first.Text == "recovered snapshot" && plain.Text == nativePlain.Text && plain.Text == "recovered plain",
                "Null roots and parents use fallback, null leaves use TargetNullValue, and replacement recovers");

            var signalExpression = BindingOperations.GetBindingExpression(first, TextBox.TextProperty);
            var plainExpression = BindingOperations.GetBindingExpression(plain, TextBox.TextProperty);
            first.SetCurrentValue(TextBox.TextProperty, "local signal edit");
            nativeFirst.SetCurrentValue(TextBox.TextProperty, "local signal edit");
            plain.SetCurrentValue(TextBox.TextProperty, "local plain edit");
            nativePlain.SetCurrentValue(TextBox.TextProperty, "local plain edit");
            Pump();
            Check(first.Text == nativeFirst.Text && plain.Text == nativePlain.Text
                && replacement.Name == "recovered snapshot" && replacementRoot.Child!.Name == "recovered plain"
                && ReferenceEquals(signalExpression, BindingOperations.GetBindingExpression(first, TextBox.TextProperty))
                && ReferenceEquals(plainExpression, BindingOperations.GetBindingExpression(plain, TextBox.TextProperty)),
                "Local target edits retain the binding and never write either signal or plain model");

            live.DataContext = nativeLive.DataContext = replacement;
            Pump();
            bool liveInitial = live.Text == nativeLive.Text && live.Text == "recovered snapshot"
                && replacement.SubscriberCount > 0;
            replacement.Name = "OneWay changed";
            two.Name = "ignored second mutation";
            Pump();
            Check(liveInitial && live.Text == nativeLive.Text && live.Text == "OneWay changed"
                && first.Text == nativeFirst.Text && first.Text == "local signal edit"
                && second.Text == nativeSecond.Text && second.Text == "second snapshot"
                && !ReferenceEquals(first, second)
                && !ReferenceEquals(BindingOperations.GetBindingExpression(first, TextBox.TextProperty),
                    BindingOperations.GetBindingExpression(second, TextBox.TextProperty)),
                "Independent OneTime instances stay frozen while the default OneWay control subscribes and updates");

            foreach (var element in controls)
            {
                BindingOperations.ClearAllBindings(element);
                element.DataContext = null;
            }
            Pump();
            Check(models.All(model => model.SubscriberCount == 0)
                && controls.All(element => BindingOperations.GetBindingBase(element, TextBox.TextProperty) is null
                    && !element.IsLoaded && PresentationSource.FromVisual(element) is null
                    && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null)
                && Application.Current is null && ReferenceEquals(focus, Keyboard.FocusedElement)
                && ReferenceEquals(capture, Mouse.Captured)
                && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
                "OneTime and OneWay lifetimes clear without Application, presentation, input or runtime compiler");
        }
        finally
        {
            foreach (var element in controls)
            {
                BindingOperations.ClearAllBindings(element);
                element.DataContext = null;
            }
        }
    }

    private static TextBox OneTimeOracle(string path, BindingMode mode = BindingMode.OneTime)
    {
        var target = new TextBox();
        BindingOperations.SetBinding(target, TextBox.TextProperty,
            new Binding(path) { Mode = mode, FallbackValue = "unavailable", TargetNullValue = "none" });
        return target;
    }
}

internal sealed class OneTimeSignal : INotifyPropertyChanged
{
    private string? name;
    private PropertyChangedEventHandler? changed;
    public string? Name
    {
        get => name;
        set { name = value; changed?.Invoke(this, new(nameof(Name))); }
    }
    public int SubscriberCount => changed?.GetInvocationList().Length ?? 0;
    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => changed += value;
        remove => changed -= value;
    }
}

internal sealed record OneTimeRoot
{
    public OneTimePlain? Child { get; set; }
}

internal sealed class OneTimePlain
{
    public string? Name { get; set; }
}
