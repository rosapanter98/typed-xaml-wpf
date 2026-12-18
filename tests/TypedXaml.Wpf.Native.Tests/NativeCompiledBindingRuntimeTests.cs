using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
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
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

[CollectionDefinition("Compiled binding trace", DisableParallelization = true)]
public sealed class CompiledBindingTraceCollection { }

[Collection("Compiled binding trace")]
public sealed class NativeCompiledBindingRuntimeTests
{
    private const string Models = """
        namespace NativePrepareFixture
        {
            public sealed class RuntimeSource : System.ComponentModel.INotifyPropertyChanged
            {
                public System.Collections.ObjectModel.ObservableCollection<string> Items { get; } = new();
                public string Cancelled => throw new System.OperationCanceledException();
                public bool Flag { get; set; }
                private string persistedAmount = "Unknown";
                public int Amount => int.Parse(persistedAmount, System.Globalization.CultureInfo.InvariantCulture);
                public string PersistedAmount
                {
                    set
                    {
                        persistedAmount = value;
                        PropertyChanged?.Invoke(this, new(nameof(Amount)));
                    }
                }
                public string Value
                {
                    get => "initial";
                    set => throw new System.ArgumentOutOfRangeException(nameof(value));
                }
                private int asyncReads;
                private string? asyncResult;
                public string AsyncValue
                {
                    get
                    {
                        System.Threading.Interlocked.Increment(ref asyncReads);
                        return System.Threading.Volatile.Read(ref asyncResult)
                            ?? throw new System.InvalidOperationException("Async value is unavailable.");
                    }
                }
                public int AsyncReads => System.Threading.Volatile.Read(ref asyncReads);
                public string? AsyncResult
                {
                    set
                    {
                        System.Threading.Volatile.Write(ref asyncResult, value);
                        PropertyChanged?.Invoke(this, new(nameof(AsyncValue)));
                    }
                }
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            }
        }
        """;

