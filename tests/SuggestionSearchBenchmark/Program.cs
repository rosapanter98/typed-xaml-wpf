using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace SuggestionSearchBenchmark;

public sealed record Company(string Name);
public sealed record Person(string Name, Company? Company);
public sealed record Team(Person[] People);

public partial class SearchView : UserControl
{
    public SearchView(Team team)
    {
        DataContext = team;
        InitializeComponent();
        Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        if (!ReferenceEquals(Flat.ItemsSource, team.People) || !ReferenceEquals(Nested.ItemsSource, team.People))
            throw new InvalidOperationException("The typed item sources were not installed.");
    }
}

// One process per package and order. Leave both controls unhosted so popup
// creation, layout and rendering are outside the search measurement.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is not ([] or ["--reverse"])) throw new ArgumentException("Use --reverse to reverse the initial order.");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        bool reverse = args.Length != 0;
        int[] sizes = [1_000, 10_000, 50_000];
        if (reverse) Array.Reverse(sizes);
        foreach (int size in sizes) Measure(size, reverse);
    }

    private static void Measure(int size, bool reverse)
    {
        // The two paths have the same hit counts but return different objects.
        var people = Enumerable.Range(0, size).Select(i => new Person(
            $"Borrower {i:D5}", new Company($"Borrower {size - 1 - i:D5}"))).ToArray();
        string[] queries = ["missing", $"borrower {size - 1:D5}", "borrower 00", "borrower 0x", $"BORROWER {size - 2:D5}", "orrower 00"];
        Person[][] Expected(Func<Person, string> read) => queries.Select(q => people.Where(p =>
            read(p).Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToArray()).ToArray();
        var byName = Expected(p => p.Name);
        var byCompany = Expected(p => p.Company!.Name);
        var view = new SearchView(new Team(people));
        Exception? failure = null;
        view.Flat.SuggestionFailed += (_, error) => failure = error;
        view.Nested.SuggestionFailed += (_, error) => failure = error;
        var samples = new List<object>();
        var warmup = Stopwatch.StartNew();
        do Round(false); while (warmup.ElapsedMilliseconds < 800);
        for (int pass = 0; pass < 6; pass++) Round(true);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            version = typeof(AutoCompleteBox).Assembly.GetName().Version,
            runtime = Environment.Version, size, samples
        }));

        void Round(bool record)
        {
            MeasurePath(reverse ? view.Nested : view.Flat, record);
            MeasurePath(reverse ? view.Flat : view.Nested, record);
            reverse = !reverse;
        }

        void MeasurePath(AutoCompleteBox control, bool record)
        {
            var expected = control == view.Flat ? byName : byCompany;
            for (int i = 0; i < queries.Length; i++)
            {
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                control.Text = queries[i];
                var results = control.Suggestions;
                double microseconds = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
                if (failure != null) throw new InvalidOperationException("Search failed.", failure);
                if (results.Count != expected[i].Length)
                    throw new InvalidOperationException("Search returned the wrong number of items.");
                for (int j = 0; j < results.Count; j++)
                    if (!ReferenceEquals(results[j], expected[i][j]))
                        throw new InvalidOperationException("Search changed item identity or order.");
                if (record) samples.Add(new { path = control.DisplayMemberPath, query = i, results.Count, microseconds, bytes });
            }
        }
    }
}
