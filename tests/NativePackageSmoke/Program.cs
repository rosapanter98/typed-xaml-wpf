using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Wxsg.NativePackageSmoke.Models;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static int checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
#if NATIVE_PACKAGE_ROADMAP_PROBE
            if (args is ["--focus-private", string desktop, string receipt])
                return RunPrivateFocus(desktop, receipt);
#endif
            if (args.Length == 1 && args[0] == "--background-notifications")
            {
                RunBackgroundNotifications();
                Console.WriteLine($"Native background notifications: {checks} checks passed.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--column-read-bindings")
            {
                RunColumnReadBindings();
                Console.WriteLine($"Native column reads: {checks} checks passed.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--data-trigger-reads")
            {
                RunDataTriggerReads();
                Console.WriteLine($"Native data trigger reads: {checks} checks passed.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--data-trigger-expressions")
            {
                RunDataTriggerExpressions();
                Console.WriteLine($"Native data trigger expressions: {checks} checks passed.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--enum-expressions")
            {
                RunEnumExpressions();
                Console.WriteLine($"Native enum expressions: {checks} checks passed.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--compact-grid")
            {
                RunCompactGrid();
                Console.WriteLine($"Native compact Grid: {checks} checks passed.");
                return 0;
            }
            if (args is ["--stack-panel-spacing"])
            {
                RunStackPanelSpacing();
                Console.WriteLine($"Native StackPanel spacing: {checks} checks passed.");
                return 0;
            }
            if (args is ["--template-type"] or ["--template-type", "--stock-dictionary"])
            {
                RunInferredTemplateType(stockDictionary: args.Length == 2);
                Console.WriteLine($"Native template type inference: {checks} checks passed.");
                return 0;
            }
            if (args is ["--binding-default"])
            {
                RunDefaultBindingMode();
                Console.WriteLine($"Native binding metadata defaults: {checks} checks passed.");
                return 0;
            }
            if (args is ["--runtime-diagnostics", var authoredPath])
            {
                RunRuntimeDiagnostics(authoredPath);
                Console.WriteLine($"Native runtime diagnostics: {checks} checks passed.");
                return 0;
            }
            Run(args);
            Console.WriteLine($"Native package smoke: {checks} checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Native package smoke failed after {checks} checks: {error}");
            return 1;
        }
        finally
        {
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private static void RunRuntimeDiagnostics(string authoredPath)
    {
        const string probeName = "RuntimeDiagnosticProbe";
        var namespaces = new XmlNamespaceManager(new NameTable());
        namespaces.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        namespaces.AddNamespace("wx", "urn:typed-xaml");
        var context = new XmlParserContext(namespaces.NameTable, namespaces, null, XmlSpace.None);
        using var reader = XmlReader.Create(authoredPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }, context);
        var authored = XDocument.Load(reader, System.Xml.Linq.LoadOptions.SetLineInfo);
        var attribute = AuthoredAttribute(probeName, "Tag");
        var formattingAttribute = AuthoredAttribute("RuntimeFormattingProbe", "Text");
        var formatArgsAttribute = AuthoredAttribute("RuntimeFormatArgsProbe", "Text");
        var location = $"{authoredPath}({attribute.LineNumber},{attribute.LinePosition})";
        var formattingLocation = $"{authoredPath}({formattingAttribute.LineNumber},{formattingAttribute.LinePosition})";
        var formatArgsLocation = $"{authoredPath}({formatArgsAttribute.LineNumber},{formatArgsAttribute.LinePosition})";

        IXmlLineInfo AuthoredAttribute(string name, string property) => (IXmlLineInfo)authored.Descendants()
            .Single(element => (string?)element.Attribute(XName.Get("Name", namespaces.LookupNamespace("x")!)) == name)
            .Attribute(property)!;

        var model = new SmokeModel();
        var view = new SelectedView { DataContext = model };
        var probe = Find<Border>(view, probeName);
        var formatted = Find<TextBlock>(view, "RuntimeFormattingProbe");
        var formatArgs = Find<TextBlock>(view, "RuntimeFormatArgsProbe");
        Pump();
        Check(HasBaml("selectedview.baml") && Equals(probe.Tag, 7),
            "The installed package must load the expression from BAML and evaluate its healthy branch.");
        var binding = BindingOperations.GetMultiBinding(probe, FrameworkElement.TagProperty)
            ?? throw new InvalidOperationException("The packaged expression must create a MultiBinding.");
        var observer = binding.Bindings.OfType<Binding>()
            .Where(child => child.Path is not null)
            .SelectMany(child => child.Path.PathParameters.OfType<PropertyDescriptor>())
            .Single(property => property.Name == nameof(SmokeModel.DiagnosticValue));

        var traceSource = PresentationTraceSources.DataBindingSource;
        var previousLevel = traceSource.Switch.Level;
        using var messages = new StringWriter();
        using var listener = new TextWriterTraceListener(messages);
        traceSource.Listeners.Add(listener);
        traceSource.Switch.Level = SourceLevels.Warning;
        try
        {
            // The false condition keeps the evaluator from reading DiagnosticValue.
            // WPF still reads it through the notification child.
            model.DiagnosticValueFails = true;
            Pump();
            Check(Equals(probe.Tag, 7) && messages.ToString().Contains(
                $"TX0402 Compiled binding at {location} (DiagnosticValue): Getter failed with ArgumentOutOfRangeException.",
                StringComparison.Ordinal),
                "WPF's notification getter must trace its exact authored XAML location while the healthy branch stays active.");
            Check(!messages.ToString().Contains($"TX0401 Reactive expression at {location}:", StringComparison.Ordinal),
                "The healthy evaluator must not report a failure caused only by its notification child.");

            bool mappedGetter = false;
            try
            {
                _ = observer.GetValue(model);
            }
            catch (ArgumentOutOfRangeException error)
            {
                mappedGetter = new StackTrace(error, fNeedFileInfo: true).GetFrames().Any(frame =>
                    Path.GetFileName(frame.GetFileName()) == Path.GetFileName(authoredPath) &&
                    frame.GetFileLineNumber() == attribute.LineNumber);
            }
            Check(mappedGetter, "The package-built observer's PDB must map its throwing getter to the XAML attribute.");

            model.ReadDiagnosticValue = true;
            Pump();
            Check(Equals(probe.Tag, "unavailable") && messages.ToString().Contains(
                $"TX0401 Reactive expression at {location}: Evaluation failed with ArgumentOutOfRangeException.",
                StringComparison.Ordinal),
                "When the evaluator reads the faulty getter, its authored trace and WPF fallback must appear.");
            model.DiagnosticValueFails = false;
            Pump();
            Check(Equals(probe.Tag, 19), "The expression must recover when the observer's property changes.");

            Check(formatted.Text == "ready", "The packaged expression must format its healthy value for a text target.");
            model.FormattedDiagnosticValue = new DiagnosticLabel(null);
            Pump();
            Check(formatted.Text == "unavailable" && messages.ToString().Contains(
                $"TX0401 Reactive expression at {formattingLocation}: Evaluation failed with FormatException.",
                StringComparison.Ordinal), "A failed text conversion must use WPF fallback and trace the authored expression.");
            model.FormattedDiagnosticValue = new DiagnosticLabel("restored");
            Pump();
            Check(formatted.Text == "restored", "A healthy replacement must recover the packaged expression.");

            Check(formatArgs.Text == "Row ready", "A populated argument array must format the packaged expression.");
            model.DiagnosticFormatArgs = null;
            Pump();
            Check(formatArgs.Text == "unavailable" && messages.ToString().Contains(
                $"TX0401 Reactive expression at {formatArgsLocation}: Evaluation failed with FormatException.",
                StringComparison.Ordinal), "A null argument array must trace the authored expression and trigger WPF fallback.");
            model.DiagnosticFormatArgs = [null];
            Pump();
            Check(formatArgs.Text == "Row ", "A null element in a valid array must format normally.");
            model.DiagnosticFormatArgs = ["restored"];
            Pump();
            Check(formatArgs.Text == "Row restored", "A valid array must restore the packaged expression.");
            Check(Application.Current is null && PresentationSource.FromVisual(probe) is null && !probe.IsKeyboardFocusWithin,
                "The runtime diagnostics check must remain detached and unfocused.");
        }
        finally
        {
            BindingOperations.ClearBinding(probe, FrameworkElement.TagProperty);
            BindingOperations.ClearBinding(formatted, TextBlock.TextProperty);
            BindingOperations.ClearBinding(formatArgs, TextBlock.TextProperty);
            view.DataContext = null;
            traceSource.Listeners.Remove(listener);
            traceSource.Switch.Level = previousLevel;
        }
    }

    private static void RunDefaultBindingMode()
    {
        var view = new SelectedView();
        var model = new SmokeModel { Name = "initial" };
        view.DataContext = model;
        var editor = Find<TextBox>(view, "MetadataDefaultEditor");
        var display = Find<TextBlock>(view, "MetadataDefaultDisplay");
        var oneWay = Find<TextBox>(view, "MetadataExplicitOneWay");
        Pump();

        Check(BindingOperations.GetBinding(editor, TextBox.TextProperty)?.Mode == BindingMode.Default &&
            BindingOperations.GetBinding(display, TextBlock.TextProperty)?.Mode == BindingMode.Default &&
            BindingOperations.GetBinding(oneWay, TextBox.TextProperty)?.Mode == BindingMode.OneWay,
            "An omitted canonical mode must defer to WPF, and an explicit OneWay must be retained.");
        Check(editor.Text == "initial" && display.Text == "initial" && oneWay.Text == "initial",
            "The three bindings must read the source.");
        editor.SetCurrentValue(TextBox.TextProperty, "edited");
        Pump();
        Check(model.Name == "edited" && display.Text == "edited",
            "WPF's two-way TextBox metadata must write through the compiled descriptor.");
        oneWay.SetCurrentValue(TextBox.TextProperty, "display only");
        Pump();
        Check(model.Name == "edited", "Explicit OneWay must prevent writes to the model.");
    }

    private static void RunInferredTemplateType(bool stockDictionary)
    {
        var key = new DataTemplateKey(typeof(SmokeModel));
        var selectedDescriptor = CheckInferredTemplate(new SelectedView(), "selected template");
        CheckInferredTemplate(new NativeView(), "dictionary template", selectedDescriptor, stockDictionary);

        PropertyDescriptor? CheckInferredTemplate(FrameworkElement owner, string marker,
            PropertyDescriptor? sharedWith = null, bool stock = false)
        {
            var template = owner.TryFindResource(key) as DataTemplate;
            Check(template?.DataType is Type type && type == typeof(SmokeModel),
                $"WPF must resolve the {marker} by its implicit DataTemplateKey.");

            var target = (TextBlock)template!.LoadContent();
            var binding = BindingOperations.GetBinding(target, TextBlock.TextProperty);
            var descriptor = binding?.Path.PathParameters.OfType<PropertyDescriptor>().SingleOrDefault();
            if (stock)
            {
                Check(Equals(target.Tag, marker) && binding is { Mode: BindingMode.OneWay, Path.Path: nameof(SmokeModel.Name) }
                    && binding.Path.PathParameters.Count == 0,
                    $"The {marker} must use the authored stock WPF path after opt-out.");
            }
            else
            {
                Check(Equals(target.Tag, marker) && descriptor?.ComponentType == typeof(SmokeModel) &&
                    descriptor.PropertyType == typeof(string) && descriptor.IsReadOnly && !descriptor.GetType().IsVisible &&
                    (sharedWith is null || (descriptor.GetType() == sharedWith.GetType() && !descriptor.Equals(sharedWith))),
                    $"The {marker} must use its own instance of the assembly's internal typed property descriptor.");
            }

            var first = new SmokeModel { Name = "first" };
            target.DataContext = first;
            Pump();
            bool initialRead = target.Text == "first";
            first.Name = "first updated";
            Pump();
            bool liveRead = target.Text == "first updated";

            var second = new SmokeModel { Name = "replacement" };
            target.DataContext = second;
            Pump();
            bool replacementRead = target.Text == "replacement";
            first.Name = "retired";
            second.Name = "replacement updated";
            Pump();
            Check(initialRead && liveRead && replacementRead && target.Text == "replacement updated",
                $"The {marker} must observe live values and a replacement DataContext.");
            return descriptor;
        }
    }

    private static void RunCompactGrid()
    {
        var selected = new SelectedView();
        var grid = Find<Grid>(selected, "CompactLayout");
        var child = Find<Border>(selected, "CompactLayoutChild");
        var stock = Find<Border>(selected, "StockLayoutChild");
        Check(grid.RowDefinitions.Select(row => row.Height).SequenceEqual(
                [GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(24)]) &&
            grid.ColumnDefinitions.Select(column => column.Width).SequenceEqual(
                [new GridLength(2, GridUnitType.Star), new GridLength(120), new GridLength(1, GridUnitType.Star)]),
            "Compact definitions must load as the ordered native WPF Grid lengths.");
        Check(Grid.GetRow(child) == 1 && Grid.GetColumn(child) == 1 &&
            Grid.GetRowSpan(child) == 2 && Grid.GetColumnSpan(child) == 2,
            "Grid shorthand must load as native attached placement, even with a prefixed child.");
        Check(Grid.GetRow(stock) == 2 && Grid.GetColumn(stock) == 0 &&
            Grid.GetRowSpan(stock) == 1 && Grid.GetColumnSpan(stock) == 1,
            "The authored stock Grid placement and default spans must survive.");
    }

    private static void RunStackPanelSpacing()
    {
        var view = new SelectedView();
        AssertStockSpacing(view, "HorizontalSpacing");
        AssertStockSpacing(view, "VerticalSpacing");
    }

    private static void AssertStockSpacing(SelectedView view, string variant)
    {
        var typed = (StackPanel)((DataTemplate)view.Resources["Typed" + variant]).LoadContent();
        var stock = (StackPanel)((DataTemplate)view.Resources["Stock" + variant]).LoadContent();
        var typedChildren = typed.Children.Cast<FrameworkElement>().ToArray();
        var stockChildren = stock.Children.Cast<FrameworkElement>().ToArray();
        Check(typed.GetType() == typeof(StackPanel) && typed.Orientation == stock.Orientation &&
            typed.FlowDirection == stock.FlowDirection, variant + " must use stock WPF layout.");
        Check(typedChildren.Select(child => child.Name).SequenceEqual(stockChildren.Select(child => child.Name)),
            variant + " must preserve the authored children and their order.");
        Check(typedChildren.Select(child => child.Margin).SequenceEqual(stockChildren.Select(child => child.Margin)),
            variant + " must produce the stock local margins.");

        Check(typedChildren.Zip(stockChildren).All(pair =>
                Equals(pair.First.ReadLocalValue(FrameworkElement.MarginProperty),
                    pair.Second.ReadLocalValue(FrameworkElement.MarginProperty))),
            variant + " must use the same local margin values and style precedence.");
        var typedHost = ArrangeStackPanel(typed);
        var stockHost = ArrangeStackPanel(stock);
        Check(typed.DesiredSize == stock.DesiredSize && typedChildren.Zip(stockChildren).All(pair =>
                pair.First.Visibility == pair.Second.Visibility && pair.First.RenderSize == pair.Second.RenderSize &&
                (pair.First.Visibility == Visibility.Collapsed ||
                    pair.First.TranslatePoint(new Point(), typedHost) == pair.Second.TranslatePoint(new Point(), stockHost))),
            variant + " must measure and arrange like the stock view.");
    }

    private static Grid ArrangeStackPanel(StackPanel panel)
    {
        var host = new Grid { FlowDirection = FlowDirection.LeftToRight };
        host.Children.Add(panel);
        var size = new Size(160, 120);
        host.Measure(size);
        host.Arrange(new Rect(size));
        return host;
    }

    private static void Run(string[] args)
    {
        var membership = ParseMembership(args);
        Check(HasBaml("selectedview.baml", "nativeview.baml", "resources.baml"),
            "All three pages must be embedded as nonempty native BAML.");
        Check(!Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll", SearchOption.AllDirectories)
                .Any(path => IsCompiler(Path.GetFileNameWithoutExtension(path))),
            "Compiler and Roslyn assemblies must not be copied to runtime output.");

        var selected = new SelectedView();
        var native = new NativeView();
        var typedCaption = Find<MappedText>(selected, "Caption");
        var ready = Find<Border>(selected, "Ready");
        var nativeCaption = Find<TextBlock>(native, "Caption");
        var accent = (SolidColorBrush)native.FindResource("Accent");
        Check(native.FindResource("MappedModel") is SmokeModel { Name: "mapped resource" }
                && accent.Color == Color.FromRgb(0x33, 0x66, 0x99)
                && ReferenceEquals(accent, nativeCaption.Foreground),
            "Mapped classless resources and stock-page StaticResource must retain their values and identity.");

        var first = new SmokeModel();
        selected.DataContext = first;
        native.DataContext = first;
        Pump();
        Check(nativeCaption.Text == "initial"
                && BindingOperations.GetBinding(nativeCaption, TextBlock.TextProperty)?.Path.Path == "Name",
            "The explicitly unselected page must keep its ordinary native Binding.");
        Check(typedCaption.Text == "initial" && Equals(ready.Tag, true)
                && BindingOperations.IsDataBound(typedCaption, TextBlock.TextProperty),
            "The selected page must execute its typed binding and inline expression.");

        first.Name = string.Empty;
        Pump();
        var emptyNameObserved = Equals(ready.Tag, false);
        first.Name = " ";
        Pump();
        var whitespaceNameObserved = Equals(ready.Tag, true);
        first.Name = null!;
        Pump();
        var nullNameObserved = Equals(ready.Tag, true);
        first.Name = "initial";
        Pump();

        first.Name = "notified";
        first.IsBusy = true;
        Pump();
        var busyObserved = Equals(ready.Tag, false);
        first.IsBusy = false;
        first.Count = 0;
        Pump();
        var countObserved = Equals(ready.Tag, false);
        first.Count = 3;
        Pump();
        Check(typedCaption.Text == "notified" && nativeCaption.Text == "notified"
                && emptyNameObserved && whitespaceNameObserved && nullNameObserved
                && busyObserved && countObserved && Equals(ready.Tag, true),
            "All expression inputs and both binding paths must observe notifications, including empty/null/whitespace Name values.");

        var second = new SmokeModel { Name = "replacement" };
        selected.DataContext = second;
        native.DataContext = second;
        first.Name = "stale";
        first.IsBusy = true;
        Pump();
        Check(typedCaption.Text == "replacement" && nativeCaption.Text == "replacement" && Equals(ready.Tag, true),
            "Root replacement must detach the old model.");

        var wrong = new WrongRoot();
        selected.DataContext = wrong;
        native.DataContext = wrong;
        Pump();
        Check(typedCaption.Text == "unavailable" && ready.Tag is null && nativeCaption.Text == "dynamic root",
            "Typed paths must reject an incompatible root while ordinary Binding remains dynamic.");

        selected.DataContext = null;
        Pump();
        var nullRejected = typedCaption.Text == "unavailable" && ready.Tag is null;
        selected.DataContext = second;
        native.DataContext = second;
        second.Name = "recovered";
        Pump();
        Check(nullRejected && typedCaption.Text == "recovered" && nativeCaption.Text == "recovered" && Equals(ready.Tag, true),
            "A null root must be safe, and a compatible replacement must resume observation.");

        var template = (DataTemplate)native.FindResource("Summary");
        var rowOne = (TextBlock)template.LoadContent();
        var rowTwo = (TextBlock)template.LoadContent();
        var rowModel = new SmokeModel { Name = "other row" };
        rowOne.DataContext = second;
        rowTwo.DataContext = rowModel;
        Pump();
        Check(template.DataType is Type type && type == typeof(SmokeModel)
                && !ReferenceEquals(rowOne, rowTwo)
                && rowOne.Text == "recovered" && rowTwo.Text == "other row"
                && ReferenceEquals(rowOne.Foreground, accent) && ReferenceEquals(rowTwo.Foreground, accent),
            "Native template instances must retain mapped type identity, independent bindings and static resources.");

        rowOne.DataContext = rowModel;
        second.Name = "old row";
        rowModel.Name = "live row";
        Pump();
        Check(rowOne.Text == "live row" && rowTwo.Text == "live row" && typedCaption.Text == "old row",
            "Detached template bindings must observe updates and root replacement independently.");
#if NATIVE_PACKAGE_ROADMAP_PROBE
        RunRoadmapBindings();
#endif
        Check(Application.Current is null
                && new FrameworkElement[] { selected, native, typedCaption, ready, nativeCaption, rowOne, rowTwo }
                    .All(element => PresentationSource.FromVisual(element) is null && !element.IsKeyboardFocusWithin)
                && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
            "The smoke test must remain unpresented, unfocused and free of loaded compiler assemblies.");

        if (membership is not null)
        {
            var brushMatches = membership.HasExtraBrush
                ? native.Background is SolidColorBrush brush && brush.Color.ToString() == "#FF8844CC"
                    && ReferenceEquals(brush, native.FindResource("ExtraBrush"))
                : native.Background is null && native.TryFindResource("ExtraBrush") is null;
            Check(ReadBamlKeys().SetEquals(membership.BamlKeys) && brushMatches,
                "The exact BAML membership and ExtraBrush identity or absence must match the requested phase.");
        }
    }

    private static MembershipExpectation? ParseMembership(string[] args)
    {
        if (args.Length == 0) return null;
        if (args.Length != 2)
            throw new ArgumentException("Membership mode requires --baml-keys=... and --extra-brush=FF8844CC|none.");
        string? keys = null;
        string? color = null;
        foreach (var argument in args)
        {
            if (argument.StartsWith("--baml-keys=", StringComparison.Ordinal))
            {
                if (keys is not null) throw new ArgumentException("Duplicate --baml-keys flag.");
                keys = argument["--baml-keys=".Length..];
            }
            else if (argument.StartsWith("--extra-brush=", StringComparison.Ordinal))
            {
                if (color is not null) throw new ArgumentException("Duplicate --extra-brush flag.");
                color = argument["--extra-brush=".Length..];
            }
            else throw new ArgumentException("Unknown membership flag: " + argument);
        }
        if (keys is null || color is null)
            throw new ArgumentException("Both --baml-keys and --extra-brush are required.");
        if (color is not ("FF8844CC" or "none"))
            throw new ArgumentException("--extra-brush must be FF8844CC or none.");
        var expected = keys.Split(',');
        if (expected.Any(key => key.Length == 0 || key != NormalizeBamlKey(key)
                || !key.EndsWith(".baml", StringComparison.Ordinal))
            || expected.Distinct(StringComparer.Ordinal).Count() != expected.Length)
            throw new ArgumentException("--baml-keys must contain distinct nonempty lowercase forward-slash .baml keys.");
        return new(expected, color == "FF8844CC");
    }

    private static bool HasBaml(params string[] names) => names.All(ReadBamlKeys().Contains);

    private static string NormalizeBamlKey(string key) => key.Replace('\\', '/').ToLowerInvariant();

    private static HashSet<string> ReadBamlKeys()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("NativePackageSmoke.g.resources")
            ?? throw new InvalidOperationException("Native WPF resources are missing.");
        using var reader = new ResourceReader(stream);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is not string key || !key.EndsWith(".baml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (entry.Value is not Stream { Length: > 0 })
                throw new InvalidDataException("An embedded BAML entry is empty or is not a stream: " + key);
            if (!found.Add(NormalizeBamlKey(key)))
                throw new InvalidDataException("Duplicate normalized BAML key: " + key);
        }
        return found;
    }

    private sealed record MembershipExpectation(string[] BamlKeys, bool HasExtraBrush);

    private static bool IsCompiler(string name)
        => name.StartsWith("XamlToCSharpGenerator", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Mono.Cecil", StringComparison.OrdinalIgnoreCase);

    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement
        => root.FindName(name) as T
            ?? throw new InvalidOperationException($"Missing {typeof(T).Name} named {name}.");

    private static void RunBackgroundNotifications()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var uiThread = Environment.CurrentManagedThreadId;
        var eventThreads = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var workerThreads = new List<int>();
        var dispatcherErrors = new List<Exception>();
        DispatcherUnhandledExceptionEventHandler recordError = (_, error) =>
        {
            dispatcherErrors.Add(error.Exception);
            error.Handled = true;
        };
        dispatcher.UnhandledException += recordError;
        var selected = new SelectedView();
        var native = new NativeView();
        var typed = Find<MappedText>(selected, "Caption");
        var generated = Find<Border>(selected, "Ready");
        var ordinary = Find<TextBlock>(native, "Caption");
        var oracle = new Border();
        var multi = new MultiBinding { Mode = BindingMode.OneWay, Converter = new BackgroundBoolConverter() };
        multi.Bindings.Add(new Binding(nameof(SmokeModel.IsBusy)));
        multi.Bindings.Add(new Binding(nameof(SmokeModel.Count)));
        BindingOperations.SetBinding(oracle, Border.TagProperty, multi);
        var targets = new (FrameworkElement Element, DependencyProperty Property)[]
        {
            (typed, TextBlock.TextProperty), (generated, Border.TagProperty),
            (ordinary, TextBlock.TextProperty), (oracle, Border.TagProperty)
        };
        var bindings = targets.Select(target => (target.Element, target.Property,
            Binding: BindingOperations.GetBindingBase(target.Element, target.Property)
                ?? throw new InvalidOperationException("Missing notification probe binding."))).ToArray();
        var first = new SmokeModel();
        var second = new SmokeModel { Name = "new-root" };
        System.ComponentModel.PropertyChangedEventHandler recordEvent = (_, _) => eventThreads.Enqueue(Environment.CurrentManagedThreadId);
        first.PropertyChanged += recordEvent;
        second.PropertyChanged += recordEvent;
        void Idle() => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle,
            System.Threading.CancellationToken.None, TimeSpan.FromSeconds(2));
        void Root(SmokeModel? source) => selected.DataContext = native.DataContext = oracle.DataContext = source;
        void Worker(Action mutation)
        {
            var thread = 0;
            var task = System.Threading.Tasks.Task.Run(() => { thread = Environment.CurrentManagedThreadId; mutation(); });
            if (!task.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("ViewModel notification worker did not finish.");
            task.GetAwaiter().GetResult();
            if (thread == uiThread) throw new InvalidOperationException("ViewModel mutation did not run on a worker.");
            workerThreads.Add(thread);
        }
        void State(SmokeModel source, string name, bool ready)
        {
            bool Matches() => typed.Text == name && ordinary.Text == name
                && Equals(generated.Tag, ready) && Equals(oracle.Tag, ready)
                && ReferenceEquals(BindingOperations.GetBindingExpression(typed, TextBlock.TextProperty)?.DataItem, source)
                && ReferenceEquals(BindingOperations.GetBindingExpression(ordinary, TextBlock.TextProperty)?.DataItem, source);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                Idle();
                if (!Matches()) continue;
                Idle();
                if (Matches()) return;
            }
            throw new TimeoutException($"Background bindings did not converge to {name}, ready={ready}.");
        }
        void Clear()
        {
            foreach (var target in targets) BindingOperations.ClearBinding(target.Element, target.Property);
            Root(null);
            Idle(); Idle();
        }
        bool Cleared() => typed.Text == string.Empty && ordinary.Text == string.Empty
            && generated.Tag is null && oracle.Tag is null
            && targets.All(target => !BindingOperations.IsDataBound(target.Element, target.Property));
        try
        {
            Root(first);
            State(first, "initial", true);
            Worker(() => first.Name = "worker-name");
            State(first, "worker-name", true);
            Check(true, "Worker notifications update compiled and ordinary paths.");

            Worker(() => first.IsBusy = true); State(first, "worker-name", false);
            Worker(() => first.IsBusy = false); State(first, "worker-name", true);
            Check(true, "Worker IsBusy notifications independently update both expression routes.");

            Worker(() => first.Count = 0); State(first, "worker-name", false);
            Worker(() => first.Count = 3); State(first, "worker-name", true);
            Check(true, "Worker Count notifications independently update both expression routes.");

            Worker(() => { first.Name = "queued-old"; first.IsBusy = true; first.Count = 0; });
            if (typed.Text != "worker-name" || ordinary.Text != "worker-name")
                throw new InvalidOperationException("The old-root notification was not queued before replacement.");
            Root(second);
            Worker(() => { first.Name = "stale"; second.Name = "new-worker"; second.Count = 4; });
            State(second, "new-worker", true);
            Check(true, "Queued and subsequent old-root worker notifications do not overwrite the replacement.");

            Worker(() => second.Name = "queued-before-clear");
            Clear();
            if (!Cleared()) throw new InvalidOperationException("Cleared notification targets retained bindings or values.");
            Worker(() => { first.Name = "retired-first"; second.Name = "retired-second"; second.Count = 0; });
            Idle(); Idle();
            if (!Cleared()) throw new InvalidOperationException("Retired sources changed cleared targets.");
            foreach (var target in bindings) BindingOperations.SetBinding(target.Element, target.Property, target.Binding);
            Root(second);
            Worker(() => { second.Name = "reattached"; second.IsBusy = false; second.Count = 2; });
            State(second, "reattached", true);
            Check(true, "Cleared bindings ignore retired notifications and can observe a reattached source.");

            Clear();
            Check(workerThreads.Count > 0 && eventThreads.Count > 0
                && eventThreads.All(thread => thread != uiThread && workerThreads.Contains(thread))
                && dispatcherErrors.Count == 0 && Application.Current is null
                && new FrameworkElement[] { selected, native, typed, generated, ordinary, oracle }.All(element =>
                    !element.IsLoaded && PresentationSource.FromVisual(element) is null
                    && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null),
                "The probe raises INPC on workers without dispatcher errors, presentation or focus.");
        }
        finally
        {
            try { Clear(); }
            finally
            {
                first.PropertyChanged -= recordEvent;
                second.PropertyChanged -= recordEvent;
                dispatcher.UnhandledException -= recordError;
            }
        }
        if (dispatcherErrors.Count != 0)
            throw new AggregateException("Background notification dispatcher or cleanup failed.", dispatcherErrors);
    }

    private sealed class BackgroundBoolConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.Length == 2 && values[0] is bool busy && values[1] is int count
                ? !busy && count > 0 : DependencyProperty.UnsetValue;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }


    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
        checks++;
    }
}
