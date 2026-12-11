using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using EquipmentCheckout.Data;

namespace EquipmentCheckout.Views;

public partial class CheckoutLookup : UserControl
{
    public CheckoutLookup() => InitializeComponent();

    internal static int Run(string? verificationOutput)
    {
        var application = Program.CreateApplication();
        application.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var connection = verificationOutput is null ? Environment.GetEnvironmentVariable("CHECKOUT_MYSQL") : null;
                var repository = string.IsNullOrWhiteSpace(connection)
                    ? CheckoutRepository.ForSqlite(Path.Combine(verificationOutput ?? Program.LocalDataDirectory(), "checkout.sqlite"))
                    : CheckoutRepository.ForMySql(connection);
                await repository.InitializeAsync();
                var model = new CheckoutLookupModel(repository);
                var lookup = new CheckoutLookup { DataContext = model };
                if (verificationOutput is not null)
                {
                    await lookup.VerifyAsync(model, verificationOutput);
                    application.Shutdown(0);
                    return;
                }

                var window = new Window
                {
                    Title = "Equipment checkout history",
                    Width = 620,
                    Height = 350,
                    MinWidth = 425,
                    MinHeight = 320,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = lookup
                };
                application.MainWindow = window;
                application.ShutdownMode = ShutdownMode.OnMainWindowClose;
                window.Show();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                application.Shutdown(1);
            }
        });
        return application.Run();
    }

    private async Task VerifyAsync(CheckoutLookupModel model, string output)
    {
        const string searched = "2 units on loan across 1 matching checkout.";
        Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        var initial = model.Status;
        Search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, Search));
        if (Search.IsEnabled || model.Status != initial)
            throw new InvalidOperationException("The blank guarded lookup must block even a manually raised click.");
        Capture(Path.Combine(output, "lookup-before.png"));

        Equipment.SetCurrentValue(TextBox.TextProperty, "thermal camera");
        Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        if (!Search.IsEnabled)
            throw new InvalidOperationException("Changing the search text should enable the guarded event.");

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(model.IsBusy) && !model.IsBusy)
                finished.TrySetResult();
        }

        model.PropertyChanged += Completed;
        try
        {
            Search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, Search));
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            model.PropertyChanged -= Completed;
        }

        Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        if (model.Status != searched || Status.Text != searched || !Search.IsEnabled ||
            IsLoaded || PresentationSource.FromVisual(this) is not null)
            throw new InvalidOperationException("The detached typed event did not publish the seeded SQLite lookup result.");
        Capture(Path.Combine(output, "lookup-after.png"));
        Console.WriteLine("Checkout lookup passed. The guard blocked an empty query and the async click read a seeded SQLite row.");
    }

    private void Capture(string path)
    {
        const int width = 620;
        const int height = 305;
        var size = new Size(width, height);
        Measure(size);
        Arrange(new Rect(size));
        UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(this);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
}

public sealed partial class CheckoutLookupModel : ObservableObject
{
    private readonly CheckoutRepository repository;

    internal CheckoutLookupModel(CheckoutRepository repository) => this.repository = repository;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEquipment))]
    private string equipment = "";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string status = "Enter an equipment name to see its checkouts.";

    public bool HasEquipment => !string.IsNullOrWhiteSpace(Equipment);

    public Task SearchOnEnterAsync(TextBox sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || string.IsNullOrWhiteSpace(sender.Text))
            return Task.CompletedTask;

        args.Handled = true;
        return SearchAsync(sender.Text);
    }

    public Task SearchAsync() => SearchAsync(Equipment);

    private async Task SearchAsync(string query)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        Status = "Searching checkout history…";
        try
        {
            var rows = await repository.ListAsync();
            var search = query.Trim();
            var matches = rows.Where(row => row.Equipment.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
            var onLoan = matches.Where(row => !row.Returned).Sum(row => row.Quantity);
            Status = matches.Length == 0
                ? "No matching checkouts."
                : $"{onLoan} {(onLoan == 1 ? "unit" : "units")} on loan across {matches.Length} matching {(matches.Length == 1 ? "checkout" : "checkouts")}.";
        }
        catch (Exception error)
        {
            Status = "Lookup failed. " + error.GetBaseException().Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
