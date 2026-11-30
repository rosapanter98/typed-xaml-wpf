using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using Wxsg.NonUiRoot;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Specify the runtime result JSON path.");
            return 1;
        }

        var checks = new List<object>();
        var roots = new List<object>();
        var failures = 0;
        void Check(bool passed, string name)
        {
            checks.Add(new { Name = name, Passed = passed });
            if (!passed) failures++;
        }

        try
        {
            var first = new PlainRoot();
            var second = new PlainRoot();
            var child = first.Child;
            Check(first is ISupportInitialize && (object)first is not DependencyObject
                && child is ISupportInitialize && (object)child is not DependencyObject,
                "BAML initializes an ordinary CLR root and ordinary CLR child");
            Check(IsInitialized(first) && IsInitialized(second),
                "Each root assigns its child during initialization, before its marker and EndInit");
            Check(!ReferenceEquals(first, second) && !ReferenceEquals(child, second.Child),
                "Separate BAML root instances own separate children");

            var before = JsonSerializer.Serialize(Snapshot(first));
            first.InitializeComponent();
            first.InitializeComponent();
            Check(before == JsonSerializer.Serialize(Snapshot(first)) && ReferenceEquals(child, first.Child),
                "Repeated InitializeComponent preserves the original child and lifecycle");
            Check(Application.Current is null, "No Application is created");
            roots.Add(Snapshot(first));
            roots.Add(Snapshot(second));
        }
        catch (Exception error)
        {
            failures++;
            checks.Add(new { Name = "BAML initialization", Passed = false, Error = error.ToString() });
        }

        File.WriteAllText(args[0], JsonSerializer.Serialize(new { Passed = failures == 0, Checks = checks, Roots = roots },
            new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Non-UI root smoke: {checks.Count - failures}/{checks.Count} checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static bool IsInitialized(PlainRoot root) =>
        root is { BeginCount: 1, EndCount: 1, ChildWrites: 1,
            Child: { BeginCount: 1, EndCount: 1, Marker: "ready" },
            Assignment: { RootBegin: 1, RootEnd: 0, ChildBegin: 1, ChildEnd: 0, Marker: "unset" } }
        && root.Trace.SequenceEqual(["Root:BeginInit", "Child:set root=1/0 child=1/0 marker=unset", "Root:EndInit"])
        && root.Child.Trace.SequenceEqual(["Token:BeginInit", "Marker:ready", "Token:EndInit"]);

    private static object Snapshot(PlainRoot root) => new
    {
        root.BeginCount, root.EndCount, root.ChildWrites, root.Assignment, root.Trace,
        Child = root.Child is { } child ? new { child.BeginCount, child.EndCount, child.Marker, child.Trace } : null
    };
}
