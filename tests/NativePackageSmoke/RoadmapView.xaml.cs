using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Wxsg.NativePackageSmoke;

public partial class RoadmapView : UserControl
{
    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(RoadmapView), new PropertyMetadata(""));

    public RoadmapView() => InitializeComponent();

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }
}

internal static partial class Program
{
    private static void RunRoadmapBindings()
    {
        var typed = new RoadmapSmokeModel { Name = "initial", Meters = 12 };
        var stock = new RoadmapSmokeModel { Meters = 12 };
        var initialDetailsCount = RoadmapDetailsText.Constructions;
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
        view.DeferredInfo.ApplyTemplate();
        Require(view.DeferredInfo.Template is null && view.DeferredInfo.Visibility == Visibility.Collapsed &&
                RoadmapDetailsText.Constructions == initialDetailsCount,
            "A false load guard must leave the template unconstructed.");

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
        var details = RealizeDetails();
        Require(details is { Text: "updated", Foreground: SolidColorBrush foreground } &&
                foreground.Color == Colors.Crimson &&
                view.DeferredInfo.Visibility == Visibility.Visible && view.DeferredInfo.Margin == new Thickness(3) &&
                view.FindName("Details") is null && RoadmapDetailsText.Constructions == initialDetailsCount + 1,
            "Loading must create one template root with the host's resource, data context and template namescope.");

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
        view.DeferredInfo.ApplyTemplate();
        Require(view.DeferredInfo.Template is null && view.DeferredInfo.Visibility == Visibility.Collapsed &&
                VisualTreeHelper.GetChildrenCount(view.DeferredInfo) == 0 &&
                RoadmapDetailsText.Constructions == initialDetailsCount + 1,
            "Replacing the model with a false load guard must remove the old subtree.");
        replacement.CanRun = true;
        Pump();
        var freshDetails = RealizeDetails();
        Require(freshDetails is { Text: "replacement" } && !ReferenceEquals(details, freshDetails) &&
                RoadmapDetailsText.Constructions == initialDetailsCount + 2,
            "Reloading must create a fresh subtree with the replacement data context.");

        VerifyControlFlow(view, replacement);
        VerifyOwningControl();
        RunTypedTemplateBindings(view);
        RunDeclarativeTriggers(view);
        RunTypedStateMatches(view);
        RunTypedShortcuts(view);
        RunTypedCommandSources(view);
        RunTypedFocus(view);
        RunGuardedEventCalls(view);

        static void VerifyControlFlow(RoadmapView view, RoadmapSmokeModel model)
        {
            var host = (ContentControl)view.MountPoint.Children[0];
            var first = Realize();
            Require(first.Text == model.Name && Grid.GetRow(host) == 1,
                "The implicit mount must keep the parent's row and data context.");
            model.CanRun = false;
            Pump();
            Require(host.Template is null && view.Conditional.Template is null &&
                    VisualTreeHelper.GetChildrenCount(host) == 0 && VisualTreeHelper.GetChildrenCount(view.Conditional) == 0,
                "Both conditional forms must detach their visual trees.");
            model.CanRun = true;
            Pump();
            Require(!ReferenceEquals(first, Realize()), "Mounting must create a new visual tree.");

            var row = new RoadmapSmokeModel { Name = "repeated" };
            model.Entries.Add(row);
            Pump();
            Require(view.Repeated.Items.Count == 1 && ReferenceEquals(view.Repeated.Items[0], row),
                "A repeated view must observe collection inserts.");
            view.Repeated.Measure(new Size(300, 200));
            view.Repeated.Arrange(new Rect(0, 0, 300, 200));
            view.Repeated.UpdateLayout();
            Pump();
            var presenter = (ContentPresenter)view.Repeated.ItemContainerGenerator.ContainerFromIndex(0);
            var label = (TextBlock)VisualTreeHelper.GetChild(presenter, 0);
            Require(label.Text == "repeated", "An item template reads its own row.");
            row.Name = "changed";
            Pump();
            Require(label.Text == "changed", "An item template must observe its row.");
            model.Entries.Clear();
            Pump();
            Require(view.Repeated.Items.Count == 0, "A repeated view must observe collection removal.");

            TextBlock Realize()
            {
                host.ApplyTemplate();
                view.Conditional.ApplyTemplate();
                Pump();
                var label = (TextBlock)VisualTreeHelper.GetChild(view.Conditional, 0);
                var nested = (TextBlock)((Border)VisualTreeHelper.GetChild(host, 0)).Child;
                Require(label.Text == model.Name && nested.Text == model.Name,
                    "Conditional templates must share the containing scope.");
                return label;
            }
        }

        void VerifyOwningControl()
        {
            var nested = new RoadmapView { Caption = "nested caption" };
            view.Caption = "outer caption";
            SetStockCaptionBinding(view);
            SetStockCaptionBinding(nested);
            Pump();
            Require(view.Name.Length == 0 && nested.Name.Length == 0 &&
                    view.OwnedCaption.Text == "outer caption" && view.StockCaption.Text == view.OwnedCaption.Text &&
                    nested.OwnedCaption.Text == "nested caption" && nested.StockCaption.Text == nested.OwnedCaption.Text,
                "Each unnamed view must bind to its own caption as an explicit stock source would.");

            view.RoadmapPanel.Children.Add(nested);
            Pump();
            Require(ReferenceEquals(nested.DataContext, replacement) && nested.Live.Text == "replacement",
                "An owning-view binding must leave the nested view's inherited data context available.");

            var nestedModel = new RoadmapSmokeModel { Name = "nested model" };
            nested.DataContext = nestedModel;
            nested.Caption = "updated nested caption";
            view.Caption = "updated outer caption";
            Pump();
            Require(nested.Live.Text == "nested model" && view.Live.Text == "replacement" &&
                    view.OwnedCaption.Text == "updated outer caption" && view.StockCaption.Text == view.OwnedCaption.Text &&
                    nested.OwnedCaption.Text == "updated nested caption" && nested.StockCaption.Text == nested.OwnedCaption.Text,
                "Caption updates and data context bindings must remain independent for both view instances.");

            foreach (var editor in new[] { view.OwnedCaption, view.StockCaption })
            {
                view.RoadmapPanel.Children.Remove(editor);
                nested.RoadmapPanel.Children.Add(editor);
            }

            Pump();
            Require(ReferenceEquals(view.OwnedCaption.DataContext, nestedModel) &&
                    view.OwnedCaption.Text == "updated outer caption" && view.StockCaption.Text == view.OwnedCaption.Text,
                "Moving a child below a same-class view must keep its authored owner and inherit the new data context.");

            view.OwnedCaption.SetCurrentValue(TextBox.TextProperty, "edited outer caption");
            nested.OwnedCaption.SetCurrentValue(TextBox.TextProperty, "edited nested caption");
            Pump();
            Require(view.Caption == "edited outer caption" && view.StockCaption.Text == view.Caption &&
                    nested.Caption == "edited nested caption" && nested.StockCaption.Text == nested.Caption,
                "Both typed edits must write to their original owning view and update the stock bindings.");

            nested.StockCaption.SetCurrentValue(TextBox.TextProperty, "stock edit");
            Pump();
            Require(nested.Caption == "stock edit" && nested.OwnedCaption.Text == "stock edit" &&
                    view.Caption == "edited outer caption" && PresentationSource.FromVisual(nested) is null &&
                    !nested.IsKeyboardFocusWithin,
                "A stock edit must refresh the matching typed editor while both controls stay detached.");
        }

        static void SetStockCaptionBinding(RoadmapView owner)
        {
            owner.StockCaption.SetBinding(TextBox.TextProperty, new Binding(nameof(RoadmapView.Caption))
            {
                Source = owner,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
        }

        RoadmapDetailsText? RealizeDetails()
        {
            view.DeferredInfo.ApplyTemplate();
            Pump();
            return view.DeferredInfo.Template?.FindName("Details", view.DeferredInfo) as RoadmapDetailsText;
        }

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

public sealed class RoadmapDetailsText : TextBlock
{
    public RoadmapDetailsText() => Constructions++;

    internal static int Constructions { get; private set; }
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

    public System.Collections.ObjectModel.ObservableCollection<RoadmapSmokeModel> Entries { get; } = new();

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
