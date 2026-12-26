using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

internal sealed class HeadlessWindow : IDisposable
{
    private readonly HwndSource host;

    internal HeadlessWindow(FrameworkElement root, int width, int height)
    {
        // Create a hidden top-level HWND so WPF attaches a presentation source
        // and runs normal loading and template behavior without activation.
        var parameters = new HwndSourceParameters("Equipment checkout offscreen verification")
        {
            Width = width,
            Height = height,
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x08000080
        };
        host = new HwndSource(parameters) { RootVisual = root };
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        Pump();
    }

    internal static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    internal static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var descendant in Descendants<T>(child))
                yield return descendant;
        }
    }

    public void Dispose()
    {
        host.RootVisual = null;
        host.Dispose();
        Pump();
    }
}