    [Fact]
    public void Packaged_markup_initializes_independent_bindings_without_a_second_construction_factory()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name, Mode=OneWay}" />
              <TextBlock Text="{= Count + 1}" />
              <TextBlock Text="{wx:Bind Count, Mode=OneWay}" />
              <Border Tag="{wx:Expression 'Number.Value switch { 1 => 7 }', FallbackValue=unavailable}" />
            </StackPanel>
            """, dataType: "local:ExpressionModel", extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class ExpressionModel : System.ComponentModel.INotifyPropertyChanged
                    {
                        public string Name => "Ada";
                        public int Count => 5;
                        public int? Number { get; set; }
                        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                    }
                }
                """);
        fixture.AssertSuccess(4);

        const string owner = "global::__SharedBindingSupport";
        var compiler = new WpfNativeBindingCompiler(true, [], [], false, owner, null);
        var result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Equal(fixture.Result.PreparedXaml, result.PreparedXaml);
        Assert.Equal(fixture.Result.SourceMap, result.SourceMap);
        Assert.DoesNotContain("__WXSG_CreateNativeBinding_", result.GeneratedSource, StringComparison.Ordinal);

        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(owner, result.BindingSupport);
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(result.GeneratedSource), CSharpSyntaxTree.ParseText(support));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());

        var name = Create<Binding>(0);
        var expression = Create<MultiBinding>(1);
        var count = Create<Binding>(2);
        Assert.Equal(BindingMode.OneWay, name.Mode);
        Assert.Equal("Name", Descriptor(name).Name);
        Assert.Equal("Count", Descriptor(count).Name);
        Assert.NotSame(Descriptor(name), Descriptor(Create<Binding>(0)));
        var converter = Assert.IsAssignableFrom<IMultiValueConverter>(expression.Converter);
        Assert.Equal(assembly.GetType("__SharedBindingSupport", throwOnError: true), converter.GetType().DeclaringType);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.ExpressionModel", throwOnError: true)!)!;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal("6", converter.Convert([model], typeof(string), null!, culture));
        var selection = Assert.IsAssignableFrom<IMultiValueConverter>(Create<MultiBinding>(3).Converter);
        Assert.Equal(converter.GetType(), selection.GetType());
        Assert.Same(DependencyProperty.UnsetValue, selection.Convert([model], typeof(object), null!, culture));
        var number = model.GetType().GetProperty("Number")!;
        number.SetValue(model, 1);
        Assert.Equal(7, selection.Convert([model], typeof(object), null!, culture));
        number.SetValue(model, 2);
        Assert.Same(DependencyProperty.UnsetValue, selection.Convert([model], typeof(object), null!, culture));

        T Create<T>(int id) where T : BindingBase
        {
            var extension = Assert.Single(assembly.GetTypes(), type => type.BaseType == typeof(T));
            var binding = (T)Activator.CreateInstance(extension)!;
            extension.GetProperty("Id")!.SetValue(binding, id);
            return binding;
        }

        static PropertyDescriptor Descriptor(Binding binding) =>
            Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(binding.Path.PathParameters));
    }

    [Fact]
    public void An_unavailable_index_traces_its_authored_location_and_uses_WPF_fallback()
    {
        var fixture = Prepare("{wx:Bind Items[0], Mode=OneWay, FallbackValue=Unavailable}");
        var (model, binding) = CreateBinding(fixture);
        InSta(() =>
        {
            var target = new TextBlock { DataContext = model };
            // The first binding can recreate WPF's data binding trace source.
            var expression = BindingOperations.SetBinding(target, TextBlock.TextProperty, binding);
            using var trace = new StringWriter();
            using var listener = new TextWriterTraceListener(trace);
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                expression.UpdateTarget();
                Pump();
                Assert.Equal("Unavailable", target.Text);

                binding.Path.PathParameters.OfType<PropertyDescriptor>().Last().GetValue(new object());
                var messages = trace.ToString();
                Assert.Contains("TX0402 Compiled binding at " + fixture.Input.FilePath + "(2,", messages, StringComparison.Ordinal);
                Assert.Contains("([0]): Getter failed with ArgumentOutOfRangeException.", messages, StringComparison.Ordinal);
                Assert.Contains("Expected source type", messages, StringComparison.Ordinal);

                var items = Assert.IsType<ObservableCollection<string>>(model.GetType().GetProperty("Items")!.GetValue(model));
                items.Add("Recovered");
                Pump();
                Assert.Equal("Recovered", target.Text);
            }
            finally
            {
                BindingOperations.ClearBinding(target, TextBlock.TextProperty);
                source.Listeners.Remove(listener);
                source.Switch.Level = level;
            }
            Assert.Null(PresentationSource.FromVisual(target));
            Assert.Null(Application.Current);
        });
    }

    [Fact]
    public void A_formatting_getter_failure_traces_the_XAML_and_recovers_like_stock_WPF()
    {
        const string fallback = "Unavailable";
        var fixture = Prepare("{wx:Bind Amount, Mode=OneWay, FallbackValue=" + fallback + "}");
        var (model, compiled) = CreateBinding(fixture);
        var accessor = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(compiled.Path.PathParameters));
        AssertAuthoredLine(Assert.Throws<FormatException>(() => accessor.GetValue(model)));

        InSta(() =>
        {
            var stockTarget = new TextBlock { DataContext = model };
            var typedTarget = new TextBlock { DataContext = model };
            BindingOperations.SetBinding(stockTarget, TextBlock.TextProperty, new Binding("Amount")
            {
                Mode = BindingMode.OneWay, FallbackValue = fallback
            });
            // The first binding can recreate WPF's data binding trace source.
            using var trace = new StringWriter();
            using var listener = new TextWriterTraceListener(trace);
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                BindingOperations.SetBinding(typedTarget, TextBlock.TextProperty, compiled);
                Pump();

                Assert.Equal(fallback, stockTarget.Text);
                Assert.Equal(fallback, typedTarget.Text);
                Assert.Contains("TX0402 Compiled binding at " + fixture.Input.FilePath +
                    "(2,12) (Amount): Getter failed with FormatException.", trace.ToString(), StringComparison.Ordinal);

                model.GetType().GetProperty("PersistedAmount")!.SetValue(model, "41");
                Pump();
                Assert.Equal("41", stockTarget.Text);
                Assert.Equal("41", typedTarget.Text);
            }
            finally
            {
                BindingOperations.ClearBinding(stockTarget, TextBlock.TextProperty);
                BindingOperations.ClearBinding(typedTarget, TextBlock.TextProperty);
                source.Listeners.Remove(listener);
                source.Switch.Level = level;
            }
        });
    }

    [Fact]
    public void Async_getter_failures_follow_stock_WPF_without_requeuing_and_recover_on_notification()
    {
        const string fallback = "Unavailable";
        const string recovered = "Recovered";
        var fixture = Prepare("{wx:Bind AsyncValue, Mode=OneWay, IsAsync=True, FallbackValue=" + fallback + "}");
        var (model, compiled) = CreateBinding(fixture);
        Assert.True(compiled.IsAsync);

        var modelType = model.GetType();
        var accessor = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(compiled.Path.PathParameters));
        var witness = Activator.CreateInstance(modelType)!;
        AssertAuthoredLine(Assert.Throws<InvalidOperationException>(() => accessor.GetValue(witness)));

        InSta(() =>
        {
            var stock = new Binding("AsyncValue")
            {
                Mode = BindingMode.OneWay,
                IsAsync = true,
                FallbackValue = fallback
            };
            Exercise(stock, Activator.CreateInstance(modelType)!);
            Exercise(compiled, model);
            Assert.Null(Application.Current);
        });

        void Exercise(Binding binding, object source)
        {
            var target = new TextBlock { DataContext = source };
            var reads = modelType.GetProperty("AsyncReads")!;
            BindingOperations.SetBinding(target, TextBlock.TextProperty, binding);
            try
            {
                PumpUntil(() => (int)reads.GetValue(source)! > 0 && target.Text == fallback,
                    "WPF did not display the fallback during the failed asynchronous read.");

                // Allow WPF to process the failure and expose any request it queues in response.
                var settled = Stopwatch.StartNew();
                do
                {
                    Pump();
                    Assert.Equal(1, (int)reads.GetValue(source)!);
                    Thread.Sleep(10);
                } while (settled.Elapsed < TimeSpan.FromMilliseconds(250));
                Assert.Equal(fallback, target.Text);

                modelType.GetProperty("AsyncResult")!.SetValue(source, recovered);
                PumpUntil(() => target.Text == recovered, "WPF did not recover after PropertyChanged.");
                Assert.Equal(2, (int)reads.GetValue(source)!);
            }
            finally
            {
                BindingOperations.ClearBinding(target, TextBlock.TextProperty);
                target.DataContext = null;
            }
            Assert.Null(PresentationSource.FromVisual(target));
        }
    }

    [Theory]
    [InlineData("", BindingMode.Default, true)]
    [InlineData(", Mode=OneWay", BindingMode.OneWay, false)]
    [InlineData(", Mode=TwoWay", BindingMode.TwoWay, true)]
    public void Checkable_menu_items_write_back_like_stock_WPF(string options, BindingMode mode, bool writesSource)
    {
        var fixture = NativeTestSchema.Prepare(
            $"<MenuItem IsCheckable=\"True\" IsChecked=\"{{wx:Bind Flag{options}}}\" />",
            dataType: "local:RuntimeSource", extraSource: Models);
        var (model, compiled) = CreateBinding(fixture);
        Assert.Equal(mode, compiled.Mode);

        InSta(() =>
        {
            Exercise(new Binding("Flag") { Mode = mode }, Activator.CreateInstance(model.GetType())!);
            Exercise(compiled, model);
        });

        void Exercise(Binding binding, object source)
        {
            var target = new MenuItem { IsCheckable = true, DataContext = source };
            BindingOperations.SetBinding(target, MenuItem.IsCheckedProperty, binding);
            try
            {
                Assert.False(target.IsChecked);
                target.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                Assert.True(target.IsChecked);
                Assert.Equal(writesSource, Assert.IsType<bool>(source.GetType().GetProperty("Flag")!.GetValue(source)));
            }
            finally
            {
                BindingOperations.ClearBinding(target, MenuItem.IsCheckedProperty);
            }
        }
    }

    [Fact]
    public void Cancellation_and_setter_errors_still_escape_with_the_authored_XAML_in_the_stack()
    {
        var getter = CreateBinding(Prepare("{wx:Bind Cancelled, Mode=OneWay}"));
        var readProperty = Assert.IsAssignableFrom<PropertyDescriptor>(getter.Binding.Path.PathParameters[0]);
        AssertAuthoredLine(Assert.Throws<OperationCanceledException>(() => readProperty.GetValue(getter.Model)));

        var setter = CreateBinding(Prepare("{wx:Bind Value, Mode=TwoWay}"));
        var writeProperty = Assert.IsAssignableFrom<PropertyDescriptor>(setter.Binding.Path.PathParameters[0]);
        AssertAuthoredLine(Assert.Throws<ArgumentOutOfRangeException>(() => writeProperty.SetValue(setter.Model, "bad")));
    }

    private static void AssertAuthoredLine(Exception error)
    {
        Assert.Contains(new StackTrace(error, fNeedFileInfo: true).GetFrames(),
            frame => Path.GetFileName(frame.GetFileName()) == "Prepared.xaml" && frame.GetFileLineNumber() == 2);
    }

    private static NativeFixture Prepare(string value) =>
        NativeTestSchema.Prepare("<TextBlock Text=\"" + value + "\" />",
            dataType: "local:RuntimeSource", extraSource: Models);

    private static (object Model, Binding Binding) CreateBinding(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var authoredTrees = fixture.Compilation.SyntaxTrees.Select(tree => CSharpSyntaxTree.ParseText(
            SourceText.From(tree.GetText().ToString(), Encoding.UTF8), (CSharpParseOptions)tree.Options, tree.FilePath));
        var generated = CSharpSyntaxTree.ParseText(SourceText.From(fixture.Result.GeneratedSource, Encoding.UTF8),
            CSharpParseOptions.Default.WithPreprocessorSymbols("TRACE"), "Binding.g.cs");
        var compilation = fixture.Compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(authoredTrees).AddSyntaxTrees(generated);
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(pe.ToArray(), pdb.ToArray());
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RuntimeSource", throwOnError: true)!)!;
        var view = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
        var factory = Assert.Single(view.GetMethods(BindingFlags.NonPublic | BindingFlags.Static), method =>
            method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (model, Assert.IsType<Binding>(factory.Invoke(null, [0])));
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void PumpUntil(Func<bool> condition, string failure)
    {
        var wait = Stopwatch.StartNew();
        while (!condition() && wait.Elapsed < TimeSpan.FromSeconds(5))
        {
            Pump();
            Thread.Sleep(10);
        }
        Assert.True(condition(), failure);
    }

    private static void InSta(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception failure) { error = ExceptionDispatchInfo.Capture(failure); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF binding test did not finish.");
        error?.Throw();
    }
}
