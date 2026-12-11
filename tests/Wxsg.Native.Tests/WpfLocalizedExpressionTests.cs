using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security;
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
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Generator.WPF;
using Xunit;

namespace Wxsg.Native.Tests;

[Collection("Compiled binding trace")]
public sealed class WpfLocalizedExpressionTests
{
    private const string Resources = """xmlns:res="clr-namespace:NativePrepareFixture.Resources" """;
    private const string NamedArgumentAliases = """
        xmlns:format="clr-namespace:NativePrepareFixture.Resources"
        xmlns:provider="clr-namespace:NativePrepareFixture.Resources"
        """;
    private const string ResourceFormat = "string.Format(Culture, res:Strings.Summary, Count, Total)";
    private const string ModelName = "NativePrepareFixture.LocalizedFormatModel";
    private const string ModelSource = """
        namespace NativePrepareFixture
        {
            public sealed class LocalizedFormatModel : System.ComponentModel.INotifyPropertyChanged
            {
                private System.Globalization.CultureInfo culture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
                private int count = 2;
                private decimal total = 10.25m;
                private string? formatTemplate = "Items: {0}";
                private object[]? formatArguments = [4, 5.25m];

                private object display = "Initial";
                public object Display
                {
                    get => display;
                    set { display = value; Notify(); }
                }

                public System.Globalization.CultureInfo Culture
                {
                    get => culture;
                    set { culture = value; Notify(); }
                }
                public int Count
                {
                    get => count;
                    set { count = value; Notify(); }
                }
                public decimal Total
                {
                    get => total;
                    set { total = value; Notify(); }
                }
                public FormattingSettings Settings { get; } = new();
                public string? FormatTemplate
                {
                    get => formatTemplate;
                    set { formatTemplate = value; Notify(); }
                }

                public System.Exception? ProviderFailure { get; set; }

                public System.Globalization.CultureInfo FormatProvider =>
                    ProviderFailure is { } error ? throw error : Culture;

                public object[]? FormatArguments
                {
                    get => formatArguments;
                    set { formatArguments = value; Notify(); }
                }

                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                private void Notify([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
                    => PropertyChanged?.Invoke(this, new(propertyName));
            }
            public sealed class FormattingSettings : System.ComponentModel.INotifyPropertyChanged
            {
                private string pattern = "Named {0}/{1:F2}";
                public string Pattern
                {
                    get => pattern;
                    set { pattern = value; PropertyChanged?.Invoke(this, new(nameof(Pattern))); }
                }

                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            }
        }

        namespace NativePrepareFixture.Resources
        {
            internal static class Strings
            {
                internal static string? Summary { get; set; } = "{0} widgets at {1:F2}";
                internal static int Number => 7;
            }

            internal static class Settings
            {
                internal static string Pattern => "Wrong XAML resource";
            }
        }
        """;

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Localized_format_observes_culture_and_values_and_rereads_the_resource(bool native, bool compact)
    {
        var markup = compact ? "{= " + ResourceFormat + "}"
            : "{wx:Expression '" + ResourceFormat + "', FallbackValue=Unavailable}";
        var fixture = Prepare(markup);
        var authored = AttributeLocation(fixture);
        var warningLocation = $"TX0401 Reactive expression at {fixture.Input.FilePath}({authored.LineNumber},{authored.LinePosition}):";
        var assembly = Build(fixture, native);
        var summary = assembly.GetType("NativePrepareFixture.Resources.Strings", throwOnError: true)!
            .GetProperty("Summary", BindingFlags.Static | BindingFlags.NonPublic)!;

        WithTarget(assembly, native, (target, model) =>
        {
            Assert.Equal("2 widgets at 10.25", target.Text);

            // A .resx culture selector is static. The model's notification refreshes both
            // the translated resource and the number format without changing Count or Total.
            summary.SetValue(null, "{0} Artikel zu {1:F2}");
            Assert.Equal("2 widgets at 10.25", target.Text);
            Set(model, "Culture", CultureInfo.GetCultureInfo("de-DE"));
            Assert.Equal("2 Artikel zu 10,25", target.Text);
            Set(model, "Count", 3);
            Assert.Equal("3 Artikel zu 10,25", target.Text);

            summary.SetValue(null, "count={0}; total={1:F1}");
            Set(model, "Total", 12.5m);
            Assert.Equal("count=3; total=12,5", target.Text);

            // Initialize WPF binding before capturing its process-wide trace source.
            var source = PresentationTraceSources.DataBindingSource;
            var previousLevel = source.Switch.Level;
            using var listener = new FormatTraceListener(fixture.Input.FilePath);
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                summary.SetValue(null, "{broken");
                Set(model, "Count", 4);
                Assert.Equal(compact ? string.Empty : "Unavailable", target.Text);
                Assert.Contains(listener.Warnings, message => message.Contains(warningLocation, StringComparison.Ordinal) &&
                    message.Contains("FormatException", StringComparison.Ordinal));

                var binding = Assert.IsType<MultiBinding>(BindingOperations.GetBindingBase(target, TextBlock.TextProperty));
                Assert.Same(DependencyProperty.UnsetValue, binding.Converter.Convert([model],
                    typeof(string), null!, CultureInfo.InvariantCulture));

                listener.Warnings.Clear();
                summary.SetValue(null, null);
                Set(model, "Total", 13m);
                Assert.Equal(compact ? string.Empty : "Unavailable", target.Text);
                Assert.Contains(listener.Warnings, message => message.Contains(warningLocation, StringComparison.Ordinal));
                Assert.Same(DependencyProperty.UnsetValue, binding.Converter.Convert([model],
                    typeof(string), null!, CultureInfo.InvariantCulture));

                summary.SetValue(null, "Recovered {0}/{1:F2}");
                Set(model, "Total", 20m);
                Assert.Equal("Recovered 4/20,00", target.Text);
            }
            finally
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = previousLevel;
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Text_conversion_uses_wpf_fallback_and_recovers(bool native)
    {
        var fixture = Prepare("{wx:Expression Display, FallbackValue=Unavailable}");
        var authored = AttributeLocation(fixture);
        var warningLocation = $"TX0401 Reactive expression at {fixture.Input.FilePath}({authored.LineNumber},{authored.LinePosition}):";
        var assembly = Build(fixture, native);
        WithTarget(assembly, native, (target, model) =>
        {
            Assert.Equal("Initial", target.Text);
            var source = PresentationTraceSources.DataBindingSource;
            var previousLevel = source.Switch.Level;
            using var listener = new FormatTraceListener(fixture.Input.FilePath);
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                var display = new ThrowingDisplayValue(new FormatException("Display formatting failed."));
                Set(model, "Display", display);
                Assert.Equal("Unavailable", target.Text);
                Assert.Contains(listener.Warnings, message => message.Contains(warningLocation, StringComparison.Ordinal) &&
                    message.Contains("FormatException", StringComparison.Ordinal));

                var binding = Assert.IsType<MultiBinding>(BindingOperations.GetBindingBase(target, TextBlock.TextProperty));
                listener.Warnings.Clear();
                var cancellation = new OperationCanceledException();
                display.Failure = cancellation;
                Assert.Same(cancellation, Assert.Throws<OperationCanceledException>(() =>
                    binding.Converter.Convert([model], typeof(string), null!, CultureInfo.InvariantCulture)));
                var unexpected = new InvalidOperationException("Unexpected display failure.");
                display.Failure = unexpected;
                Assert.Same(unexpected, Assert.Throws<InvalidOperationException>(() =>
                    binding.Converter.Convert([model], typeof(string), null!, CultureInfo.InvariantCulture)));
                Assert.Empty(listener.Warnings);

                Set(model, "Display", "Recovered");
                Assert.Equal("Recovered", target.Text);
            }
            finally
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = previousLevel;
            }
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_null_format_argument_array_uses_wpf_fallback_and_recovers(bool native, bool withProvider)
    {
        var code = withProvider
            ? """string.Format(args: FormatArguments, provider: Culture, format: "Items: {0}/{1:F2}")"""
            : """string.Format("Items: {0}", FormatArguments)""";
        var fixture = Prepare("{wx:Expression '" + code + "', FallbackValue=Unavailable}");
        var authored = AttributeLocation(fixture);
        var location = $"TX0401 Reactive expression at {fixture.Input.FilePath}({authored.LineNumber},{authored.LinePosition}):";
        WithTarget(Build(fixture, native), native, (target, model) =>
        {
            Assert.Equal(withProvider ? "Items: 4/5.25" : "Items: 4", target.Text);
            Set(model, "Culture", CultureInfo.GetCultureInfo("de-DE"));
            Assert.Equal(withProvider ? "Items: 4/5,25" : "Items: 4", target.Text);

            var source = PresentationTraceSources.DataBindingSource;
            var previousLevel = source.Switch.Level;
            using var listener = new FormatTraceListener(fixture.Input.FilePath);
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                Set(model, "FormatArguments", null);
                Assert.Equal("Unavailable", target.Text);
                Assert.Contains(listener.Warnings, warning => warning.Contains(location, StringComparison.Ordinal) &&
                    warning.Contains("FormatException", StringComparison.Ordinal));

                var arguments = new object[] { 7, 8.5m };
                Set(model, "FormatArguments", arguments);
                Assert.Equal(withProvider ? "Items: 7/8,50" : "Items: 7", target.Text);

                var userError = new ArgumentNullException("args");
                arguments[0] = new ThrowingDisplayValue(userError);
                var binding = Assert.IsType<MultiBinding>(BindingOperations.GetBindingBase(target, TextBlock.TextProperty));
                listener.Warnings.Clear();
                Assert.Same(userError, Assert.Throws<ArgumentNullException>(() =>
                    binding.Converter.Convert([model], typeof(string), null!, CultureInfo.InvariantCulture)));
                Assert.Empty(listener.Warnings);
            }
            finally
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = previousLevel;
            }
        });
    }

    [Theory]
    [InlineData(true, "FormatArguments")]
    [InlineData(true, "FormatTemplate")]
    [InlineData(false, "FormatArguments")]
    [InlineData(false, "FormatTemplate")]
    public void A_later_named_format_provider_is_evaluated_before_array_overload_guards(bool native, string nullProperty)
    {
        const string code = "string.Format(args: FormatArguments, format: FormatTemplate, provider: FormatProvider)";
        var fixture = Prepare("{wx:Expression '" + code + "', FallbackValue=Unavailable}");
        WithTarget(Build(fixture, native), native, (target, model) =>
        {
            Assert.Equal("Items: 4", target.Text);
            Set(model, nullProperty, null);
            Assert.Equal("Unavailable", target.Text);

            // Arm the getter without a notification so the converter's own reads
            // determine whether the later provider is evaluated.
            var failure = new InvalidOperationException("Provider read failed.");
            model.GetType().GetProperty("ProviderFailure")!.SetValue(model, failure);
            var binding = Assert.IsType<MultiBinding>(BindingOperations.GetBindingBase(target, TextBlock.TextProperty));
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() =>
                binding.Converter.Convert([model], typeof(string), null!, CultureInfo.InvariantCulture)));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Expanded_format_arguments_accept_null_elements(bool native)
    {
        const string code = """string.Format("{0}|{1}|{2}|{3}", null, Count, null, Count)""";
        var fixture = Prepare("{wx:Expression '" + code + "', FallbackValue=Unavailable}");
        WithTarget(Build(fixture, native), native, (target, model) =>
        {
            Assert.Equal("|2||2", target.Text);
            Set(model, "Count", 3);
            Assert.Equal("|3||3", target.Text);
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Ordinary_composite_format_accepts_literals_and_observable_format_properties(bool native, bool literal)
    {
        var code = literal
            ? "string.Format(Culture, \"Item {0}/{1:F2}\", Count, Total)"
            : "string.Format(FormatTemplate, Count)";
        var assembly = Build(Prepare("{wx:Expression '" + code + "'}"), native);
        WithTarget(assembly, native, (target, model) =>
        {
            Assert.Equal(literal ? "Item 2/10.25" : "Items: 2", target.Text);
            Set(model, "FormatTemplate", "[{0}] items");
            Assert.Equal(literal ? "Item 2/10.25" : "[2] items", target.Text);
            Set(model, "Count", 3);
            Assert.Equal(literal ? "Item 3/10.25" : "[3] items", target.Text);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Named_format_arguments_keep_the_model_path_when_their_names_are_xaml_prefixes(bool native)
    {
        const string code = "string.Format(provider: Culture, format: Settings.Pattern, arg0: Count, arg1: Total)";
        var assembly = Build(Prepare("{= " + code + "}", Resources + " " + NamedArgumentAliases), native);
        WithTarget(assembly, native, (target, model) =>
        {
            Assert.Equal("Named 2/10.25", target.Text);

            var settings = model.GetType().GetProperty("Settings")!.GetValue(model)!;
            Set(settings, "Pattern", "Updated {0} at {1:F2}");
            Assert.Equal("Updated 2 at 10.25", target.Text);
            Set(model, "Culture", CultureInfo.GetCultureInfo("de-DE"));
            Assert.Equal("Updated 2 at 10,25", target.Text);
        });
    }

    [Theory]
    [InlineData("Count.ToString()")]
    [InlineData("string.Format(FormatTemplate, res:Strings.Summary)")]
    [InlineData("res:Strings.Summary")]
    [InlineData("string.Format(Culture, res:Strings.Number, Count)")]
    public void Unsupported_calls_and_resource_positions_report_an_authored_error(string code)
    {
        var fixture = Prepare("{= " + code + "}");
        var authored = AttributeLocation(fixture);
        fixture.AssertFailure("TX0201");
        var nativeError = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0201" && diagnostic.IsError);
        Assert.Equal(fixture.Input.FilePath, nativeError.FilePath);
        Assert.Equal(authored.LineNumber, nativeError.Line);
        Assert.Equal(authored.LinePosition, nativeError.Column);

        var sourceGenError = Assert.Single(GenerateSourceGen(fixture).Diagnostics, diagnostic =>
            diagnostic.Id == "TX0201" && diagnostic.Severity == DiagnosticSeverity.Error);
        var span = sourceGenError.Location.GetLineSpan();
        Assert.Equal(fixture.Input.FilePath, span.Path);
        Assert.Equal(new LinePosition(authored.LineNumber - 1, authored.LinePosition - 1), span.StartLinePosition);
    }

    private static NativeFixture Prepare(string markup, string declarations = Resources) =>
        NativeTestSchema.Prepare(
            $"""<TextBlock x:Name="LocalizedText" Text="{SecurityElement.Escape(markup)}" />""",
            dataType: "local:LocalizedFormatModel", declarations: declarations, extraSource: ModelSource);

    private static IXmlLineInfo AttributeLocation(NativeFixture fixture) =>
        (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, System.Xml.Linq.LoadOptions.SetLineInfo)
            .Descendants().Single(element => element.Name.LocalName == "TextBlock").Attribute("Text")!;

    private static CSharpParseOptions TraceOptions(NativeFixture fixture) =>
        ((CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options).WithPreprocessorSymbols("TRACE");

    private static GeneratorDriverRunResult GenerateSourceGen(NativeFixture fixture)
    {
        var run = CSharpGeneratorDriver.Create([new WpfXamlSourceGenerator().AsSourceGenerator()],
            [new XamlText(fixture.Input.FilePath, fixture.Input.Text)], TraceOptions(fixture), new SourceGenOptions())
            .RunGenerators(fixture.Compilation, TestContext.Current.CancellationToken).GetRunResult();
        Assert.All(run.Results, generator => Assert.Null(generator.Exception));
        return run;
    }

    private static Assembly Build(NativeFixture fixture, bool native)
    {
        CSharpCompilation output;
        if (native)
        {
            Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
            Assert.Equal(1, fixture.Result.BindingCount);
            output = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                fixture.Result.GeneratedSource, TraceOptions(fixture)));
        }
        else
        {
            var run = GenerateSourceGen(fixture);
            Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            output = fixture.Compilation.AddSyntaxTrees(run.GeneratedTrees);
        }
        using var image = new MemoryStream();
        var result = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(image.ToArray());
    }

    private static void WithTarget(Assembly assembly, bool native, Action<TextBlock, object> exercise)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
                TextBlock target;
                if (native)
                {
                    var factory = Assert.Single(view.GetMethods(BindingFlags.Static | BindingFlags.NonPublic), method =>
                        method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
                    target = new TextBlock();
                    BindingOperations.SetBinding(target, TextBlock.TextProperty, Assert.IsType<MultiBinding>(factory.Invoke(null, [0])));
                }
                else
                {
                    var control = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(view));
                    view.GetMethod("InitializeComponent")!.Invoke(control, null);
                    target = Assert.IsType<TextBlock>(control.FindName("LocalizedText"));
                }

                var model = Activator.CreateInstance(assembly.GetType(ModelName, throwOnError: true)!)!;
                try
                {
                    target.DataContext = model;
                    Pump();
                    exercise(target, model);
                }
                finally
                {
                    BindingOperations.ClearBinding(target, TextBlock.TextProperty);
                    target.DataContext = null;
                }
                Assert.False(target.IsLoaded);
                Assert.Null(PresentationSource.FromVisual(target));
                Assert.Null(Application.Current);
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF formatting did not complete within 20 seconds.");
        failure?.Throw();
    }

    private static void Set(object model, string property, object? value)
    {
        model.GetType().GetProperty(property)!.SetValue(model, value);
        Pump();
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private sealed class ThrowingDisplayValue(Exception failure)
    {
        internal Exception Failure { get; set; } = failure;
        public override string ToString() => throw Failure;
    }

    private sealed class FormatTraceListener(string filePath) : TraceListener
    {
        public List<string> Warnings { get; } = new();

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (id == 401 && eventType == TraceEventType.Warning && message?.Contains(filePath, StringComparison.Ordinal) == true)
                Warnings.Add(message);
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
