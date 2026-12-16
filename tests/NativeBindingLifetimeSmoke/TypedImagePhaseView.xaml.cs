using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

public partial class TypedImagePhaseView : UserControl
{
    public TypedImagePhaseView() => InitializeComponent();

    public sealed class PhotoRow : INotifyPropertyChanged
    {
        public ImageSource Picture { get; private set; } = new DrawingImage();
        public int Reads { get; private set; }
        public ImageSource Thumbnail
        {
            get { Reads++; return Picture; }
        }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Replace()
        {
            Picture = new DrawingImage();
            PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
        }
    }

    internal static void Verify()
    {
        var first = new PhotoRow();
        var view = new TypedImagePhaseView { DataContext = first };
        using var host = new HwndSource(new HwndSourceParameters("Deferred image")
        {
            Width = 64, Height = 64, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = view };
        view.Measure(new Size(64, 64));
        view.Arrange(new Rect(0, 0, 64, 64));
        view.UpdateLayout();
        Pump(DispatcherPriority.Loaded);
        Check(view.Photo.IsLoaded && first.Reads == 0 && view.Photo.Source == null, "No fetch before the background turn.");
        Pump();
        Check(first.Reads > 0 && view.Photo.Source == first.Picture, "First visible row image.");
        first.Replace();
        Pump();
        Check(view.Photo.Source == first.Picture, "Property changes must update the current row.");

        var transient = new PhotoRow();
        var current = new PhotoRow();
        view.DataContext = transient;
        view.DataContext = current;
        Check(view.Photo.Source == null && current.Reads == 0, "Recycling must immediately clear the old picture.");
        Pump();
        Check(transient.Reads == 0 && current.Reads > 0 && view.Photo.Source == current.Picture,
            "Only the last assignment in a burst should fetch an image.");
        first.Replace();
        Pump();
        Check(view.Photo.Source == current.Picture, "Changes to the retired row cannot replace the current image.");

        view.DataContext = BindingOperations.DisconnectedSource;
        Pump();
        Check(view.Photo.Source == null, "Disconnected containers cannot show a retained thumbnail.");
        view.DataContext = transient;
        host.RootVisual = null;
        Pump();
        Check(transient.Reads == 0 && !BindingOperations.IsDataBound(view.Photo, Image.SourceProperty),
            "Unloading must cancel pending work and release the source.");
        host.RootVisual = view;
        Pump();
        Check(transient.Reads > 0 && view.Photo.Source == transient.Picture, "Reload installs the current binding.");
    }

    private static void Check(bool result, string reason)
    {
        if (!result) throw new InvalidOperationException(reason);
    }

    private static void Pump(DispatcherPriority priority = DispatcherPriority.ContextIdle) =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, priority);
}
