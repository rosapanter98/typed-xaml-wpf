using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Wxsg.NativePackageSmoke;

public partial class RoadmapView : UserControl
{
    public RoadmapView() => InitializeComponent();
}

internal static partial class Program
{
    private static void RunRoadmapBindings()
    {
        var typed = new RoadmapSmokeModel { Name = "initial", Meters = 12 };
        var stock = new RoadmapSmokeModel { Meters = 12 };
        var view = new RoadmapView { DataContext = typed };
        view.StockDistance.DataContext = stock;
        Pump();

        Require(HasBaml("roadmapview.baml") && view.Snapshot.Text == "initial" &&
                view.Live.Text == "initial" && view.StockLive.Text == "initial" &&
                view.TypedDistance.Text == "12 m" && view.StockDistance.Text == "12 m",
            "The package must load the roadmap view from BAML and read its typed and stock values.");

        ClickRecord();
        Require(!view.RecordName.IsEnabled && typed.LastRecordedName is null &&
                view.TypedVisibility.Visibility == Visibility.Collapsed &&
                view.StockVisibility.Visibility == Visibility.Collapsed,
            "The guard must suppress an explicitly raised click and both visibility bindings must be collapsed.");

        typed.Name = "updated";
        typed.CanRun = true;
        typed.Meters = stock.Meters = 24;
        Pump();
        Require(view.Snapshot.Text == "initial" && view.Live.Text == "updated" && view.StockLive.Text == "updated" &&
                view.TypedDistance.Text == "24 m" && view.StockDistance.Text == "24 m",
            "The scoped OneTime value must stay fixed while live reads and distance formatting observe changes.");

        ClickRecord();
        Require(view.RecordName.IsEnabled && typed.LastRecordedName == "updated" &&
                view.TypedVisibility.Visibility == Visibility.Visible &&
                view.StockVisibility.Visibility == Visibility.Visible,
            "WPF must enable the event, call the model with the current argument, and show both matched controls.");

        EditDistance("36 m");
        Require(typed.Meters == 36 && stock.Meters == 36,
            "BindBack and the stock converter must write the same edited value.");
        EditDistance("invalid");
        Require(typed.Meters == 36 && stock.Meters == 36 &&
                Validation.GetHasError(view.TypedDistance) && Validation.GetHasError(view.StockDistance),
            "A parsing failure must raise WPF validation and preserve both source values.");
        EditDistance("48 m");
        Require(typed.Meters == 48 && stock.Meters == 48 &&
                !Validation.GetHasError(view.TypedDistance) && !Validation.GetHasError(view.StockDistance),
            "A corrected edit must clear both errors and update both source values.");

        var replacement = new RoadmapSmokeModel { Name = "replacement", Meters = 60 };
        view.DataContext = replacement;
        Pump();
        ClickRecord();
        view.TypedDistance.SetCurrentValue(TextBox.TextProperty, "72 m");
        Pump();
        Require(view.Snapshot.Text == "replacement" && view.Live.Text == "replacement" &&
                view.TypedVisibility.Visibility == Visibility.Collapsed &&
                view.StockVisibility.Visibility == Visibility.Collapsed && !view.RecordName.IsEnabled &&
                replacement.LastRecordedName is null && replacement.Meters == 72 && typed.Meters == 48 &&
                PresentationSource.FromVisual(view) is null && !view.IsKeyboardFocusWithin,
            "A new DataContext must reset the snapshot and guard and receive subsequent edits without presenting a window.");

        void ClickRecord()
        {
            view.RecordName.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, view.RecordName));
            Pump();
        }

        void EditDistance(string value)
        {
            view.TypedDistance.SetCurrentValue(TextBox.TextProperty, value);
            view.StockDistance.SetCurrentValue(TextBox.TextProperty, value);
            Pump();
        }

        static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}

public sealed class RoadmapSmokeModel : INotifyPropertyChanged
{
    private string name = "";
    private bool canRun;
    private int meters;

    public string Name
    {
        get => name;
        set
        {
            name = value;
            Changed();
        }
    }

    public bool CanRun
    {
        get => canRun;
        set
        {
            canRun = value;
            Changed();
        }
    }

    public int Meters
    {
        get => meters;
        set
        {
            meters = value;
            Changed();
        }
    }

    public string? LastRecordedName { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Record(string currentName) => LastRecordedName = currentName;

    public string FormatDistance(int value) => RoadmapDistance.Format(value);

    public int ParseDistance(string text) => RoadmapDistance.Parse(text);

    private void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class RoadmapDistanceConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        RoadmapDistance.Format((int)value);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        try
        {
            return RoadmapDistance.Parse((string)value);
        }
        catch (FormatException)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}

internal static class RoadmapDistance
{
    internal static string Format(int value) => value.ToString(CultureInfo.InvariantCulture) + " m";

    internal static int Parse(string value)
    {
        var number = value.EndsWith(" m", StringComparison.Ordinal) ? value[..^2] : value;
        return int.Parse(number, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }
}
