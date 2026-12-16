using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

public sealed record CollectionItem(string Name, string? Alias, bool Active);

public sealed class LiveItem(string region, string department, string name) : INotifyPropertyChanged
{
    private string regionValue = region, departmentValue = department, nameValue = name;
    private bool active = true;

    public string Region { get => regionValue; set => Set(ref regionValue, value); }
    public string Department { get => departmentValue; set => Set(ref departmentValue, value); }
    public string Name { get => nameValue; set => Set(ref nameValue, value); }
    public bool Active { get => active; set => Set(ref active, value); }
    public decimal Price => 1234.5m;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T storage, T value, [CallerMemberName] string? property = null)
    {
        storage = value;
        PropertyChanged?.Invoke(this, new(property));
    }
}

public sealed class CollectionModel : INotifyPropertyChanged
{
    public ObservableCollection<LiveItem> LiveRows { get; } = new();
    public ObservableCollection<CollectionItem> Rows { get; } =
    [
        new("Camera", "Recorder", true),
        new("Stand", null, true),
        new("Spare", "Camera", false)
    ];

    private sealed class SharedFactory : List<CollectionItem>, ICollectionViewFactory
    {
        public ICollectionView View { get; } = new ListCollectionView(new CollectionItem[]
        {
            new("Camera", null, true), new("Spare", null, false)
        });
        public ICollectionView CreateView() => View;
    }

    private readonly SharedFactory factory = new();
    public IEnumerable<CollectionItem> FactoryRows => factory;
    public ICollectionView SharedView => factory.View;

    private bool isLoading;
    public bool IsLoading
    {
        get => isLoading;
        set
        {
            isLoading = value;
            PropertyChanged?.Invoke(this, new(nameof(IsLoading)));
        }
    }

