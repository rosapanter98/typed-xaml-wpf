using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

[Collection("Compiled binding trace")]
public sealed class ReactiveExpressionRuntimeDiagnosticsTests
{
    private const string ModelName = "NativePrepareFixture.RuntimeModel";
    private const string Markup = """
        <Border x:Name="RuntimeProbe"
                Tag="{wx:Expression 'Indexed + 10 / Divisor', FallbackValue=unavailable}" />
        """;

    private const string Models = """
        namespace NativePrepareFixture;
        public sealed class RuntimeModel : System.ComponentModel.INotifyPropertyChanged
        {
            private readonly int[] values = { 7 };
            private int index;
            private int divisor = 1;
            public bool Cancel { get; set; }
            public bool FailUnexpectedly { get; set; }
            public System.Exception? ObservationFailure { get; set; }
            public int Indexed => ObservationFailure is { } failure ? throw failure
                : Cancel ? throw new System.OperationCanceledException()
                : FailUnexpectedly ? throw new System.InvalidOperationException("Unexpected fixture failure")
                : values[index];
            public int Index
            {
                set { index = value; PropertyChanged?.Invoke(this, new(nameof(Indexed))); }
            }
            public int Divisor
            {
                get => divisor;
                set { divisor = value; PropertyChanged?.Invoke(this, new(nameof(Divisor))); }
            }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Authored_runtime_diagnostics_preserve_fallback_recovery_and_unexpected_failures(bool native)
    {
        var path = native ? @"Views\NativeRuntimeDiagnostics.xaml" : @"Views\SourceGenRuntimeDiagnostics.xaml";
        var fixture = NativeTestSchema.Prepare(Markup, dataType: "local:RuntimeModel", extraSource: Models);
        var input = fixture.Input with { FilePath = path };
        var source = fixture.Compilation;
        var parseOptions = ((CSharpParseOptions)source.SyntaxTrees.First().Options).WithPreprocessorSymbols("TRACE");
        var generated = native ? EmitNative() : EmitSourceGen();
        var authoredAttribute = (IXmlLineInfo)XDocument.Parse(input.Text, System.Xml.Linq.LoadOptions.SetLineInfo)
            .Descendants().Single(element => element.Name.LocalName == "Border").Attribute("Tag")!;
        var evaluator = Assert.Single(generated.SelectMany(tree => tree.GetRoot().DescendantNodes()
            .OfType<ReturnStatementSyntax>()).Where(statement =>
            statement.Expression?.ToString().Contains("__context.@Indexed", StringComparison.Ordinal) == true));
        var mapped = evaluator.GetLocation().GetMappedLineSpan();
        Assert.Equal(path, mapped.Path);
        Assert.Equal(authoredAttribute.LineNumber - 1, mapped.StartLinePosition.Line);

        var getter = Assert.Single(generated.SelectMany(tree => tree.GetRoot().DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>()), member => member.Name.Identifier.ValueText == "Indexed" &&
            member.Expression is IdentifierNameSyntax { Identifier.ValueText: "__source" });
        var mappedGetter = getter.GetLocation().GetMappedLineSpan();
        Assert.Equal(path, mappedGetter.Path);
        Assert.Equal(authoredAttribute.LineNumber - 1, mappedGetter.StartLinePosition.Line);
        var authoredLocation = $"{path}({authoredAttribute.LineNumber},{authoredAttribute.LinePosition})";
        var getterWarning = $"TX0402 Compiled binding at {authoredLocation} (Indexed): Getter failed with IndexOutOfRangeException.";

        using var image = new MemoryStream();
        var output = source.AddSyntaxTrees(generated);
        var emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference =>
            reference.Name?.StartsWith("XamlToCSharpGenerator", StringComparison.Ordinal) == true);

        InSta(() =>
        {
            // WPF can recreate its trace source when the binding engine initializes.
            var target = CreateTarget(assembly, native);
            var traceSource = PresentationTraceSources.DataBindingSource;
            var previousLevel = traceSource.Switch.Level;
            using var listener = new ExpressionListener(path);
            using var observation = new ExpressionListener(path, 402);
            traceSource.Listeners.Add(listener);
            traceSource.Listeners.Add(observation);
            traceSource.Switch.Level = SourceLevels.Verbose;
            try
            {
                var root = Activator.CreateInstance(assembly.GetType(ModelName, throwOnError: true)!)!;
                var binding = Assert.IsType<MultiBinding>(BindingOperations.GetBindingBase(target, FrameworkElement.TagProperty));
                try
                {
                    target.DataContext = root;
                    Pump();
                    Assert.Equal(17, target.Tag);

                    Set(root, "Index", 9);
                    Pump();
                    Assert.Equal("unavailable", target.Tag);
                    Assert.Contains(listener.Entries, entry => entry.Level == TraceEventType.Warning &&
                        entry.Message.Contains("IndexOutOfRangeException", StringComparison.Ordinal));
                    Assert.Contains((TraceEventType.Warning, getterWarning), observation.Entries);

                    Set(root, "Index", 0);
                    Set(root, "Divisor", 0);
                    Pump();
                    Assert.Equal("unavailable", target.Tag);
                    Assert.Contains(listener.Entries, entry => entry.Level == TraceEventType.Warning &&
                        entry.Message.Contains("DivideByZeroException", StringComparison.Ordinal));

                    Set(root, "Divisor", 2);
                    Pump();
                    Assert.Equal(12, target.Tag);

                    listener.Entries.Clear();
                    target.DataContext = new object();
                    Pump();
                    Assert.Equal("unavailable", target.Tag);
                    Assert.Contains(listener.Entries, entry => entry.Level == TraceEventType.Warning &&
                        entry.Message.Contains("DataContext requires type", StringComparison.Ordinal));

                    target.DataContext = null;
                    Pump();
                    Assert.Equal("unavailable", target.Tag);
                    Assert.Contains(listener.Entries, entry => entry.Level == TraceEventType.Verbose &&
                        entry.Message.Contains("unavailable.", StringComparison.Ordinal));
                    Assert.All(listener.Entries, entry => Assert.Contains(
                        authoredLocation, entry.Message, StringComparison.Ordinal));

                    Assert.Same(DependencyProperty.UnsetValue, binding.Converter.Convert([], typeof(object),
                        null!, CultureInfo.InvariantCulture));
                    Set(root, "Cancel", true);
                    Assert.Throws<OperationCanceledException>(() =>
                        binding.Converter.Convert([root], typeof(object), null!, CultureInfo.InvariantCulture));
                    Set(root, "Cancel", false);
                    Set(root, "FailUnexpectedly", true);
                    Assert.Throws<InvalidOperationException>(() =>
                        binding.Converter.Convert([root], typeof(object), null!, CultureInfo.InvariantCulture));

                    var accessor = Assert.Single(binding.Bindings.OfType<Binding>().SelectMany(child =>
                        child.Path?.PathParameters.OfType<PropertyDescriptor>() ?? []), property => property.Name == "Indexed");
                    observation.Entries.Clear();
                    var expected = new IndexOutOfRangeException("Observed CLR getter failure.");
                    Set(root, "ObservationFailure", expected);
                    Assert.Same(expected, Assert.Throws<IndexOutOfRangeException>(() => accessor.GetValue(root)));
                    Assert.Equal((TraceEventType.Warning, getterWarning), Assert.Single(observation.Entries));

                    observation.Entries.Clear();
                    var cancellation = new OperationCanceledException("Observed CLR getter cancellation.");
                    Set(root, "ObservationFailure", cancellation);
                    Assert.Same(cancellation, Assert.Throws<OperationCanceledException>(() => accessor.GetValue(root)));
                    Assert.Empty(observation.Entries);
                }
                finally
                {
                    BindingOperations.ClearBinding(target, FrameworkElement.TagProperty);
                    target.DataContext = null;
                    Assert.False(target.IsLoaded);
                    Assert.Null(PresentationSource.FromVisual(target));
                    Assert.Null(Application.Current);
                }
            }
            finally
            {
                traceSource.Listeners.Remove(observation);
                traceSource.Listeners.Remove(listener);
                traceSource.Switch.Level = previousLevel;
            }
        });

        ImmutableArray<SyntaxTree> EmitNative()
        {
            var result = new WpfNativeBindingCompiler().Prepare(input, source, fixture.Options, TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            Assert.Equal(1, result.BindingCount);
            return [CSharpSyntaxTree.ParseText(result.GeneratedSource, parseOptions, "NativeRuntimeDiagnostics.g.cs")];
        }

        ImmutableArray<SyntaxTree> EmitSourceGen()
        {
            var driver = CSharpGeneratorDriver.Create([new WpfXamlSourceGenerator().AsSourceGenerator()],
                [new XamlText(path, input.Text)], parseOptions, new SourceGenOptions())
                .RunGenerators(source, TestContext.Current.CancellationToken);
            var result = driver.GetRunResult();
            Assert.All(result.Results, generator => Assert.Null(generator.Exception));
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            return result.GeneratedTrees;
        }
    }

    private static Border CreateTarget(Assembly assembly, bool native)
    {
        var viewType = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
        if (native)
        {
            var factory = Assert.Single(viewType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Where(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal)));
            var target = new Border();
            BindingOperations.SetBinding(target, FrameworkElement.TagProperty, Assert.IsType<MultiBinding>(factory.Invoke(null, [0])));
            return target;
        }

        var view = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(viewType));
        viewType.GetMethod("InitializeComponent")!.Invoke(view, null);
        return Assert.IsType<Border>(view.FindName("RuntimeProbe"));
    }

    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void InSta(Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF diagnostics did not complete within 20 seconds.");
        failure?.Throw();
    }

    private sealed class ExpressionListener(string filePath, int eventId = 401) : TraceListener
    {
        public List<(TraceEventType Level, string Message)> Entries { get; } = new();

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (id == eventId && message is not null && message.Contains(filePath, StringComparison.Ordinal))
                Entries.Add((eventType, message));
        }

        public override void Write(string? message) { }
        public override void WriteLine(string? message) { }
    }

    private sealed class XamlText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }

    private sealed class SourceGenOptions : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(new Dictionary<string, string>
        {
            ["build_property.TypedXamlEnabled"] = "true",
            ["build_property.TypedXamlBackend"] = "SourceGen"
        });

        private AnalyzerConfigOptions FileOptions { get; } = new Options(new Dictionary<string, string>
        {
            ["build_metadata.AdditionalFiles.SourceItemGroup"] = "Page"
        });

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => FileOptions;
    }

    private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
