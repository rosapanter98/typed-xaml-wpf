using System.Reflection;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Wxsg.SolutionResources.FeatureLib;
using Wxsg.SolutionResources.SharedControlsLib;
using Wxsg.SolutionResources.SharedThemesLib;

namespace Wxsg.SolutionResources.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var application = new ProbeApplication();
        application.InitializeComponent();
        var view = new AppView();
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        var feature = Named<FeatureView>(view, "FeaturePanel");

        var dictionary = new ResourceDictionary
        {
            Source = new Uri("/Wxsg.SolutionResources.SharedThemesLib;component/Themes/Generic.xaml", UriKind.Relative)
        };

        var componentKey = new ComponentResourceKey(typeof(ThemeMarker), "ComponentAccent");
        CheckComponentAccent(dictionary[componentKey], "direct WPF component key");
        CheckComponentAccent(Named<Border>(view, "ComponentAccentSurface").Background, "style component resource");
        Require(Named<Border>(view, "EditorSurface").Padding == new Thickness(2, 4, 6, 8),
            "app-local resource keyed by a constant from FeatureLib");
        var layout = Named<Border>(view, "ComponentAccentSurface");
        Require(layout.Padding == new Thickness(4, 8, 4, 8), "pack dictionary thickness");
        Require(layout.CornerRadius == new CornerRadius(3), "pack dictionary corner radius");
        Require(Named<ColumnDefinition>(view, "LayoutColumn").Width == new GridLength(2, GridUnitType.Star), "pack dictionary grid length");
        CheckAccent(dictionary["SharedAccent"], "direct WPF pack URI");
        CheckAccent(Named<Border>(view, "AppSurface").Background, "App typed resource");
        CheckAccent(Named<Border>(feature, "FeatureSurface").Background, "FeatureLib typed resource");
        Require(Named<TextBlock>(view, "AppLabel").Text == "App compiled binding", "App binding through an internal FeatureLib member");
        Require(Named<TextBlock>(view, "AppFriendLabel").Text == "App friend binding", "App compiled binding to the internal FeatureLib model");
        Require(Named<TextBlock>(view, "AppStockFriendLabel").Text == "App friend binding", "App stock binding to the internal FeatureLib model");
        Require(Named<TextBlock>(feature, "FeatureLabel").Text == "FeatureLib compiled binding", "FeatureLib binding");
        Require(Equals(Named<Border>(feature, "SharedBadge").Tag, "Wxsg.SolutionResources.SharedThemesLib"),
            "SharedControlsLib's reference to SharedThemesLib");
        Require(Named<TextBlock>(feature, "SharedBadgeLabel").Text == "Shared controls caption",
            "FeatureLib binding to a control resolved through its shared XML namespace");

        CheckFramework(typeof(AppView), ".NETCoreApp,Version=v10.0");
        CheckFramework(feature.GetType(), ".NETCoreApp,Version=v10.0");
        CheckFramework(Named<SharedBadge>(feature, "SharedBadge").GetType(), ".NETCoreApp,Version=v8.0");
        CheckFramework(typeof(ThemeMarker), ".NETCoreApp,Version=v8.0");

        application.Shutdown();
        Console.WriteLine("Native solution resources: 19 runtime checks passed.");
    }

    private static T Named<T>(FrameworkElement owner, string name) where T : DependencyObject =>
        owner.FindName(name) as T ?? throw new InvalidOperationException("WPF did not load element " + name + ".");

    private static void CheckFramework(Type loadedType, string expected) =>
        Require(loadedType.Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName == expected,
            loadedType.Name + " assembly target framework " + expected);

    private static void CheckAccent(object? value, string source) =>
        Require(value is SolidColorBrush brush && brush.Color == Color.FromArgb(255, 43, 109, 168), source);

    private static void CheckComponentAccent(object? value, string source) =>
        Require(value is SolidColorBrush brush && brush.Color == Color.FromArgb(255, 170, 80, 48), source);

    private static void Require(bool condition, string source)
    {
        if (!condition) throw new InvalidOperationException("Unexpected result from " + source + ".");
    }
}

public sealed partial class ProbeApplication : Application { }

public sealed partial class AppView : UserControl
{
    public AppView()
    {
        InitializeComponent();
        DataContext = new AppModel();
    }
}

internal sealed class AppModel
{
    public string Label => FeatureModel.AppLabel;
    public FeatureModel Friend { get; } = new() { Label = "App friend binding" };
}
