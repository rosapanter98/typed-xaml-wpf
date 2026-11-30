using System.Collections;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private static int checks;
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            bool includeVisibility = args.Contains("--visibility", StringComparer.Ordinal);
            bool includeFormatting = args.Contains("--formatting", StringComparer.Ordinal);
            bool includeOneTime = args.Contains("--one-time", StringComparer.Ordinal);
            bool includeStyles = args.Contains("--styles", StringComparer.Ordinal);
            bool includeStyleContexts = args.Contains("--style-contexts", StringComparer.Ordinal);
            bool includeStyleBindings = args.Contains("--style-bindings", StringComparer.Ordinal);
            bool includeExpressions = includeVisibility || args.Contains("--expressions", StringComparer.Ordinal);
            if (args.Any(arg => arg is not ("--expressions" or "--visibility" or "--formatting" or "--one-time" or "--styles" or "--style-contexts" or "--style-bindings")) || args.Distinct(StringComparer.Ordinal).Count() != args.Length)
                throw new ArgumentException("Use --expressions, --visibility, --formatting, --one-time, --styles, --style-contexts and/or --style-bindings, without duplicate arguments.");
            Run(includeExpressions, includeVisibility, includeFormatting, includeOneTime, includeStyles, includeStyleContexts, includeStyleBindings);
            if (checks != 17 + (includeExpressions ? 12 : 0) + (includeVisibility ? 13 : 0) + (includeFormatting ? 7 : 0) + (includeOneTime ? 7 : 0) + (includeStyles ? 10 : 0) + (includeStyleContexts ? 6 : 0) + (includeStyleBindings ? 8 : 0)) throw new InvalidOperationException("Unexpected smoke check count.");
            Console.WriteLine($"Native resource template smoke: {checks} checks passed.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
    }

    private static void Run(bool includeExpressions, bool includeVisibility, bool includeFormatting, bool includeOneTime, bool includeStyles, bool includeStyleContexts, bool includeStyleBindings)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("NativeResourceTemplateSmoke.g.resources")!;
        using var reader = new ResourceReader(stream);
        var keys = reader.Cast<DictionaryEntry>().Where(e => e.Key is string key && key.EndsWith(".baml"))
            .Select(e => (string)e.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expectedKeys = new List<string> { "host.baml", "first/rows.baml", "second/rows.baml" };
        if (includeExpressions) expectedKeys.Add("expressions.baml");
        if (includeVisibility) expectedKeys.Add("visibility.baml");
        if (includeFormatting) expectedKeys.Add("formatting.baml");
        if (includeOneTime) expectedKeys.Add("onetime.baml");
        if (includeStyles) expectedKeys.Add("styles.baml");
        if (includeStyleContexts) expectedKeys.Add("stylecontexts.baml");
        if (includeStyleBindings) expectedKeys.Add("stylebindings.baml");
        Check(keys.SetEquals(expectedKeys), "Exact native BAML identities");
        var host = new Host();
        Check(host.Resources.MergedDictionaries.Count == 2, "Two merged dictionaries with the same basename");
        var first = host.Resources.MergedDictionaries[0];
        var second = host.Resources.MergedDictionaries[1];
        var template = (DataTemplate)first["Summary"];
        var otherTemplate = (DataTemplate)second["Summary"];
        Check(template.DataType == typeof(Model) && otherTemplate.DataType == typeof(OtherModel), "Native CLR template keys and types");
        var rowOne = (TextBlock)template.LoadContent();
        var rowTwo = (TextBlock)template.LoadContent();
        var otherRow = (TextBlock)otherTemplate.LoadContent();
        var one = new Model();
        var two = new Model { Name = "second" };
        var other = new OtherModel();
        rowOne.DataContext = one; rowTwo.DataContext = two; otherRow.DataContext = other; Pump();
        Check(rowOne.Text == "initial" && rowTwo.Text == "second" && otherRow.Text == "other", "Three independently typed instances");
        Check(!ReferenceEquals(rowOne, rowTwo) && !ReferenceEquals(
            BindingOperations.GetBindingExpression(rowOne, TextBlock.TextProperty),
            BindingOperations.GetBindingExpression(rowTwo, TextBlock.TextProperty)), "Independent binding lifetimes");
        Check(BindingOperations.GetBinding(rowOne, TextBlock.TextProperty) is { Mode: BindingMode.OneWay } binding
            && binding.Path.Path == "(0)" && binding.Path.PathParameters.Count == 1
            && binding.Path.PathParameters[0] is System.ComponentModel.PropertyDescriptor { Name: "Name" }, "Actual typed descriptor route");
        Check(ReferenceEquals(rowOne.Foreground, first["Accent"]) && ReferenceEquals(rowTwo.Foreground, first["Accent"])
            && ReferenceEquals(otherRow.Foreground, second["Accent"]) && !ReferenceEquals(first["Accent"], second["Accent"]), "Native resource identities and lexical lookup");
        one.Name = "changed"; other.Caption = "other changed"; Pump();
        Check(rowOne.Text == "changed" && rowTwo.Text == "second" && otherRow.Text == "other changed", "Notifications stay in their own model");
        rowOne.DataContext = two; one.Name = "retired"; two.Name = "replacement"; Pump();
        Check(rowOne.Text == "replacement" && rowTwo.Text == "replacement", "Root replacement isolates retired model");
        two.Name = null; Pump();
        Check(rowOne.Text == "none" && rowTwo.Text == "none", "Null leaf uses TargetNullValue");
        rowOne.DataContext = null; Pump();
        Check(rowOne.Text == "unavailable", "Null root uses FallbackValue");
        rowOne.DataContext = new { Name = "duck" }; Pump();
        Check(rowOne.Text == "unavailable", "Wrong root cannot bypass declared model");
        otherRow.DataContext = two; Pump();
        Check(otherRow.Text == "other unavailable", "Sibling templates retain distinct declared types");
        two.Name = "recovered"; rowOne.DataContext = two; otherRow.DataContext = other; Pump();
        Check(rowOne.Text == "recovered" && rowTwo.Text == "recovered" && otherRow.Text == "other changed", "Reattachment recovers all instances");
        var owners = assembly.GetTypes().Where(t => t.Name.StartsWith("__WXSG_NativeResource_", StringComparison.Ordinal)).ToArray();
        Check(owners.Length == 2 + (includeExpressions ? 1 : 0) + (includeVisibility ? 1 : 0) + (includeFormatting ? 1 : 0) + (includeOneTime ? 1 : 0) + (includeStyles ? 1 : 0) + (includeStyleContexts ? 1 : 0) + (includeStyleBindings ? 1 : 0) && owners.All(t => t.BaseType == typeof(object)
            && !typeof(ResourceDictionary).IsAssignableFrom(t)), "Compiler helpers do not subclass dictionaries");
        Check(Application.Current is null && new FrameworkElement[] { host, rowOne, rowTwo, otherRow }.All(e =>
            !e.IsLoaded && PresentationSource.FromVisual(e) is null && !e.IsKeyboardFocusWithin && Window.GetWindow(e) is null),
            "No presented window, Loaded lifecycle or focus");
        Check(!Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Any(p => IsCompiler(Path.GetFileNameWithoutExtension(p)))
            && !AppDomain.CurrentDomain.GetAssemblies().Any(a => IsCompiler(a.GetName().Name ?? "")), "No runtime compiler or Roslyn leak");
        rowOne.DataContext = null; rowTwo.DataContext = null; otherRow.DataContext = null;
        BindingOperations.ClearAllBindings(rowOne); BindingOperations.ClearAllBindings(rowTwo); BindingOperations.ClearAllBindings(otherRow); Pump();
        if (includeExpressions) RunExpressions();
        if (includeVisibility) RunVisibility();
        if (includeFormatting) RunFormatting();
        if (includeOneTime) RunOneTime();
        if (includeStyles) RunStyles();
        if (includeStyleContexts) RunStyleContexts();
        if (includeStyleBindings) RunStyleBindings();
    }
    private static bool IsCompiler(string name) => name.StartsWith("XamlToCSharpGenerator", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase);
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
    private static void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks++; }
}
