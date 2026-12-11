using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunTypedTemplateBindings(RoadmapView view)
    {
        var inline = view.InlineTemplateOwner;
        inline.Caption = "inline";
        inline.DataContext = new { Caption = "ambient" };
        inline.ApplyTemplate();
        Pump();
        var inlineEditor = Find<TextBox>(inline, "InlineEditor");
        Require(inlineEditor.Text == "inline" &&
                BindingOperations.GetBinding(inlineEditor, TextBox.TextProperty)?.RelativeSource?.Mode ==
                RelativeSourceMode.TemplatedParent, "An inline template must resolve its own parent.");
        inlineEditor.SetCurrentValue(TextBox.TextProperty, "inline edit");
        Pump();
        Require(inline.Caption == "inline edit", "Inline two-way binding must update the templated parent.");

        var templateStyle = (Style)view.FindResource("RoadmapTypedTemplateStyle");
        var firstDetails = new RoadmapTemplateDetails { Name = "first", Distance = 12 };
        var secondDetails = new RoadmapTemplateDetails { Name = "second", Distance = 24 };
        var first = new RoadmapTemplateHost { Caption = "A", Details = firstDetails, Style = templateStyle };
        var second = new RoadmapTemplateHost { Caption = "B", Details = secondDetails, Style = templateStyle };
        view.RoadmapPanel.Children.Add(first);
        view.RoadmapPanel.Children.Add(second);
        first.ApplyTemplate();
        second.ApplyTemplate();
        Pump();

        var editor = Find<TextBox>(first, "NestedEditor");
        var stock = Find<TextBlock>(first, "StockName");
        var converted = Find<TextBlock>(first, "Converted");
        var summary = Find<TextBlock>(first, "Summary");
        var secondEditor = Find<TextBox>(second, "NestedEditor");
        var secondSummary = Find<TextBlock>(second, "Summary");
        Require(HasBaml("roadmaptemplates.baml") && ReferenceEquals(first.Template, second.Template) &&
                editor.Text == "first" && stock.Text == "first" && secondEditor.Text == "second" &&
                converted.Text == "12 m" && summary.Text == "Waiting" && secondSummary.Text == "Waiting",
            "Classless template parts must reflect separate owners and match normal WPF paths.");

        editor.SetCurrentValue(TextBox.TextProperty, "edited");
        firstDetails.Distance = 18;
        first.IsReady = true;
        firstDetails.Items.Add("entry");
        first.Caption = "updated ";
        Pump();
        Require(firstDetails.Name == "edited" && stock.Text == "edited" && secondDetails.Name == "second" &&
                converted.Text == "18 m" && summary.Text == "updated 1" && secondSummary.Text == "Waiting",
            "Edits, dependency-property changes and nested observers must stay with their own instance.");
        // No ViewModel notification was raised when the collection count changed.
        firstDetails.Items.Add("another");
        Pump();
        Require(summary.Text == "updated 2", "A template expression must observe collection changes on its own parent.");

        first.Details = null;
        Pump();
        Require(summary.Text == "Unavailable", "An unresolved template expression must use its fallback.");
        first.Details = new RoadmapTemplateDetails { Name = "replacement", Distance = 3 };
        firstDetails.Name = "stale";
        firstDetails.Items.Add("stale");
        Pump();
        Require(summary.Text == "updated 0" && editor.Text == "replacement" && stock.Text == "replacement" &&
                converted.Text == "3 m" && PresentationSource.FromVisual(first) is null && !first.IsKeyboardFocusWithin,
            "Replacing the owner's nested value must move observation while the test stays detached.");

        static T Find<T>(RoadmapTemplateHost owner, string name) where T : FrameworkElement =>
            owner.Template?.FindName(name, owner) as T ?? throw new InvalidOperationException("Missing template part " + name + ".");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

public sealed class RoadmapTemplateHost : Control
{
    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(RoadmapTemplateHost), new PropertyMetadata(""));
    public static readonly DependencyProperty DetailsProperty =
        DependencyProperty.Register(nameof(Details), typeof(RoadmapTemplateDetails), typeof(RoadmapTemplateHost));
    public static readonly DependencyProperty IsReadyProperty =
        DependencyProperty.Register(nameof(IsReady), typeof(bool), typeof(RoadmapTemplateHost));

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public RoadmapTemplateDetails? Details
    {
        get => (RoadmapTemplateDetails?)GetValue(DetailsProperty);
        set => SetValue(DetailsProperty, value);
    }

    public bool IsReady
    {
        get => (bool)GetValue(IsReadyProperty);
        set => SetValue(IsReadyProperty, value);
    }
}

public sealed class RoadmapTemplateDetails : INotifyPropertyChanged
{
    private string name = "";
    private int distance;

    public string Name
    {
        get => name;
        set
        {
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public int Distance
    {
        get => distance;
        set
        {
            distance = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Distance)));
        }
    }

    public ObservableCollection<string> Items { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
}
