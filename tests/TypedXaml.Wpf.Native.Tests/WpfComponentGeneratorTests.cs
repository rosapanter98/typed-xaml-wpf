using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Components;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfComponentGeneratorTests
{
    private const string Declarations = """
        using TypedXaml.Wpf;
        using System.Windows;
        using System.Windows.Controls;
        namespace Fixture;
        public partial class SearchBox : TextBox
        {
            [DependencyProperty] public partial string? Placeholder { get; set; }
        }
        public static partial class Hints
        {
            [AttachedProperty] public static partial int GetRank(DependencyObject target);
        }
        public sealed class Model { }
        [TypedView(typeof(Model))] public sealed class Editor : UserControl { }
        """;

    [Fact]
    public void Generated_members_round_trip_and_explicit_templates_win()
    {
        var (assembly, _) = Compile(Declarations + """

            public static class Probe
            {
                public static bool Run()
                {
                    var control = new SearchBox { Placeholder = "Filter" };
                    if (!Equals(control.GetValue(SearchBox.PlaceholderProperty), "Filter")) return false;
                    control.SetValue(SearchBox.PlaceholderProperty, "Search");
                    Hints.SetRank(control, 42);
                    if (control.Placeholder != "Search" || Hints.GetRank(control) != 42) return false;

                    var key = new DataTemplateKey(typeof(Model));
                    var resources = new ResourceDictionary();
                    TypedViews.Register(resources);
                    if (((DataTemplate)resources[key]).LoadContent() is not Editor) return false;
                    var existing = new ResourceDictionary();
                    existing.MergedDictionaries.Add(new ResourceDictionary { [key] = new DataTemplate(typeof(Model)) });
                    TypedViews.Register(existing);
                    return existing.Count == 0;
                }
            }
            """);
        using var image = new MemoryStream();
        var result = assembly.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var probe = Assembly.Load(image.ToArray()).GetType("Fixture.Probe")!.GetMethod("Run")!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { Assert.Equal(true, probe.Invoke(null, null)); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Theory]
    [InlineData("public partial class A : DependencyObject { [DependencyProperty] public partial int Id {get;init;} }", "TX2500")]
    [InlineData("public static partial class A { [AttachedProperty] public static partial int Read(DependencyObject value); }", "TX2501")]
    [InlineData("[TypedView(typeof(int))] public class A {}", "TX2502")]
    [InlineData("[TypedView(typeof(int))] public class A : FrameworkElement { private A() {} }", "TX2502")]
    [InlineData("class Outer { [TypedView(typeof(int))] private class A : FrameworkElement { } }", "TX2502")]
    [InlineData("class Outer { private class Model {} [TypedView(typeof(Model))] public class A : FrameworkElement {} }", "TX2502")]
    [InlineData("[TypedView(typeof(int))] public class A : FrameworkElement {} [TypedView(typeof(int))] public class B : FrameworkElement {}", "TX2503")]
    [InlineData("public partial class A : DependencyObject { public int IdProperty; [DependencyProperty] public partial int Id {get;set;} }", "TX2504")]
    public void Reports_invalid_declarations_at_the_member(string source, string expected)
    {
        var (_, result) = Compile("using TypedXaml.Wpf; using System.Windows;\n" + source);
        Assert.NotEmpty(result.Diagnostics);
        var otherRules = new WpfNativeDesignTimeAnalyzer().SupportedDiagnostics.Concat(new WpfMigrationAnalyzer().SupportedDiagnostics);
        Assert.DoesNotContain(otherRules, rule => rule.Id == expected);
        Assert.All(result.Diagnostics, diagnostic =>
        {
            Assert.Equal(expected, diagnostic.Id);
            Assert.Equal(1, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        });
    }

    [Theory]
    [InlineData("object", "UserControl", "System.Object")]
    [InlineData("int", "Window", "Window")]
    [InlineData("int", "DialogBase", "Window")]
    public void Rejects_unusable_templates_before_registration(string model, string viewBase, string reason)
    {
        var (assembly, result) = Compile($$"""
            using TypedXaml.Wpf;
            using System.Windows;
            using System.Windows.Controls;
            public class DialogBase : Window { }
            [TypedView(typeof({{model}}))] public class Editor : {{viewBase}} { }
            """);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TX2502", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage());
        Assert.Equal(4, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.TypedViews"));
    }

    [Fact]
    public void Component_Observable_State_Prop_and_auto_tracked_computed_properties_work_at_runtime()
    {
        var (assembly, generated) = Compile("""
            using System.Collections.Generic;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace Fixture
            {
                [Component]
                public partial class FilterCard : UserControl
                {
                    [Prop("All")] public partial string Scope { get; set; }
                    [Observable] private string query = "";
                    [State] private int count;

                    public bool HasFilter => query.Length > 0;
                    public string Summary => HasFilter ? $"{Scope}:{Query} ({Count})" : $"{Scope} ({Count})";
                }

                public static class ReactiveProbe
                {
                    public static bool Run()
                    {
                        var card = new FilterCard();
                        var raised = new List<string?>();
                        card.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

                        card.Query = "laser";
                        if (!card.HasFilter || card.Summary != "All:laser (0)") return false;
                        if (!raised.Contains("Query") || !raised.Contains("HasFilter") || !raised.Contains("Summary")) return false;

                        raised.Clear();
                        card.Count = 3;
                        if (card.Summary != "All:laser (3)") return false;
                        if (!raised.Contains("Count") || !raised.Contains("Summary")) return false;

                        raised.Clear();
                        card.Scope = "Active";
                        if (card.Summary != "Active:laser (3)") return false;
                        if (!raised.Contains("Scope") || !raised.Contains("Summary")) return false;

                        return true;
                    }
                }
            }
            """);
        Assert.Empty(generated.Diagnostics);
        using var image = new MemoryStream();
        var emit = assembly.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var probe = Assembly.Load(image.ToArray()).GetType("Fixture.ReactiveProbe")!.GetMethod("Run")!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { Assert.Equal(true, probe.Invoke(null, null)); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Does_not_emit_helpers_for_unrelated_attributes()
    {
        var (_, result) = Compile("""
            namespace Other;
            public sealed class DependencyPropertyAttribute : System.Attribute { }
            public class Example { [DependencyProperty] public string Value { get; set; } = ""; }
            """);
        Assert.Empty(result.GeneratedTrees);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Existing_property_users_keep_their_third_party_part_attribute()
    {
        var (assembly, result) = Compile("""
            using Other;
            using TypedXaml.Wpf;
            namespace Other { public sealed class PartAttribute : System.Attribute { } }
            public partial class Widget : System.Windows.DependencyObject
            {
                [DependencyProperty] public partial bool Ready { get; set; }
                [Part] public int Component { get; set; }
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.PartAttribute"));
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.RoutedEventAttribute"));
        Assert.DoesNotContain(assembly.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("protected override void OnStartup(StartupEventArgs e) { base.OnStartup(e); }", false)]
    public void Startup_registration_respects_existing_override(string startup, bool generated)
    {
        var (assembly, _) = Compile(Declarations +
            $"\npublic partial class App : Application {{ [AttachedProperty] public static partial bool GetBusy(DependencyObject target); {startup} public static void Main() {{}} }}",
            OutputKind.WindowsApplication);
        Assert.DoesNotContain(assembly.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var method = Assert.Single(assembly.GetTypeByMetadataName("Fixture.App")!.GetMembers("OnStartup"));
        Assert.Equal(generated, method.Locations[0].SourceTree!.FilePath.EndsWith(".g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Cross_assembly_generated_components_bind_and_validate_in_consuming_app()
    {
        var (library, _) = Compile(Declarations);
        using var image = new MemoryStream();
        var emitted = library.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var reference = MetadataReference.CreateFromImage(image.ToArray());
        var declarations = " xmlns:lib=\"clr-namespace:Fixture;assembly=" + library.AssemblyName + "\"";

        NativeTestSchema.Prepare("""
            <StackPanel>
              <lib:SearchBox Placeholder="{wx:Bind Name}" lib:Hints.Rank="{wx:Bind Count}" />
            </StackPanel>
            """, declarations: declarations, reference: reference).AssertSuccess(2);

        NativeTestSchema.Prepare("""
            <StackPanel>
              <lib:SearchBox Placeholder="{wx:Bind Missing}" />
            </StackPanel>
            """, declarations: declarations, reference: reference).AssertFailure("TX0215");
    }

    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

    internal static (Compilation Compilation, GeneratorDriverRunResult Result) Compile(string source,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        var token = TestContext.Current.CancellationToken;
        var input = CSharpCompilation.Create("ComponentTest_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, cancellationToken: token)], References,
            new CSharpCompilationOptions(outputKind).WithNullableContextOptions(NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(new WpfComponentGenerator())
            .RunGeneratorsAndUpdateCompilation(input, out var result, out _, token);
        return (result, driver.GetRunResult());
    }
}
