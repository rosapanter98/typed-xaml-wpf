using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class FeedbackChecks
{
    internal static async Task Run()
    {
        var open = new CheckBox { IsChecked = true };
        var bar = new InfoBar { Message = "Ready", Severity = Severity.Success };
        bar.SetBinding(InfoBar.IsOpenProperty, new Binding(nameof(CheckBox.IsChecked)) { Source = open });
        var notices = new NotificationHost();
        var split = new SplitButton { Text = "Save", DataContext = new object(), Menu = new ContextMenu() };
        var owner = new Window
        {
            Width = 400, Height = 270, ShowInTaskbar = false,
            Content = new StackPanel { Children = { open, bar, notices, split } }
        };
        try
        {
            owner.Show();
            owner.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var peer = UIElementAutomationPeer.CreatePeerForElement(bar);
            Check(peer?.GetName().Contains("Ready") == true &&
                  AutomationProperties.GetLiveSetting(bar) == AutomationLiveSetting.Polite, "Accessible message");
            var old = ButtonPart(bar, "PART_Dismiss");
            bar.Template = new ControlTemplate(typeof(InfoBar));
            bar.ApplyTemplate();
            Click(old);
            Check(bar.IsOpen, "Retired close button disconnected");
            bar.ClearValue(Control.TemplateProperty);
            Click(ButtonPart(bar, "PART_Dismiss"));
            Check(!bar.IsOpen && open.IsChecked == false && BindingOperations.IsDataBound(bar, InfoBar.IsOpenProperty),
                "Dismissal preserves two-way binding");
            open.IsChecked = true;
            Check(bar.IsOpen, "Reopen via binding");

            var closedMessages = new List<(string? Message, bool Open)>();
            notices.Dismissed += (_, _) => closedMessages.Add((notices.Message, notices.IsOpen));
            notices.Show("First", Severity.Success, TimeSpan.Zero);
            notices.Show("Second", Severity.Warning, TimeSpan.Zero);
            owner.UpdateLayout();
            Check(notices.Message == "First" && notices.IsOpen, "Queue order");
            Click(ButtonPart(notices, "PART_Dismiss"));
            Check(notices.Message == "Second" && notices.IsOpen && notices.Severity == Severity.Warning, "Next notification");
            Check(closedMessages.SequenceEqual([("First", false)]), "Dismissed must identify the outgoing message");
            notices.Clear();
            Check(closedMessages.SequenceEqual([("First", false), ("Second", false)]), "Queue reports each closure once");
            Check(!notices.IsOpen, "Clear queue");
            var command = new RoutedCommand();
            object? invoked = null;
            owner.CommandBindings.Add(new CommandBinding(command, (_, e) => invoked = e.Parameter));
            notices.ShowAction("Loan removed", "Undo", command, 42, duration: TimeSpan.Zero);
            notices.Show("Ready", duration: TimeSpan.Zero);
            owner.UpdateLayout();
            var undo = ButtonPart(notices, "PART_Action");
            CommandManager.InvalidateRequerySuggested();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(undo.IsVisible && undo.IsEnabled && Equals(undo.Content, "Undo"), "Current message exposes action");
            ((IInvokeProvider)new ButtonAutomationPeer(undo).GetPattern(PatternInterface.Invoke)).Invoke();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Equals(invoked, 42), "Notification invokes the command with its original parameter");
            notices.Dismiss();
            Check(notices.Message == "Ready" && !undo.IsVisible && undo.Command == null && undo.CommandParameter == null,
                "Next message cannot invoke the previous action");
            notices.Clear();
            var more = ButtonPart(split, "PART_More");
            Click(more);
            var menu = split.Menu!;
            Check(menu.IsOpen && ReferenceEquals(menu.DataContext, split.DataContext), "Menu inherits current data");
            split.DataContext = new object();
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Check(ReferenceEquals(menu.DataContext, split.DataContext), "Open menu follows replacement data");
            var explicitContext = new object();
            menu.DataContext = explicitContext;
            split.Menu = null;
            Check(ReferenceEquals(menu.DataContext, explicitContext), "Detach preserves the user's context");
            Check(!menu.IsOpen && menu.PlacementTarget == null, "Removed menu detached");

            var palette = new Theme { Mode = TypedXaml.Wpf.Controls.PaletteMode.Dark };
            owner.Resources.MergedDictionaries.Add(palette);
            var dialog = new ContentDialog { Title = "Confirm return", Body = "Return equipment?" };
            foreach (var accept in new[] { false, true })
            {
                _ = owner.Dispatcher.InvokeAsync(() => Click(ButtonPart(dialog, accept ? "PART_Confirm" : "PART_Cancel")),
                    DispatcherPriority.ApplicationIdle);
                Check(dialog.ShowDialog(owner) == accept, "Immediate synchronous reuse");
            }
            var outcomes = new List<bool>();
            dialog.Completed += (_, accepted) => outcomes.Add(accepted);
            dialog.Body = string.Concat(Enumerable.Repeat("Return all equipment before Friday. ", 20));
            var accepted = dialog.ShowAsync(owner);
            bool wrapped = false;
            bool usesPalette = false;
            var click = owner.Dispatcher.InvokeAsync(() =>
            {
                var body = FindMessage(dialog, (string)dialog.Body!);
                wrapped = body != null && body.ActualHeight > 2 * body.FontSize && body.ActualWidth < dialog.ActualWidth;
                usesPalette = ReferenceEquals(dialog.Background, palette[Theme.Key("Surface")]);
                Click(ButtonPart(dialog, "PART_Confirm"));
            }, DispatcherPriority.ApplicationIdle);
            Check(await accepted, "Accept asynchronous dialog");
            await click;
            Check(wrapped, "Long dialog body wraps without horizontal clipping");
            Check(usesPalette, "Owner-scoped palette flows to dialog");
            Check(dialog.Parent == null && outcomes.SequenceEqual([true]), "Accepted dialog detached exactly once");

            using var cancellation = new CancellationTokenSource();
            var canceled = dialog.ShowAsync(owner, cancellation.Token);
            var cancel = owner.Dispatcher.InvokeAsync(cancellation.Cancel, DispatcherPriority.ApplicationIdle);
            try
            {
                await canceled;
                throw new InvalidOperationException("Expected a canceled dialog task.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            await cancel;
            Check(canceled.IsCanceled, "Operation status when canceled");
            Check(dialog.Parent == null && outcomes.Count == 1, "Cancellation cleaned up without committing");

            var closed = dialog.ShowAsync(owner);
            var close = owner.Dispatcher.InvokeAsync(() => Window.GetWindow(dialog)!.Close(), DispatcherPriority.ApplicationIdle);
            Check(!await closed, "Dismiss reused dialog by closing window");
            await close;
            Check(dialog.Parent == null && outcomes.SequenceEqual([true, false]), "Dismissed once on title-bar close");
        }
        finally
        {
            owner.Close();
        }
    }

    private static TextBlock? FindMessage(DependencyObject parent, string text)
    {
        if (parent is TextBlock block && block.Text == text) return block;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindMessage(System.Windows.Media.VisualTreeHelper.GetChild(parent, i), text) is { } child) return child;
        return null;
    }

    private static Button ButtonPart(Control parent, string name)
    {
        parent.ApplyTemplate();
        return parent.Template?.FindName(name, parent) as Button
            ?? throw new InvalidOperationException("Missing " + name);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("Feedback: " + what);
    }
}
