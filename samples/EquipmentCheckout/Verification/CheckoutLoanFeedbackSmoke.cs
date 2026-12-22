using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

public partial class CompiledLoanFeedbackProbe : UserControl
{
    public CompiledLoanFeedbackProbe() => InitializeComponent();
}

internal static class CheckoutLoanFeedbackSmoke
{
    internal static void Run(string output)
    {
        const int width = 360, height = 200;
        var draft = new ButtonCallDraft { CanSave = true };
        var view = new CompiledLoanFeedbackProbe { DataContext = draft };
        view.Queue.Items.Add("Survey kit  ·  SK-008");
        using var host = new HeadlessWindow(view, width, height);
        CheckOverlay<TextBlock>(view.Queue, visible: false);
        CheckOverlay<ProgressBar>(view.Save, visible: false);
        CheckOverlay<ProgressBar>(view.Relay, visible: false);
        AppSmoke.Capture(view, Path.Combine(output, "feedback-before.png"), width, height);

        view.Queue.Items.Clear();
        view.Save.Command.Execute(null);
        CheckOverlay<ProgressBar>(view.Save, visible: true);
        CheckOverlay<ProgressBar>(view.Relay, visible: false);
        view.Relay.Command.Execute(null);
        var message = CheckOverlay<TextBlock>(view.Queue, visible: true);
        var progress = CheckOverlay<ProgressBar>(view.Relay, visible: true);
        if (message.Text != "No outstanding loans" || !progress.IsIndeterminate ||
            view.Save.Content as string != "Save returns" || draft.SaveCount != 2)
            throw new InvalidOperationException("The empty queue or independent command indicators changed the checkout controls.");
        AppSmoke.Capture(view, Path.Combine(output, "feedback-after.png"), width, height);

        draft.SaveFinished.SetResult();
        view.Queue.Items.Add("Hydrophone  ·  HY-012");
        CheckOverlay<TextBlock>(view.Queue, visible: false);
        CheckOverlay<ProgressBar>(view.Save, visible: false);
        CheckOverlay<ProgressBar>(view.Relay, visible: false);

        // Drive the native placement target without opening a popup or moving keyboard focus.
        var menu = view.Queue.ContextMenu;
        menu.PlacementTarget = view.Queue;
        CheckTarget(draft);
        var replacement = new ButtonCallDraft { CanSave = true };
        view.Queue.DataContext = replacement;
        CheckTarget(replacement);
        menu.PlacementTarget = view.Save;
        CheckTarget(draft);
        view.DataContext = replacement;
        CheckTarget(replacement);
        view.Save.Command.Execute(null);
        CheckOverlay<ProgressBar>(view.Save, visible: true);
        replacement.SaveFinished.SetResult();
        CheckOverlay<ProgressBar>(view.Save, visible: false);
        Console.WriteLine("PASS  Empty queue, async command indicators and recycled context menu targets.");

        void CheckTarget(ButtonCallDraft expected)
        {
            HeadlessWindow.Pump();
            if (menu.DataContext != expected || ((MenuItem)menu.Items[0]).Command != expected.SaveCommand)
                throw new InvalidOperationException("The context menu retained a stale placement target or command.");
        }
    }

    internal static T CheckOverlay<T>(FrameworkElement control, bool visible) where T : FrameworkElement
    {
        HeadlessWindow.Pump();
        var overlay = AdornerLayer.GetAdornerLayer(control).GetAdorners(control)?
            .SingleOrDefault(a => VisualTreeHelper.GetChildrenCount(a) == 1 && VisualTreeHelper.GetChild(a, 0) is T);
        if (overlay == null || overlay.IsHitTestVisible || (overlay.Visibility == Visibility.Visible) != visible)
            throw new InvalidOperationException($"{control.Name} expected {typeof(T).Name} visible = {visible}.");
        return (T)VisualTreeHelper.GetChild(overlay, 0);
    }
}
