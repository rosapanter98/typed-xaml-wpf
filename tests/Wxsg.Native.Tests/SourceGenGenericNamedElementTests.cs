using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Generator.WPF;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class SourceGenGenericNamedElementTests
{
    [Fact]
    public void Closed_generic_child_is_emitted_as_a_named_field_and_registered_in_the_Wpf_namescope()
    {
        var fixture = NativeTestSchema.Prepare(
            """<local:GenericChild x:Name="NamedChild" x:TypeArguments="local:Model" />""",
            dataType: null,
            extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class GenericChild<T> : System.Windows.Controls.Border { }
                }
                """);
        var authored = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace NativePrepareFixture
            {
                public partial class View
                {
                    public View() => InitializeComponent();

                    public GenericChild<Model> ClosedChild => NamedChild;
                }
            }
            """));
        var driver = CSharpGeneratorDriver.Create([new WpfXamlSourceGenerator().AsSourceGenerator()],
            [new PageText(fixture.Input.FilePath, fixture.Input.Text)],
            optionsProvider: new SourceGenOptions())
            .RunGeneratorsAndUpdateCompilation(authored, out var output, out var diagnostics,
                TestContext.Current.CancellationToken);
        Assert.All(driver.GetRunResult().Results, result => Assert.Null(result.Exception));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        using var image = new MemoryStream();
        var emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var viewType = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
        var modelType = assembly.GetType("NativePrepareFixture.Model", throwOnError: true)!;
        var childType = assembly.GetType("NativePrepareFixture.GenericChild`1", throwOnError: true)!
            .MakeGenericType(modelType);
        var field = viewType.GetField("NamedChild", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Equal(childType, field.FieldType);

        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(viewType));
                var child = field.GetValue(view);
                Assert.IsType(childType, child);
                Assert.Same(child, viewType.GetProperty("ClosedChild")!.GetValue(view));
                Assert.Same(child, view.FindName("NamedChild"));
                Assert.Same(child, view.Content);
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached SourceGen WPF test did not complete.");
        failure?.Throw();
    }

    [Theory]
    [InlineData("local:Model, arg:Model", "arg:Model")]
    [InlineData("undeclared:Model, local:Model", "undeclared:Model")]
    [InlineData("local:Model", null)]
    public void Invalid_type_arguments_report_the_authored_Xaml(string arguments, string? unresolvedArgument)
    {
        var fixture = NativeTestSchema.Prepare(
            $"""<local:GenericChild xmlns:arg="clr-namespace:OtherNamespace" x:Name="NamedChild" x:TypeArguments="{arguments}" />""",
            dataType: null, declarations: """xmlns:arg="clr-namespace:NativePrepareFixture" """,
            extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class GenericChild<TFirst, TSecond> : System.Windows.Controls.Border { }
                }
                """);
        var driver = CSharpGeneratorDriver.Create([new WpfXamlSourceGenerator().AsSourceGenerator()],
            [new PageText(fixture.Input.FilePath, fixture.Input.Text)], optionsProvider: new SourceGenOptions())
            .RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out var diagnostics,
                TestContext.Current.CancellationToken);
        Assert.All(driver.GetRunResult().Results, result => Assert.Null(result.Exception));
        var diagnostic = Assert.Single(diagnostics, item => item.Id == "TX0101");
        var location = diagnostic.Location.GetLineSpan();
        Assert.Equal(fixture.Input.FilePath, location.Path);
        Assert.Equal(1, location.StartLinePosition.Line);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        if (unresolvedArgument is null)
        {
            Assert.Contains("Unknown XAML type 'GenericChild'", diagnostic.GetMessage());
        }
        else
        {
            Assert.Contains("x:TypeArguments", diagnostic.GetMessage());
            Assert.Contains(unresolvedArgument, diagnostic.GetMessage());
        }
        Assert.DoesNotContain(output.GetDiagnostics(TestContext.Current.CancellationToken),
            item => item.Id == "CS0246");
    }

    private sealed class PageText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class SourceGenOptions : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options();
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class Options : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = key switch
            {
                "build_property.TypedXamlEnabled" => "true",
                "build_property.TypedXamlBackend" => "SourceGen",
                "build_metadata.AdditionalFiles.SourceItemGroup" => "Page",
                "build_metadata.AdditionalFiles.TargetPath" => NativeTestSchema.FilePath,
                _ => string.Empty
            };
            return value.Length != 0;
        }
    }
}
