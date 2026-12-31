using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeLanguage311Tests
{
    private const string Model = """
        namespace NativePrepareFixture;
        public sealed class Orders : Model { public string Title => "Orders"; }
        public sealed class Other : Model { }
        """;

    private static NativeFixture WithConstructor(string constructor, string declarations = "wx:Scope.DataType=\"Auto\"",
        string body = """<TextBlock Text="{wx:Bind Title}"/>""") =>
        NativeTestSchema.Prepare(body, dataType: null, declarations: declarations,
            extraSource: Model + "\npublic partial class View { " + constructor + " }");

    [Theory]
    [InlineData("public View() { DataContext = new Orders(); }")]
    [InlineData("public View(Orders model) { DataContext = model; }")]
    [InlineData("public View(Orders? model) { this.DataContext = model ?? throw new System.ArgumentNullException(); }")]
    [InlineData("public View(Orders model) => DataContext = model; public View() => DataContext = new Orders();")]
    [InlineData("public View(Orders model) { DataContext = model; var child = new System.Windows.Controls.UserControl { DataContext = new Other() }; }")]
    [InlineData("public View(Orders model) { DataContext = model; var child = new System.Windows.Controls.Button(); child.DataContext = new Other(); }")]
    [InlineData("private System.Windows.Controls.Button child = new(); public View(Orders model) { DataContext = model; child.ClearValue(DataContextProperty); }")]
    public void Auto_checks_the_constructor_model_without_assigning_it_at_runtime(string constructor)
    {
        var fixture = WithConstructor(constructor);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("DataContext=", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Scope.DataType", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        var reference = Assert.Single(WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken));
        Assert.Equal("Orders", reference.Property.ContainingType.Name);
        Assert.Equal("Title", reference.Property.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("public View(Orders model) { if (model != null) DataContext = model; }")]
    [InlineData("public View(Orders model) { DataContext = model; } public View() { }")]
    [InlineData("public View(Orders model) { DataContext = model; } public View() { DataContext = new Other(); }")]
    [InlineData("public View(Orders model) { DataContext = model; } public void Reset() { DataContext = new Other(); }")]
    [InlineData("public View(Orders model) { DataContext = model; ClearValue(DataContextProperty); }")]
    [InlineData("public View(Orders model) { DataContext = model; System.Windows.FrameworkElement alias = this; alias.DataContext = new Other(); }")]
    [InlineData("public View(Orders model) { DataContext = model; var alias = this; alias.ClearValue(DataContextProperty); }")]
    [InlineData("public View(object model) { DataContext = model; }")]
    [InlineData("public Orders Current => (Orders)DataContext;")]
    public void Auto_requires_one_unconditional_contract(string constructor)
    {
        var fixture = WithConstructor(constructor);
        fixture.AssertFailure("TX0200");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("tx:Scope.DataType", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("DataContext=\"{Binding Child}\"")]
    [InlineData("FrameworkElement.DataContext=\"{Binding Child}\"")]
    public void Auto_rejects_a_second_source_on_the_root(string otherSource) =>
        WithConstructor("public View(Orders model) => DataContext = model;", "wx:Scope.DataType=\"Auto\" " + otherSource)
            .AssertFailure("TX0200");

    [Fact]
    public void Explicit_model_contract_beats_constructor_discovery() =>
        WithConstructor("public View(Other model) => DataContext = model;", "wx:Scope.DataType=\"local:Orders\"")
            .AssertSuccess(1);

    [Fact]
    public void Constructor_discovery_requires_opt_in_and_ignores_designer_samples()
    {
        const string constructor = "public View() => DataContext = new Orders();";
        WithConstructor(constructor, declarations: "").AssertFailure("TX0215");
        WithConstructor(constructor, declarations: """
            wx:Scope.DataType="Auto"
            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
            xmlns:d="http://schemas.microsoft.com/expression/blend/2008" mc:Ignorable="d"
            d:DataContext="{d:DesignInstance Type=local:Other}"
            """).AssertSuccess(1);
    }

    [Fact]
    public void Auto_respects_nested_declarations_and_does_not_infer_inside_them()
    {
        const string constructor = "public View(Orders model) => DataContext = model;";
        WithConstructor(constructor, body: """<TextBlock wx:Scope.DataType="local:ParentModel" Text="{wx:Bind ParentOnly}"/>""")
            .AssertSuccess(1);
        WithConstructor(constructor, body: """<TextBlock wx:Scope.DataType="Auto" Text="{wx:Bind Title}"/>""")
            .AssertFailure("TX0200");
    }

    [Fact]
    public void Auto_updates_on_a_constructor_only_edit_and_is_hidden_for_older_packages()
    {
        var fixture = WithConstructor("public View() => DataContext = new Orders();");
        var token = TestContext.Current.CancellationToken;
        var compiler = new WpfNativeBindingCompiler();
        var code = fixture.Compilation.SyntaxTrees.Last();
        var changed = fixture.Compilation.ReplaceSyntaxTree(code, CSharpSyntaxTree.ParseText(
            code.GetText(token).ToString().Replace("new Orders()", "new Other()", StringComparison.Ordinal)));
        var result = compiler.Prepare(fixture.Input, changed, fixture.Options, token);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX0215");

        var caret = fixture.Input.Text.IndexOf("Title", StringComparison.Ordinal) + 2;
        WpfBindingMemberCompletion? Complete(bool supported) => WpfBindingMemberCompletion.Find(fixture.Input,
            fixture.Compilation, fixture.Options, false, caret, token, implicitProperties: false, attributeName: false,
            implicitExtensions: false, supportsGrid35: true, supportsEditor311: supported);
        Assert.Contains("Title", Complete(true)!.Members);
        Assert.Null(Complete(false));
    }

    [Theory]
    [InlineData("Bind")]
    [InlineData("wx:Bind")]
    public void Named_binding_navigates_and_renames_only_the_resolved_property(string extension)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{Bind Path='#Editor.Capt&#x69;on', FallbackValue=Caption}" />
              <TextBlock Text="{Bind #Editor.Caption.Length}" />
              <local:CaptionBox x:Name="Editor" />
            </StackPanel>
            """.Replace("{Bind ", "{" + extension + " ", StringComparison.Ordinal), dataType: null, implicitExtensions: true, extraSource: """
            namespace NativePrepareFixture;
            public sealed class CaptionBox : System.Windows.Controls.TextBox { public string Caption => Text; }
            """);
        fixture.AssertSuccess(2);
        var token = TestContext.Current.CancellationToken;
        var elements = ImmutableArray.CreateBuilder<WpfNamedElementReference>();
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, token, directOnly: false, implicitExtensions: true, namedElements: elements);
        Assert.Equal(2, elements.Count);
        Assert.All(elements, e =>
        {
            Assert.Equal("#Editor", fixture.Input.Text.Substring(e.Usage.Start, e.Usage.Length));
            Assert.Equal("Editor", fixture.Input.Text.Substring(e.Declaration.Start, e.Declaration.Length));
        });
        Assert.Equal(2, references.Length);
        Assert.All(references, r => Assert.Equal("CaptionBox", r.Property.ContainingType.Name));
        var edits = WpfBindingRenameService.FindPropertyEdits(fixture.Input, fixture.Compilation, references[0].Property,
            "Heading", fixture.Options, token, directOnly: false, implicitExtensions: true);
        Assert.Collection(edits,
            e => Assert.Equal(new WpfBindingMigrationEdit(fixture.Input.Text.IndexOf("Capt&#", StringComparison.Ordinal),
                "Capt&#x69;on", "Heading"), e),
            e => Assert.Equal(new WpfBindingMigrationEdit(fixture.Input.Text.IndexOf("Caption.Length", StringComparison.Ordinal),
                "Caption", "Heading"), e));
    }

    [Fact]
    public void Auto_supports_generic_inference_and_preserves_TX0249_for_a_scalar()
    {
        NativeFixture Prepare(string source) => NativeTestSchema.Prepare(
            "<local:Picker x:Name=\"OrdersPicker\" wx:TypeArguments=\"Auto\" ItemsSource=\"{wx:Bind " + source + "}\" />",
            dataType: null, declarations: """wx:Scope.DataType="Auto" """, extraSource: Model + "\n" + """
            public partial class View { public View(Listing model) => DataContext = model; }
            public class Picker<T> : System.Windows.Controls.ComboBox { }
            public sealed class Listing : Model
            {
                public Orders[] Items => [];
                public int Count => 42;
            }
            """);
        var fixture = Prepare("Items");
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.Orders", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var design = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken);
        Assert.True(design.Success, string.Join(Environment.NewLine, design.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(design.GeneratedSource),
            CSharpSyntaxTree.ParseText("""
                namespace NativePrepareFixture;
                public partial class View { private Picker<Orders> Picker => OrdersPicker; }
                """)));
        Prepare("Count").AssertFailure("TX0249");
    }

    [Fact]
    public void Named_binding_completion_respects_page_namescope_and_package_version()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <StackPanel.Resources>
                <DataTemplate x:Key="row"><TextBox x:Name="EditorNested" /></DataTemplate>
              </StackPanel.Resources>
              <TextBox Name="Editor" />
              <TextBlock Text="{Bind #Editor.Text.Length}" />
            </StackPanel>
            """, dataType: null, implicitExtensions: true);
        fixture.AssertSuccess(1);
        var token = TestContext.Current.CancellationToken;
        WpfBindingMemberCompletion? Complete(string path, bool supported = true, bool close = true)
        {
            var input = fixture.Input with
            {
                Text = fixture.Input.Text.Replace("#Editor.Text.Length}", close ? path + "}" : path, StringComparison.Ordinal)
            };
            var caret = input.Text.IndexOf('#') + path.Length;
            return WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options, false, caret, token,
                implicitProperties: false, attributeName: false, implicitExtensions: true, supportsGrid35: true,
                supportsEditor311: supported);
        }
        Assert.Equal("Editor", Assert.Single(Complete("#")!.Members));
        Assert.Equal("Editor", Assert.Single(Complete("#Ed")!.Members));
        Assert.Equal("Editor", Assert.Single(Complete("#", close: false)!.Members));
        Assert.Contains("Text", Complete("#Editor.Te")!.Members);
        Assert.Contains("Text", Complete("#Editor.", close: false)!.Members);
        Assert.Contains("Length", Complete("#Editor.Text.")!.Members);
        Assert.Null(Complete("#", false));
        Assert.Null(Complete("#Editor.", false));
    }

    [Fact]
    public void Unknown_element_diagnostic_selects_the_authored_name_not_a_member_or_fallback()
    {
        const string name = "&#35;Miss&#x69;ng";
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Bind Path='&#35;Miss&#x69;ng.Text', FallbackValue=Missing}" />
            """, dataType: null);
        var result = new WpfNativeBindingCompiler().PrepareForEditor(fixture.Input, fixture.Compilation,
            fixture.Options, namespaceOnly: false, TestContext.Current.CancellationToken);
        var error = Assert.Single(result.Diagnostics, d => d.Id == "TX0215");
        Assert.Equal(new TextSpan(fixture.Input.Text.IndexOf(name, StringComparison.Ordinal), name.Length),
            result.DiagnosticSpans[error]);
    }

    [Fact]
    public void Named_binding_typo_fix_preserves_both_the_name_and_literal_fallback()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox x:Name="Editor" />
              <TextBlock Text="{wx:Bind #Editor.Text.Lenght, FallbackValue=Lenght}" />
            </StackPanel>
            """, dataType: null);
        fixture.AssertFailure("TX0215");
        var value = fixture.Input.Text;
        var selection = new TextSpan(value.IndexOf("Lenght", StringComparison.Ordinal), 6);
        var token = TestContext.Current.CancellationToken;
        var result = new WpfNativeBindingCompiler().PrepareForEditor(fixture.Input, fixture.Compilation,
            fixture.Options, namespaceOnly: false, token);
        var error = Assert.Single(result.Diagnostics, d => d.Id == "TX0215");
        Assert.Equal(selection, result.DiagnosticSpans[error]);
        WpfBindingMigrationQuickFix? Find(bool supported) => WpfBindingMigrationService.FindTypoFix(
            fixture.Input, fixture.Compilation, selection, fixture.Options, false, false, false, token, supportsEditor311: supported);
        Assert.Null(Find(false));
        Assert.True(Find(true)!.TryApply(value, out var updated));
        Assert.Contains("#Editor.Text.Length, FallbackValue=Lenght", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void Canceled_completion_is_hidden_for_older_packages()
    {
        var fixture = NativeTestSchema.Prepare("<Grid/>");
        var input = fixture.Input with
        {
            Text = fixture.Input.Text.Replace("<Grid/>", "<wx:Await><wx:</wx:Await>", StringComparison.Ordinal)
        };
        var caret = input.Text.IndexOf("</wx:Await>", StringComparison.Ordinal);
        var result = WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options, false, caret,
            TestContext.Current.CancellationToken, implicitProperties: false, attributeName: true, implicitExtensions: false,
            supportsGrid35: true, supportsEditor311: false);
        Assert.Contains("Loaded", result!.Members);
        Assert.DoesNotContain("Canceled", result.Members);
    }

    [Theory]
    [InlineData("<TextBox x:Name='Editor'/><TextBox x:Name='Editor'/>")]
    [InlineData("<StackPanel.Resources><DataTemplate x:Key='row'><TextBox x:Name='Editor'/></DataTemplate></StackPanel.Resources>")]
    public void Named_binding_rejects_missing_or_ambiguous_names_even_with_a_typed_model(string source)
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel>" + source + "<TextBlock Text=\"{wx:Bind #Editor.Name}\"/></StackPanel>");
        fixture.AssertFailure("TX0215");
    }
}
