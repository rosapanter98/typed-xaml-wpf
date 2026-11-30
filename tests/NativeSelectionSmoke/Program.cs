using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Wxsg.NativeSelectionSmoke;

internal static class Program
{
    private static int checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var typed = args switch
            {
                ["--typed"] => true,
                ["--classic"] => false,
                _ => throw new ArgumentException("Pass exactly one mode: --typed or --classic.")
            };
            Run(typed);
            Console.WriteLine($"Native selection smoke ({(typed ? "typed" : "classic")}): {checks} checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Native selection smoke failed after {checks} checks: {error}");
            return 1;
        }
        finally
        {
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private static void Run(bool typed)
    {
        Check(HasOnlyViewBaml(), "The assembly must contain exactly one nonempty view.baml entry.");
        Check(!Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll", SearchOption.AllDirectories)
                .Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path))),
            "Compiler and Roslyn assemblies must not be copied to runtime output.");

        var view = new View();
        var caption = view.FindName("Caption") as TextBlock
            ?? throw new InvalidOperationException("The native view did not contain Caption.");
        var binding = BindingOperations.GetBinding(caption, TextBlock.TextProperty);
        var facadePresent = Assembly.GetExecutingAssembly().GetTypes().Any(type => typeof(MarkupExtension).IsAssignableFrom(type));
        var routeMatches = binding is not null && binding.Converter is null
            && BindingOperations.GetMultiBinding(caption, TextBlock.TextProperty) is null && facadePresent == typed;
        if (routeMatches)
        {
            routeMatches = typed
                ? binding!.Mode == BindingMode.OneWay && binding.Path.Path == "(0)"
                    && binding.Path.PathParameters.Count == 1
                    && binding.Path.PathParameters[0] is PropertyDescriptor { Name: "Name" }
                : binding!.Path.Path == "Name" && binding.Path.PathParameters.Count == 0;
        }
        Check(routeMatches, "The binding route and compiled factory facade must match the requested typed or classic mode.");

        var first = new SmokeModel();
        view.DataContext = first;
        Pump();
        Check(caption.Text == "initial" && ReferenceEquals(BindingOperations.GetBindingExpression(caption, TextBlock.TextProperty)?.DataItem, first),
            "The compatible initial model must supply the native binding value.");
        first.Name = "notified";
        Pump();
        Check(caption.Text == "notified" && ReferenceEquals(binding, BindingOperations.GetBinding(caption, TextBlock.TextProperty)),
            "Name notifications must update the same binding.");

        var replacement = new SmokeModel { Name = "replacement" };
        view.DataContext = replacement;
        Pump();
        first.Name = "stale source";
        Pump();
        Check(caption.Text == "replacement" && ReferenceEquals(BindingOperations.GetBindingExpression(caption, TextBlock.TextProperty)?.DataItem, replacement),
            "Replacing the root must isolate the target from old-model notifications.");

        view.DataContext = null;
        Pump();
        var cleared = caption.Text.Length == 0;
        replacement.Name = "while detached";
        Pump();
        var stayedClear = caption.Text.Length == 0;
        view.DataContext = replacement;
        Pump();
        Check(cleared && stayedClear && caption.Text == "while detached"
                && ReferenceEquals(BindingOperations.GetBindingExpression(caption, TextBlock.TextProperty)?.DataItem, replacement),
            "Clearing and restoring a compatible root must safely resume binding.");
        Check(Application.Current is null
                && new FrameworkElement[] { view, caption }.All(element => !element.IsLoaded
                    && Window.GetWindow(element) is null && PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin)
                && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
            "Verification must stay unpresented, unloaded, unfocused and free of loaded compiler assemblies.");
    }

    private static bool HasOnlyViewBaml()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NativeSelectionSmoke.g.resources")
            ?? throw new InvalidOperationException("Native WPF resources are missing.");
        using var reader = new ResourceReader(stream);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is not string key || !key.EndsWith(".baml", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Value is not Stream { Length: > 0 }) throw new InvalidDataException("An embedded BAML entry is empty or is not a stream: " + key);
            if (!keys.Add(key.Replace('\\', '/').ToLowerInvariant())) throw new InvalidDataException("Duplicate normalized BAML key: " + key);
        }
        return keys.SetEquals(["view.baml"]);
    }

    private static bool IsCompiler(string name)
        => name.StartsWith("XamlToCSharpGenerator", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Mono.Cecil", StringComparison.OrdinalIgnoreCase);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
    }
}
