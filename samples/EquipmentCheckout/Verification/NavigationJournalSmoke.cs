using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Navigation;

namespace EquipmentCheckout.Verification;

public partial class StockJournalPage : Page
{
    public StockJournalPage() => InitializeComponent();
}

public partial class CompiledJournalPage : Page
{
    public CompiledJournalPage() => InitializeComponent();
}

internal static class NavigationJournalSmoke
{
    internal static async Task RunAsync()
    {
        var failures = new List<string>();
        foreach (bool stock in new[] { true, false })
        {
            string variant = stock ? "stock" : "compiled";
            try
            {
                await ExerciseAsync(stock);
                Console.WriteLine($"PASS  {variant} navigation journal: load by URI, recreate, restore local state, and keep alive");
            }
            catch (Exception error)
            {
                failures.Add($"{variant}: {error}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static async Task ExerciseAsync(bool stock)
    {
        var frame = new Frame { JournalOwnership = JournalOwnership.OwnsJournal, NavigationUIVisibility = NavigationUIVisibility.Hidden };
        using var host = new HeadlessWindow(frame, 420, 240);
        var firstUri = PageUri(stock ? "StockJournalPage" : "CompiledJournalPage");
        var summaryUri = PageUri("CheckoutJournalSummary");

        var first = await NavigateAsync(frame, () => Require(frame.Navigate(firstUri), "WPF accepted the editor URI."));
        Require(stock ? first is StockJournalPage : first is CompiledJournalPage,
            $"Navigation returned an unexpected page type '{first.GetType().FullName}'.");
        Require(frame.CurrentSource?.OriginalString.EndsWith(firstUri.Segments[^1], StringComparison.OrdinalIgnoreCase) == true,
            $"Navigation did not resolve the requested editor URI: '{frame.CurrentSource}'.");
        Require(!first.KeepAlive, "The default editor page is eligible for reconstruction.");
        Require(first.Resources.Contains("SectionTitle"), "The URI-loaded page resolves its relative resource dictionary.");

        var original = new ProbeModel { Name = "Initial ", Leaf = new ProbeLeaf { Query = "reservation" } };
        first.DataContext = original;
        var firstQuantity = AppSmoke.Named<TextBox>(first, "ReservationQuantity");
        var firstCaption = AppSmoke.Named<TextBox>(first, "ReservationCaption");
        var firstNote = AppSmoke.Named<TextBox>(first, "LocalNote");
        HeadlessWindow.Pump();
        TraceBinding(stock, "first load", firstQuantity, firstCaption);
        Require(firstQuantity.Text == "4" && firstCaption.Text == "Initial reservation" &&
            BindingOperations.GetMultiBindingExpression(firstCaption, TextBox.TextProperty) is not null,
            "The URI-loaded page reads its first draft through both binding shapes.");
        AppSmoke.SetText(firstQuantity, "11");
        AppSmoke.SetText(firstNote, "Do not stack");
        Require(original.Leaf!.Number == 11, "The first page writes to its assigned draft.");

        var summary = await NavigateAsync(frame, () => Require(frame.Navigate(summaryUri), "WPF accepted the review URI."));
        Require(!first.IsLoaded && summary.Title == "Checkout summary" && frame.CanGoBack,
            "Leaving the editor unloads it and records it on the back stack.");

        var recreated = await NavigateAsync(frame, frame.GoBack);
        Require(!ReferenceEquals(recreated, first) && recreated.GetType() == first.GetType() &&
            recreated.DataContext is null && frame.CanGoForward, "Back reconstructs the editor without the retired data context.");
        var recreatedQuantity = AppSmoke.Named<TextBox>(recreated, "ReservationQuantity");
        var recreatedCaption = AppSmoke.Named<TextBox>(recreated, "ReservationCaption");
        var recreatedNote = AppSmoke.Named<TextBox>(recreated, "LocalNote");
        TraceBinding(stock, "after Back", recreatedQuantity, recreatedCaption);
        Require(recreatedNote.Text == "Do not stack", "WPF journals the unbound note across page recreation.");

        var current = new ProbeModel { Name = "Replacement ", Leaf = new ProbeLeaf { Number = 18, Query = "reservation" } };
        recreated.DataContext = current;
        HeadlessWindow.Pump();
        TraceBinding(stock, "after replacement context", recreatedQuantity, recreatedCaption);
        Require(recreatedQuantity.Text == "18" &&
            recreatedQuantity.GetBindingExpression(TextBox.TextProperty)?.Status == BindingStatus.Active,
            "The reconstructed binding reads the new draft.");
        Require(recreatedCaption.Text == "Replacement reservation" &&
            BindingOperations.GetMultiBindingExpression(recreatedCaption, TextBox.TextProperty) is not null,
            "The reconstructed multi-binding reads the new draft.");
        AppSmoke.SetText(recreatedQuantity, "21");
        Require(current.Leaf!.Number == 21 && original.Leaf.Number == 11,
            "The reconstructed page writes only the current draft.");

        recreated.KeepAlive = true;
        var forward = await NavigateAsync(frame, frame.GoForward);
        Require(forward.Title == "Checkout summary" && !recreated.IsLoaded,
            "Forward revisits the review page and unloads the kept editor.");
        current.Leaf = new ProbeLeaf { Number = 22, Query = "updated reservation" };
        var kept = await NavigateAsync(frame, frame.GoBack);
        Require(ReferenceEquals(kept, recreated) && kept.IsLoaded &&
            ReferenceEquals(kept.DataContext, current) && recreatedQuantity.Text == "22" &&
            recreatedCaption.Text == "Replacement updated reservation" && recreatedNote.Text == "Do not stack", "Back keeps the original instance and reads the active receiver.");

        AppSmoke.SetText(recreatedQuantity, "23");
        Require(current.Leaf.Number == 23 && original.Leaf.Number == 11,
            "The kept page still writes only the current draft.");
    }

    private static void TraceBinding(bool stock, string stage, TextBox box, TextBox caption)
    {
        var expression = box.GetBindingExpression(TextBox.TextProperty);
        var local = box.ReadLocalValue(TextBox.TextProperty);
        var source = DependencyPropertyHelper.GetValueSource(box, TextBox.TextProperty);
        var multi = BindingOperations.GetMultiBindingExpression(caption, TextBox.TextProperty);
        Console.WriteLine($"{(stock ? "stock" : "compiled")} {stage}: text='{box.Text}', expression={expression?.Status.ToString() ?? "none"}, local={local.GetType().Name}, source={source.BaseValueSource}/{source.IsExpression}, caption='{caption.Text}', multi={multi?.Status.ToString() ?? "none"}");
    }

    private static Uri PageUri(string fileName)
        => new($"pack://application:,,,/EquipmentCheckout;component/Verification/{fileName}.xaml", UriKind.Absolute);

    private static async Task<Page> NavigateAsync(Frame frame, Action navigate)
    {
        var completed = new TaskCompletionSource<Page>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoadCompleted(object? sender, NavigationEventArgs args)
        {
            if (args.Content is Page page)
                completed.TrySetResult(page);
            else
                completed.TrySetException(new InvalidOperationException("Navigation returned content other than a WPF Page."));
        }
        void OnNavigationFailed(object? sender, NavigationFailedEventArgs args)
        {
            args.Handled = true;
            completed.TrySetException(args.Exception);
        }

        frame.LoadCompleted += OnLoadCompleted;
        frame.NavigationFailed += OnNavigationFailed;
        try
        {
            navigate();
            var page = await completed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            HeadlessWindow.Pump();
            return page;
        }
        finally
        {
            frame.LoadCompleted -= OnLoadCompleted;
            frame.NavigationFailed -= OnNavigationFailed;
        }
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
