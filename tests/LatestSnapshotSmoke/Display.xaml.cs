using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TypedXaml.Wpf.Controls;

namespace LatestSnapshotSmoke;

public sealed record Reading(int Id, string Channel, string Value, bool Alert)
{
    public static Reading Create(int id) => new(id, "Sensor " + id, "Value " + (id * 7), (id & 1) != 0);
}

public sealed class Dashboard(LatestSnapshot<Reading> feed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public LatestSnapshot<Reading> Feed
    {
        get => feed;
        set
        {
            feed = value;
            PropertyChanged?.Invoke(this, new(nameof(Feed)));
        }
    }
}

public partial class ScopedDisplay : UserControl
{
    public ScopedDisplay() => InitializeComponent();

    internal void VerifyNestedDispatch()
    {
        using var feed = new LatestSnapshot<Reading>(Reading.Create(0));
        DataContext = new Dashboard(feed);
        using var host = new HwndSource(new HwndSourceParameters("Snapshot scope") { WindowStyle = 0, Width = 230, Height = 90 })
            { RootVisual = this };
        UpdateLayout();
        Program.Drain();
        Program.Check(!BindingOperations.IsDataBound(Channel, TextBlock.TextProperty) &&
            !BindingOperations.IsDataBound(Value, TextBlock.TextProperty), "Snapshot labels fell back to WPF.");
        var change = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        var nested = false;
        change.AddValueChanged(Channel, Pump);
        try
        {
            feed.Publish(Reading.Create(1));
            Program.Drain();
            Program.Drain();
            Program.Check(nested && feed.Revision == 2 && Channel.Text == feed.Current.Channel &&
                Value.Text == feed.Current.Value && Channel.Opacity == 1, "A scoped display did not finish the latest snapshot.");
        }
        finally { change.RemoveValueChanged(Channel, Pump); }

        void Pump(object? sender, EventArgs args)
        {
            if (nested) return;
            nested = true;
            feed.Publish(Reading.Create(2));
            Program.Drain();
            Program.Check(feed.Revision == 1 && Channel.Text == feed.Current.Channel,
                "A nested WPF callback advanced the snapshot during a label update.");
        }
    }
}

public partial class Display : UserControl
{
    public Display() => InitializeComponent();

    internal HwndSource Attach(object source, bool stock)
    {
        if (stock)
        {
            Surface.ContentTemplate = (DataTemplate)Resources["Stock"];
            Surface.SetBinding(ContentPresenter.ContentProperty, new Binding("Current") { Source = source });
        }
        else DataContext = new Dashboard((LatestSnapshot<Reading>)source);
        var host = new HwndSource(new HwndSourceParameters("Telemetry") { WindowStyle = 0, Width = 230, Height = 90 })
            { RootVisual = this };
        UpdateLayout();
        Program.Drain();
        var template = Surface.ContentTemplate;
        Label = (TextBlock)template.FindName("Channel", Surface);
        Value = (TextBlock)template.FindName("Value", Surface);
        Program.Check(BindingOperations.IsDataBound(Label, TextBlock.TextProperty) == stock &&
            BindingOperations.IsDataBound(Value, TextBlock.TextProperty) == stock, "Unexpected display engine.");
        return host;
    }

    private TextBlock Label { get; set; } = null!;
    private TextBlock Value { get; set; } = null!;

    internal bool Matches(Reading reading) =>
        ReferenceEquals(Surface.Content, reading) && Label.Text == reading.Channel &&
        Value.Text == reading.Value && Label.Opacity == (reading.Alert ? 0.5 : 1);

    internal void VerifyRendered(Reading reading)
    {
        UpdateLayout();
        Program.Check(Matches(reading) && Label.IsArrangeValid && Value.IsArrangeValid && Label.ActualWidth > 0,
            "Text, trigger or layout does not match the final frame.");
        var image = new RenderTargetBitmap(230, 90, 96, 96, PixelFormats.Pbgra32);
        image.Render(this);
        var pixels = new int[230 * 90];
        image.CopyPixels(pixels, 230 * 4, 0);
        Program.Check(pixels.Any(pixel => pixel != 0), "The hidden display did not render.");
    }
}