    private string query = "";
    public string Query
    {
        get => query;
        set
        {
            query = value;
            PropertyChanged?.Invoke(this, new(nameof(Query)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class TypedCollectionView : UserControl
{
    public TypedCollectionView() => InitializeComponent();

    internal static void Verify()
    {
        var model = new CollectionModel { Query = " ReCORder " };
        var abandoned = Exercise(model);
        for (int i = 0; i < 8 && abandoned.IsAlive; i++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Check(!abandoned.IsAlive, "A long-lived source must not retain the retired view.");
        GC.KeepAlive(model);
        VerifyOverlays();
    }

    private static void VerifyOverlays()
    {
        var model = new CollectionModel { IsLoading = true };
        var view = new TypedCollectionView { DataContext = model };
        var decorator = new AdornerDecorator { Child = view };
        using var host = new HwndSource(new HwndSourceParameters("Collection messages")
        {
            Width = 360, Height = 480, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = decorator };
        decorator.Measure(new Size(360, 480));
        decorator.Arrange(new Rect(0, 0, 360, 480));
        decorator.UpdateLayout();
        Pump();

        DependencyObject? Message(ListBox list) => decorator.AdornerLayer.GetAdorners(list)?
            .Where(a => a.IsVisible && !a.IsHitTestVisible)
            .Select(a => VisualTreeHelper.GetChild(a, 0)).SingleOrDefault();

        Check(Message(view.LoadingOnly) is TextBlock { Text: "Please wait" } &&
            Message(view.WithTemplate) is TextBlock { Text: "Loading…" } &&
            Message(view.WithMessage) is TextBlock { Text: "Loading…" },
            "Loading should take precedence over each list's own empty state.");
        model.IsLoading = false;
        Pump();
        Check(Message(view.WithTemplate) is ContentPresenter { ContentTemplate: not null } &&
            Message(view.WithMessage) is TextBlock { Text: "No results" } &&
            Message(view.LoadingOnly) is null,
            "A list without an empty state must not display the model when another list uses an empty template.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Exercise(CollectionModel model)
    {
        var shared = CollectionViewSource.GetDefaultView(model.Rows);
        var host = new ContentControl();
        var view = new TypedCollectionView { DataContext = model };
        host.Content = view;
        Pump();
        Check(model.SharedView.Filter is null && view.Factory.Items.Count == 2,
            "A factory hidden behind IEnumerable must not modify the caller's shared view.");
        var camera = model.Rows[0];
        Check(view.Matches.Items.Count == 1 && ReferenceEquals(view.Matches.Items[0], camera) && view.Editable.Items.Count == 0,
            "Initial search should combine a case-insensitive OR with the typed Boolean filter.");
        Check(view.Groups.Items.Groups?.Count == 2 && view.Groups.Items.Count == 3 && shared.Filter == null &&
            shared.SortDescriptions.Count == 0 && shared.GroupDescriptions.Count == 0,
            "Grouping, sorting and filtering must stay private to their own views.");

        VerifyLiveQueries(view, model);
        var reference = new CollectionViewSource { Source = model.Rows };
        reference.View.SortDescriptions.Add(new(nameof(CollectionItem.Name), ListSortDirection.Descending));
        reference.View.Filter = item => item is CollectionItem { Active: true, Alias: "Recorder" };
        var stock = new ListBox();
        stock.BeginInit();
        stock.EndInit();
        stock.ItemsSource = reference.View;
        stock.SelectedItem = camera;
        view.Matches.SelectedItem = camera;
        reference.View.Filter = item => item is CollectionItem { Active: true };
        model.Query = " ";
        Pump();
        Check(view.Matches.Items.Count == 2 && ReferenceEquals(view.Matches.Items[0], model.Rows[1]) &&
            ReferenceEquals(view.Matches.SelectedItem, camera), "Clearing the search should keep matching selection and sort direction.");
        reference.View.Filter = item => item is CollectionItem { Active: true, Name: "Stand" };
        model.Query = "stand";
        Pump();
        Check(view.Matches.Items.Count == 1 && !ReferenceEquals(view.Matches.SelectedItem, camera) &&
            ReferenceEquals(view.Matches.SelectedItem, stock.SelectedItem),
            "Filtering should follow WPF currency when the selected row disappears.");
        model.Rows.Add(new("New stand", null, true));
        Check(view.Matches.Items.Count == 2 && view.Groups.Items.Count == 4, "Added rows should enter each applicable view.");

        var transaction = (IEditableCollectionView)view.Editable.ItemsSource;
        transaction.EditItem(model.Rows[1]);
        model.Query = "other";
        Pump();
        model.Query = "cam";
        Pump();
        Check(transaction.IsEditingItem && view.Editable.Items.Count == 2, "Searching cannot interrupt an edit.");
        var incoming = new CollectionItem("Desk stand", null, true);
        model.Rows.Add(incoming);
        Check(view.Editable.Items.Contains(incoming), "Rows added during an edit should use the previous search.");
        transaction.CommitEdit();
        Pump();
        Check(view.Editable.Items.Count == 1 && ReferenceEquals(view.Editable.Items[0], camera),
            "After commit, apply only the last search.");

        var replacement = new CollectionModel { Query = "Stand" };
        view.DataContext = replacement;
        Pump();
        model.Query = "ignored";
        model.Rows.Clear();
        Pump();
        Check(view.Matches.Items.Count == 1 && ReferenceEquals(view.Matches.Items[0], replacement.Rows[1]),
            "Earlier source notifications must not reach a replacement.");
        view.DataContext = model;
        Pump();
        host.Content = null;
        return new WeakReference(view);
    }

    private static void VerifyLiveQueries(TypedCollectionView view, CollectionModel model)
    {
        var camera = new LiveItem("North", "Audio", "Camera");
        var recorder = new LiveItem("North", "Audio", "Recorder");
        var stand = new LiveItem("North", "Video", "Stand");
        model.LiveRows.Add(stand);
        model.LiveRows.Add(camera);
        model.LiveRows.Add(recorder);
        Pump();
        Check(view.Sorted.Items.Cast<LiveItem>().SequenceEqual(new[] { recorder, camera, stand }),
            "Sort by department first, then by descending name within each department.");
        Check(view.Filtered.Items.Count == 1 && view.Filtered.Items.Contains(recorder),
            "Only the matching active row should be visible initially.");
        var column = (DataGridTextColumn)view.Sorted.Columns.Single();
        var cell = new TextBlock { DataContext = camera, Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US") };
        cell.SetBinding(TextBlock.TextProperty, column.Binding);
        Pump();
        Check(cell.Text == "1,234.50" && column.SortMemberPath == "Price",
            "A formatted cell should use WPF culture and sort on the raw numeric property.");

        CollectionViewGroup Group(string region) =>
            view.Nested.Items.Groups!.OfType<CollectionViewGroup>().Single(g => Equals(g.Name, region));
        Check(Group("North").Items.Count == 2, "The region should contain two departments.");
        recorder.Name = "Adapter";
        camera.Region = "South";
        Pump();
        Check(view.Sorted.Items[0] == camera && view.Filtered.Items.Count == 0,
            "Edits to a secondary sort key and search member must update both views.");
        Check(Group("South").ItemCount == 1 && Group("North").ItemCount == 2,
            "Changing the outer key should move a row to a new region.");

        stand.Department = "Audio";
        Pump();
        Check(Group("North").Items.Count == 1 && view.Sorted.Items[0] == stand,
            "Changing a department must update both the nested group and primary sort order.");
        stand.Department = "Recorder";
        Pump();
        Check(view.Filtered.Items.Contains(stand), "A hidden row must re-enter on a second search member change.");
        stand.Active = false;
        Pump();
        Check(view.Filtered.Items.Count == 0, "The Boolean filter must also update when a row changes.");
        stand.Active = true;
        Pump();
        Check(view.Filtered.Items.Contains(stand), "A row hidden by the filter must be observed until it matches again.");
        var shared = CollectionViewSource.GetDefaultView(model.LiveRows);
        Check(shared.Filter is null && shared.GroupDescriptions.Count == 0 && shared.SortDescriptions.Count == 0 &&
            model.LiveRows.SequenceEqual(new[] { stand, camera, recorder }),
            "Live queries must leave the source order and default view alone.");
    }

    private static void Check(bool result, string reason)
    {
        if (!result) throw new InvalidOperationException(reason);
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
}
