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
using XamlToCSharpGenerator.Core.Models;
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
        public enum SwitchChoice { Zero, One }
        public sealed class RuntimeModel : System.ComponentModel.INotifyPropertyChanged
        {
            private readonly int[] values = { 7 };
            private int index;
            private int divisor = 1;
            private bool? isReady;
            public bool? IsReady
            {
                get => isReady;
                set
                {
                    isReady = value;
                    PropertyChanged?.Invoke(this, new(nameof(IsReady)));
                }
            }
            public int? NullableCount => Divisor;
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
            public SwitchChoice Choice => (SwitchChoice)Divisor;
            public int Divisor
            {
                get => divisor;
                set
                {
                    divisor = value;
                    PropertyChanged?.Invoke(this, new(nameof(Divisor)));
                    PropertyChanged?.Invoke(this, new(nameof(Choice)));
                }
            }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nullable_value_expression_uses_the_Wpf_target_null_replacement(bool native)
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border x:Name="RuntimeProbe" IsEnabled="{wx:Expression IsReady, TargetNullValue=False, FallbackValue=True}" />
            """, dataType: "local:RuntimeModel", extraSource: Models);
        var parseOptions = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        var generated = Generate(fixture, fixture.Input, parseOptions, native);

        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(generated).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());

        InSta(() =>
        {
            var target = CreateTarget(assembly, native, UIElement.IsEnabledProperty);
            var model = Activator.CreateInstance(assembly.GetType(ModelName, throwOnError: true)!)!;
            var isReady = model.GetType().GetProperty("IsReady")!;
            target.DataContext = model;
            foreach (var state in new bool?[] { null, true, false, null })
            {
                isReady.SetValue(model, state);
                Pump();
                Assert.Equal(state ?? false, target.IsEnabled);
            }
        });
    }

    [Theory]
    [InlineData("IsReady", "cannot be assigned")]
    [InlineData("IsReady, FallbackValue=False", "cannot be assigned")]
    [InlineData("IsReady, TargetNullValue={x:Null}", "TargetNullValue cannot be converted")]
    [InlineData("IsReady, TargetNullValue=maybe", "TargetNullValue cannot be converted")]
    [InlineData("NullableCount, TargetNullValue=False", "cannot be assigned")]
    public void Nullable_value_expression_requires_a_valid_replacement_and_compatible_value(string expression, string message)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Border IsEnabled="{wx:Expression {{expression}}}" />
            """, dataType: "local:RuntimeModel", extraSource: Models);
        fixture.AssertFailure("TX0201");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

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
        var generated = Generate(fixture, input, parseOptions, native);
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

    }

    [Theory]
    [InlineData(true, "Divisor switch { 1 => 7 }", false, 7, "unavailable")]
    [InlineData(false, "Divisor switch { 1 => 7 }", false, 7, "unavailable")]
    [InlineData(true, "Divisor switch { 1 => 7, var _ when Divisor is > 2 => 8 }", false, 7, "unavailable")]
    [InlineData(true, "Choice switch { SwitchChoice.Zero => 7, SwitchChoice.One => 7 }", false, 7, "unavailable")]
    [InlineData(true, "(Divisor switch { 1 => 7 }) + 3", true, 10d, 1d)]
    [InlineData(true, "Divisor switch { 1 => (string)null }", false, "matched", "unavailable")]
    [InlineData(true, "Divisor switch { 1 => 7, var _ => 9 }", false, 7, 9)]
    [InlineData(false, "Divisor switch { 1 => 7, var _ => 9 }", false, 7, 9)]
    public void Switch_fallback_handles_only_unmatched_values(bool native, string expression, bool numericTarget,
        object matched, object unmatched)
    {
        const string path = @"Views\SwitchFallback.xaml";
        var property = numericTarget ? FrameworkElement.WidthProperty : FrameworkElement.TagProperty;
        var options = numericTarget ? "FallbackValue=1" : "FallbackValue=unavailable, TargetNullValue=matched";
        var markup = $$"""<Border x:Name="RuntimeProbe" {{property.Name}}="{wx:Expression '{{expression}}', {{options}}}" />""";
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:RuntimeModel", extraSource: Models);
        var input = fixture.Input with { FilePath = path };
        var parseOptions = ((CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options).WithPreprocessorSymbols("TRACE");
        var generated = Generate(fixture, input, parseOptions, native);
        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(generated).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Assert.DoesNotContain(emitted.Diagnostics, diagnostic => diagnostic.Id is "CS8509" or "CS8524" or "CS8846");
        var assembly = Assembly.Load(image.ToArray());
        var tag = (IXmlLineInfo)XDocument.Parse(input.Text, System.Xml.Linq.LoadOptions.SetLineInfo)
            .Descendants().Single(element => element.Name.LocalName == "Border").Attribute(property.Name)!;

        InSta(() =>
        {
            var target = CreateTarget(assembly, native, property);
            var trace = PresentationTraceSources.DataBindingSource;
            var previousLevel = trace.Switch.Level;
            using var listener = new ExpressionListener(path);
            trace.Listeners.Add(listener);
            trace.Switch.Level = SourceLevels.Warning;
            try
            {
                var model = Activator.CreateInstance(assembly.GetType(ModelName, throwOnError: true)!)!;
                target.DataContext = model;
                Pump();
                Assert.Equal(matched, target.GetValue(property));
                Set(model, "Divisor", 2);
                Pump();
                Assert.Equal(unmatched, target.GetValue(property));
                if (numericTarget || Equals(unmatched, "unavailable"))
                    Assert.Contains((TraceEventType.Warning,
                        $"TX0401 Reactive expression at {path}({tag.LineNumber},{tag.LinePosition}): No switch arm matched."),
                        listener.Entries);
                else
                    Assert.Empty(listener.Entries);
                Set(model, "Divisor", 1);
                Pump();
                Assert.Equal(matched, target.GetValue(property));
            }
            finally
            {
                BindingOperations.ClearBinding(target, property);
                target.DataContext = null;
                trace.Listeners.Remove(listener);
                trace.Switch.Level = previousLevel;
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switch_without_fallback_keeps_the_authored_CSharp_warning(bool native)
    {
        const string path = @"Views\UnprotectedSwitch.xaml";
        const string markup = """<Border x:Name="RuntimeProbe" Tag="{wx:Expression 'Divisor switch { 1 => 7 }'}" />""";
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:RuntimeModel", extraSource: Models);
        var input = fixture.Input with { FilePath = path };
        var parseOptions = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        var output = fixture.Compilation.AddSyntaxTrees(Generate(fixture, input, parseOptions, native));
        var diagnostic = Assert.Single(output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Id == "CS8509"));
        Assert.Equal(path, diagnostic.Location.GetMappedLineSpan().Path);
    }

    [Theory]
    [InlineData(ReportDiagnostic.Error)]
    [InlineData(ReportDiagnostic.Suppress)]
    public void Switch_fallback_uses_coverage_under_either_warning_policy(ReportDiagnostic warningPolicy)
    {
        const string markup = """<Border Tag="{wx:Expression 'Divisor switch { 1 => 7 }', FallbackValue=unavailable}" />""";
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:RuntimeModel", extraSource: Models);
        var options = fixture.Compilation.Options;
        var compilation = fixture.Compilation.WithOptions(options.WithSpecificDiagnosticOptions(
            options.SpecificDiagnosticOptions.SetItem("CS8509", warningPolicy)));
        var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var generated = Generate(fixture with { Compilation = compilation }, fixture.Input, parseOptions, native: true);
        var expression = Assert.Single(generated.SelectMany(tree => tree.GetRoot().DescendantNodes()
            .OfType<SwitchExpressionSyntax>()));
        Assert.IsType<ThrowExpressionSyntax>(expression.Arms[^1].Expression);
        Assert.DoesNotContain(compilation.AddSyntaxTrees(generated).GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static ImmutableArray<SyntaxTree> Generate(NativeFixture fixture, XamlFileInput input,
        CSharpParseOptions parseOptions, bool native)
    {
        if (native)
        {
            var result = new WpfNativeBindingCompiler().Prepare(input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            Assert.Equal(1, result.BindingCount);
            return [CSharpSyntaxTree.ParseText(result.GeneratedSource, parseOptions, "NativeRuntimeDiagnostics.g.cs")];
        }

        var driver = CSharpGeneratorDriver.Create([new WpfXamlSourceGenerator().AsSourceGenerator()],
            [new XamlText(input.FilePath, input.Text)], parseOptions, new SourceGenOptions())
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken);
        var resultSource = driver.GetRunResult();
        Assert.All(resultSource.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(resultSource.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return resultSource.GeneratedTrees;
    }

    private static Border CreateTarget(Assembly assembly, bool native, DependencyProperty? property = null)
    {
        var viewType = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
        if (native)
        {
            var factory = Assert.Single(viewType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Where(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal)));
            var target = new Border();
            BindingOperations.SetBinding(target, property ?? FrameworkElement.TagProperty, Assert.IsType<MultiBinding>(factory.Invoke(null, [0])));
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
