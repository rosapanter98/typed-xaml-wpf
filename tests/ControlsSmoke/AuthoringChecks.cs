using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TypedXaml.Wpf;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

[RoutedEvent("PreviewSubmitted", Strategy = RoutingStrategy.Tunnel)]
[RoutedEvent("Submitted")]
[RoutedEvent("Completed", Strategy = RoutingStrategy.Direct)]
internal partial class Submission : Control
{
    internal void Submit()
    {
        RaisePreviewSubmitted();
        RaiseSubmitted();
        RaiseCompleted();
    }
}

internal static class AuthoringChecks
{
    private static void CheckCollectionPartBindings()
    {
        var editor = new CollectionEditor { ItemsSource = new List<string> { "One", "Two" } };
        editor.BeginInit();
        editor.EndInit();
        editor.ApplyTemplate();
        var items = (ListBox)editor.Template.FindName("PART_Items", editor);
        var input = (TextBox)editor.Template.FindName("PART_Text", editor);
        var down = (Button)editor.Template.FindName("PART_Down", editor);
        input.SetBinding(TextBox.TextProperty, new Binding { Source = "One", Mode = BindingMode.OneWay });
        down.SetBinding(UIElement.IsEnabledProperty, new Binding { Source = true });
        items.SelectedIndex = 1;
        if (input.Text != "Two" || down.IsEnabled ||
            !BindingOperations.IsDataBound(input, TextBox.TextProperty) ||
            !BindingOperations.IsDataBound(down, UIElement.IsEnabledProperty))
            throw new InvalidOperationException("Selection must preserve collection template bindings.");
    }

    internal static async Task Run()
    {
        CheckCollectionPartBindings();
        var item = new Submission();
        var parent = new Border { Child = item };
        var route = new List<(object Sender, RoutedEvent Event)>();
        void Record(object sender, RoutedEventArgs args)
        {
            if (args.OriginalSource != item) throw new InvalidOperationException("Unexpected routed event source.");
            route.Add((sender, args.RoutedEvent));
        }

        item.PreviewSubmitted += Record;
        item.Submitted += Record;
        item.Completed += Record;
        parent.AddHandler(Submission.PreviewSubmittedEvent, new RoutedEventHandler(Record));
        parent.AddHandler(Submission.SubmittedEvent, new RoutedEventHandler(Record));
        parent.AddHandler(Submission.CompletedEvent, new RoutedEventHandler(Record));
        item.Submit();
        if (!route.SequenceEqual([
            (parent, Submission.PreviewSubmittedEvent), (item, Submission.PreviewSubmittedEvent),
            (item, Submission.SubmittedEvent), (parent, Submission.SubmittedEvent),
            (item, Submission.CompletedEvent)]))
            throw new InvalidOperationException("Unexpected tunnel, bubble or direct event order.");

        route.Clear();
        item.Submitted -= Record;
        await item.Dispatcher.InvokeAsync(item.Submit);
        if (route.Contains((item, Submission.SubmittedEvent)) || !route.Contains((parent, Submission.SubmittedEvent)))
            throw new InvalidOperationException("Removing a handler should leave the parent subscribed.");

        var notice = new InfoBar { IsOpen = true };
        parent.Child = notice;
        var dismissals = 0;
        parent.AddHandler(InfoBar.DismissedEvent, new RoutedEventHandler((sender, args) =>
        {
            if (sender != parent || args.OriginalSource != notice || notice.IsOpen)
                throw new InvalidOperationException("Dismissed should bubble after the InfoBar closes.");
            dismissals++;
        }));
        notice.Dismiss();
        notice.Dismiss();
        if (dismissals != 1) throw new InvalidOperationException("Each open InfoBar should dismiss only once.");
    }
}
