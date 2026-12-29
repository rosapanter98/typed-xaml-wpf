using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeBindingProfileTests
{
    private const string Symbol = "TYPEDXAML_WPF_BINDING_PROFILER";
    private const string Owner = "global::__ProfileSupport";

    [Fact]
    public void Thousands_of_sites_across_views_report_a_bounded_snapshot_before_the_first_transfer()
    {
        var fixture = NativeTestSchema.Prepare("");
        var first = new WpfBindingProfileEmitter("First", "First.xaml");
        var second = new WpfBindingProfileEmitter("Second", "Second.xaml");
        for (var line = 1; line <= 4097; line++)
            (line <= 2048 ? first : second).Add(line, 1, "Name", "TextBlock.Text", "direct");
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(first.EmitFields()), CSharpSyntaxTree.ParseText(second.EmitFields()),
            CSharpSyntaxTree.ParseText(WpfBindingProfileEmitter.Runtime));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        var file = Path.GetTempFileName();
        try
        {
            var profiler = context.LoadFromStream(image).GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler", true)!;
            profiler.GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [file]);
            using var capture = JsonDocument.Parse(File.ReadAllText(file));
            Assert.True(capture.RootElement.GetProperty("truncated").GetBoolean());
            Assert.Equal(4096, capture.RootElement.GetProperty("bindings").GetArrayLength());
        }
        finally
        {
            context.Unload();
            File.Delete(file);
        }
    }

    [Fact]
    public void Profiling_requires_debug_and_opt_in_and_keeps_the_original_binding_plan()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock Text="{wx:Bind Child.Name}" />
                <TextBlock Text="{wx:Bind Child.Name}" />
                <TextBlock Text="{= Count * 2}" />
                <TextBox Text="{wx:Bind Name, Mode=OneWay}" />
                <TextBlock Visibility="{wx:Visible Flag}" />
            </StackPanel>
            """);
        var ordinary = Compile(fixture);
        var debug = Compile(fixture, "DEBUG");
        var release = Compile(fixture, Symbol);
        Assert.Equal(ordinary, debug);
        Assert.Equal(ordinary, release);
        Assert.DoesNotContain("BindingProfiler", ordinary.Code, StringComparison.Ordinal);
        Assert.DoesNotContain("__txSample", ordinary.Code, StringComparison.Ordinal);

        var profiled = Compile(fixture, "DEBUG", Symbol);
        Assert.Equal(ordinary.Xaml, profiled.Xaml);
        Assert.Contains("__TxDirectBinder_", profiled.Xaml, StringComparison.Ordinal);
        Assert.Contains("BindingProfiler", profiled.Code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\Users\private\source\View.xaml", "View.xaml")]
    [InlineData(@"..\..\private\View.xaml", "View.xaml")]
    [InlineData(@"\\private\share\View.xaml", "View.xaml")]
    [InlineData(@"Views\Linked.xaml", "Views/Linked.xaml")]
    public void Profile_fields_never_include_physical_paths_or_literal_values(string path, string expected)
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text='{wx:Expression Name + "private-literal"}'/>""");
        var input = fixture.Input with { FilePath = @"C:\private\source.xaml", TargetPath = path };
        var profiled = Compile(fixture with { Input = input }, "DEBUG", Symbol);
        var registration = Assert.Single(profiled.Code.Split('\n').Where(line => line.Contains(" = Register(", StringComparison.Ordinal)));
        Assert.Contains("\"" + expected + "\"", registration, StringComparison.Ordinal);
        Assert.Contains("\"expression\"", registration, StringComparison.Ordinal);
        Assert.DoesNotContain("private", registration, StringComparison.Ordinal);
    }

    private static (string Xaml, string Code) Compile(NativeFixture fixture, params string[] symbols)
    {
        var compiler = new WpfNativeBindingCompiler(true, [], [], false, Owner, null) { DirectBindings = true };
        var token = TestContext.Current.CancellationToken;
        var parsing = new CSharpParseOptions(preprocessorSymbols: symbols);
        var compilation = fixture.Compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(fixture.Compilation.SyntaxTrees
            .Select(tree => tree.WithRootAndOptions(tree.GetRoot(token), parsing)));
        var result = compiler.Prepare(fixture.Input, compilation, fixture.Options, token);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(Owner, result.BindingSupport);
        NativeFixture.AssertCompiles(compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(result.GeneratedSource, parsing), CSharpSyntaxTree.ParseText(support, parsing)));
        return (result.PreparedXaml, result.GeneratedSource + support);
    }
}
