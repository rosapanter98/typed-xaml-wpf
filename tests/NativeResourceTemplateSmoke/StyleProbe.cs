using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private static void RunStyles()
    {
        var focus = Keyboard.FocusedElement;
        var capture = Mouse.Captured;
        var elements = new List<Border>();
        int loadedEvents = 0;
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var dictionary = (ResourceDictionary)Application.LoadComponent(new Uri(
                $"/{assembly.GetName().Name};component/Styles.xaml", UriKind.Relative));
            var nativeStyle = (Style)dictionary["NativeStatus"];
            var compiledStyle = (Style)dictionary["CompiledStatus"];
            var derivedStyle = (Style)dictionary["DerivedStatus"];
            var nativeCaption = (Style)dictionary["NativeCaption"];
            var compiledCaption = (Style)dictionary["CompiledCaption"];
            var accent = (SolidColorBrush)dictionary["StyleAccent"];
            Check(dictionary.Count == 6 && nativeStyle.TargetType == typeof(Border)
                && compiledStyle.TargetType == typeof(Border) && derivedStyle.TargetType == typeof(Border)
                && ReferenceEquals(derivedStyle.BasedOn, compiledStyle) && nativeStyle.Triggers.Count == 1
                && compiledStyle.Setters.OfType<Setter>().Single(setter => setter.Property == UIElement.VisibilityProperty)
                    .Value is MultiBinding { Mode: BindingMode.OneWay }
                && compiledCaption.Setters.OfType<Setter>().Single(setter => setter.Property == FrameworkElement.TagProperty)
                    .Value is MultiBinding { Mode: BindingMode.OneWay },
                "Native style BAML keeps direct typed setters, explicit TargetTypes and BasedOn identity");

            var nativeOne = new Border();
            var nativeTwo = new Border();
            var compiledOne = new Border();
            var compiledTwo = new Border();
            var derived = new Border();
            var nativeOther = new Border();
            var compiledOther = new Border();
            elements.AddRange([nativeOne, nativeTwo, compiledOne, compiledTwo, derived, nativeOther, compiledOther]);
            foreach (var element in elements) element.Loaded += (_, _) => loadedEvents++;
            nativeOne.Style = nativeTwo.Style = nativeStyle;
            compiledOne.Style = compiledTwo.Style = compiledStyle;
            derived.Style = derivedStyle;
            nativeOther.Style = nativeCaption;
            compiledOther.Style = compiledCaption;
            var one = new Model { IsBusy = false };
            var two = new Model { IsBusy = true };
            var other = new OtherModel();
            nativeOne.DataContext = compiledOne.DataContext = derived.DataContext = one;
            nativeTwo.DataContext = compiledTwo.DataContext = two;
            nativeOther.DataContext = compiledOther.DataContext = other;
            Pump();
            var originalExpression = BindingOperations.GetMultiBindingExpression(compiledOne, UIElement.VisibilityProperty);
            Check(nativeOne.Visibility == compiledOne.Visibility && compiledOne.Visibility == Visibility.Collapsed
                && nativeTwo.Visibility == compiledTwo.Visibility && compiledTwo.Visibility == Visibility.Visible
                && derived.Visibility == Visibility.Collapsed && derived.BorderThickness == new Thickness(2)
                && new[] { nativeOne, nativeTwo, compiledOne, compiledTwo, derived }.All(element =>
                    ReferenceEquals(element.Background, accent) && element.Padding == new Thickness(3)
                    && Equals(element.Tag, "status literal"))
                && ReferenceEquals(compiledOne.Style, compiledTwo.Style) && compiledStyle.IsSealed
                && originalExpression is not null && !ReferenceEquals(originalExpression,
                    BindingOperations.GetMultiBindingExpression(compiledTwo, UIElement.VisibilityProperty))
                && Equals(compiledOther.Tag, nativeOther.Tag) && Equals(compiledOther.Tag, "other"),
                "Shared styles create independent targets and preserve literal, brush and derived-style values");

            one.IsBusy = true;
            two.IsBusy = false;
            other.Caption = "other changed";
            Pump();
            Check(nativeOne.Visibility == compiledOne.Visibility && compiledOne.Visibility == Visibility.Visible
                && derived.Visibility == Visibility.Visible && nativeTwo.Visibility == compiledTwo.Visibility
                && compiledTwo.Visibility == Visibility.Collapsed && Equals(compiledOther.Tag, nativeOther.Tag)
                && Equals(compiledOther.Tag, "other changed"),
                "Model notifications update only their own status and independently typed caption styles");

            var replacement = new Model { IsBusy = false };
            var otherReplacement = new OtherModel { Caption = "replacement caption" };
            nativeOne.DataContext = compiledOne.DataContext = derived.DataContext = replacement;
            nativeOther.DataContext = compiledOther.DataContext = otherReplacement;
            one.IsBusy = false;
            Pump();
            one.IsBusy = true;
            other.Caption = "retired caption";
            Pump();
            bool retiredIgnored = nativeOne.Visibility == compiledOne.Visibility
                && compiledOne.Visibility == Visibility.Collapsed && derived.Visibility == Visibility.Collapsed
                && Equals(compiledOther.Tag, nativeOther.Tag) && Equals(compiledOther.Tag, "replacement caption");
            replacement.IsBusy = true;
            otherReplacement.Caption = "replacement notified";
            Pump();
            Check(retiredIgnored && nativeOne.Visibility == compiledOne.Visibility
                && compiledOne.Visibility == Visibility.Visible && derived.Visibility == Visibility.Visible
                && nativeTwo.Visibility == compiledTwo.Visibility && compiledTwo.Visibility == Visibility.Collapsed
                && Equals(compiledOther.Tag, nativeOther.Tag) && Equals(compiledOther.Tag, "replacement notified"),
                "Context replacement detaches retired sources and listens to each compatible replacement");

            nativeOne.DataContext = compiledOne.DataContext = derived.DataContext = null;
            nativeOther.DataContext = compiledOther.DataContext = null;
            Pump();
            Check(nativeOne.Visibility == Visibility.Collapsed && compiledOne.Visibility == Visibility.Collapsed
                && derived.Visibility == Visibility.Collapsed && Equals(nativeOther.Tag, "no other")
                && Equals(compiledOther.Tag, nativeOther.Tag) && compiledTwo.Visibility == Visibility.Collapsed,
                "Null contexts preserve the stock collapsed style default and explicit compiled fallbacks");

            var duck = new { IsBusy = true, Caption = "duck caption" };
            nativeOne.DataContext = compiledOne.DataContext = derived.DataContext = duck;
            nativeOther.DataContext = compiledOther.DataContext = duck;
            Pump();
            Check(nativeOne.Visibility == Visibility.Visible && compiledOne.Visibility == Visibility.Collapsed
                && derived.Visibility == Visibility.Collapsed && Equals(nativeOther.Tag, "duck caption")
                && Equals(compiledOther.Tag, "no other"),
                "Ordinary bindings accept duck properties while each typed style enforces its declared model");

            replacement.IsBusy = false;
            otherReplacement.Caption = "caption recovered";
            nativeOne.DataContext = compiledOne.DataContext = derived.DataContext = replacement;
            nativeOther.DataContext = compiledOther.DataContext = otherReplacement;
            Pump();
            bool recoveredFalse = nativeOne.Visibility == compiledOne.Visibility
                && compiledOne.Visibility == Visibility.Collapsed && derived.Visibility == Visibility.Collapsed;
            replacement.IsBusy = true;
            Pump();
            Check(recoveredFalse && nativeOne.Visibility == compiledOne.Visibility
                && compiledOne.Visibility == Visibility.Visible && derived.Visibility == Visibility.Visible
                && compiledTwo.Visibility == Visibility.Collapsed && Equals(nativeOther.Tag, compiledOther.Tag)
                && Equals(compiledOther.Tag, "caption recovered"),
                "Compatible roots recover native parity and remain reactive after null and wrong-root fallbacks");

            foreach (var element in elements) element.Style = null;
            Pump();
            replacement.IsBusy = false;
            two.IsBusy = true;
            otherReplacement.Caption = "changed without style";
            Pump();
            Check(elements.All(element => element.Visibility == Visibility.Visible && element.Tag is null
                    && element.Background is null && element.Padding == new Thickness(0)
                    && element.ReadLocalValue(UIElement.VisibilityProperty) == DependencyProperty.UnsetValue
                    && element.ReadLocalValue(FrameworkElement.TagProperty) == DependencyProperty.UnsetValue
                    && BindingOperations.GetBindingBase(element, UIElement.VisibilityProperty) is null
                    && BindingOperations.GetBindingBase(element, FrameworkElement.TagProperty) is null),
                "Removing styles retires their bindings and values without ClearAllBindings masking the lifetime");

            nativeOne.Style = nativeTwo.Style = nativeStyle;
            compiledOne.Style = compiledTwo.Style = compiledStyle;
            derived.Style = derivedStyle;
            nativeOther.Style = nativeCaption;
            compiledOther.Style = compiledCaption;
            Pump();
            Check(nativeOne.Visibility == compiledOne.Visibility && compiledOne.Visibility == Visibility.Collapsed
                && nativeTwo.Visibility == compiledTwo.Visibility && compiledTwo.Visibility == Visibility.Visible
                && derived.Visibility == Visibility.Collapsed && derived.BorderThickness == new Thickness(2)
                && ReferenceEquals(derived.Style?.BasedOn, compiledStyle)
                && elements.All(element => ReferenceEquals(element.Background, accent))
                && Equals(compiledOther.Tag, nativeOther.Tag) && Equals(compiledOther.Tag, "changed without style")
                && BindingOperations.GetMultiBindingExpression(compiledOne, UIElement.VisibilityProperty) is { } restored
                && !ReferenceEquals(originalExpression, restored),
                "Reattaching the same styles creates fresh bindings using current contexts and shared resources");

            foreach (var element in elements)
            {
                element.Style = null;
                element.DataContext = null;
            }
            Pump();
            Check(Application.Current is null && loadedEvents == 0 && ReferenceEquals(focus, Keyboard.FocusedElement)
                && ReferenceEquals(capture, Mouse.Captured) && elements.All(element =>
                    element.Style is null && element.DataContext is null && !element.IsLoaded
                    && PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin
                    && Window.GetWindow(element) is null && element.Visibility == Visibility.Visible
                    && BindingOperations.GetBindingBase(element, UIElement.VisibilityProperty) is null
                    && BindingOperations.GetBindingBase(element, FrameworkElement.TagProperty) is null)
                && !Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path)))
                && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
                "Style lifetimes clear without Application, Window, Loaded, input or runtime compiler");
        }
        finally
        {
            foreach (var element in elements)
            {
                element.Style = null;
                element.DataContext = null;
            }
        }
    }
}
