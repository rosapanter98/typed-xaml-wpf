using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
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
    public void Profile_locations_follow_authored_markup_and_distinguish_different_bindings()
    {
        const string tag = "<TextBlock Text='{Bind Name}' Tag='{Bind Name}' ToolTip='a > b'/>";
        var text = "<StackPanel>\r\n  " + tag + "\r\n</StackPanel>";
        var moved = "<StackPanel>\n\n    " + tag + "\n</StackPanel>";
        var hash = WpfBindingProfileEmitter.DocumentHash(text);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, WpfBindingProfileEmitter.DocumentHash(text.Replace("\r\n", "\n")));
        Assert.NotEqual(hash, WpfBindingProfileEmitter.DocumentHash(moved));
        var first = WpfBindingProfileEmitter.SiteId(text, 2, 3 + tag.IndexOf("Text=", StringComparison.Ordinal));
        Assert.Equal(first, WpfBindingProfileEmitter.SiteId(moved, 3, 5 + tag.IndexOf("Text=", StringComparison.Ordinal)));
        Assert.NotEqual(first, WpfBindingProfileEmitter.SiteId(text, 2, 3 + tag.IndexOf("Tag=", StringComparison.Ordinal)));
        Assert.NotEqual(first, WpfBindingProfileEmitter.SiteId(text.Replace("Bind Name", "Bind City"), 2,
            3 + tag.IndexOf("Text=", StringComparison.Ordinal)));
        const string rule = "<MultiDataTrigger><Condition Value='True'/><Condition Value='False'/></MultiDataTrigger>";
        var id = WpfBindingProfileEmitter.SiteId(rule, 1, 2);
        Assert.NotEqual(id, WpfBindingProfileEmitter.SiteId(rule, 1, 1));
        Assert.Equal(id, WpfBindingProfileEmitter.SiteId("\r\n " + rule, 2, 3));
        Assert.NotEqual(id, WpfBindingProfileEmitter.SiteId(rule.Replace("False", "True"), 1, 2));
    }

    [Fact]
    public void Dispatcher_snapshot_is_consistent_across_reset_concurrent_arrivals_and_late_completions()
    {
        var fixture = NativeTestSchema.Prepare("");
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(WpfBindingProfileEmitter.Runtime));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var dispatch = context.LoadFromStream(image).GetType("TypedXaml.Wpf.Diagnostics.BindingProfiler+Dispatch", true)!;
            T Method<T>(string name) where T : Delegate =>
                dispatch.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<T>();
            var arrive = Method<Func<long>>("Arrive");
            var merge = Method<Action<long>>("Merge");
            var post = Method<Action>("Post");
            var finish = Method<Action<long, bool>>("Finish");
            var reset = Method<Action>("Reset");
            var snapshot = Method<Func<object>>("Snapshot");
            var retired = arrive();
            var merged = arrive();
            post();
            reset();
            finish(retired, true);
            finish(0, false);
            merge(merged);
            Parallel.For(0, 200, i =>
            {
                var first = arrive();
                merge(arrive());
                if (i % 4 == 0) post();
                finish(first, i % 2 == 0);
            });
            var report = snapshot();
            reset();
            // A reset following the snapshot must not clear its wait distribution.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            T Value<T>(string name) => (T)report.GetType().GetProperty(name, flags)!.GetValue(report)!;
            Assert.Equal(400, Value<long>("arrivals"));
            Assert.Equal(200, Value<long>("merged"));
            Assert.Equal(100, Value<long>("canceled"));
            Assert.Equal(100, Value<long>("deliveries"));
            Assert.Equal(50, Value<long>("posts"));
            Assert.Equal(100, Value<long[]>("waitBuckets").Sum());
        }
        finally { context.Unload(); }
    }

    [Fact]
    public void Thousands_of_sites_across_views_report_a_bounded_snapshot_before_the_first_transfer()
    {
        var fixture = NativeTestSchema.Prepare("");
        var first = new WpfBindingProfileEmitter("First", "First.xaml", fixture.Input.Text);
        var second = new WpfBindingProfileEmitter("Second", "Second.xaml", fixture.Input.Text);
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
            Assert.Equal(2, capture.RootElement.GetProperty("schemaVersion").GetInt32());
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
