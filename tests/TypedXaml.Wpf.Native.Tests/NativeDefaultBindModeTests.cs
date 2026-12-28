using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeDefaultBindModeTests
{
    private const string Model = """
        namespace NativePrepareFixture;

        public sealed class EditableModel : Model
        {
            public string Editable { get; set; } = "";
        }
        """;

    [Theory]
    [InlineData(" OneTime ", "Name", BindingMode.OneTime)]
    [InlineData("OneWay", "Name", BindingMode.OneWay)]
    [InlineData("TwoWay", "Editable", BindingMode.TwoWay)]
    public void Uses_the_view_default_when_a_TextBox_binding_omits_Mode(
        string pageMode, string path, BindingMode expected)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind {path}}}\" />");

        var binding = ReadBinding(fixture);
        Assert.Equal(expected, binding.Mode);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Null(root.Attribute(XName.Get("Scope.DefaultBindMode", "urn:typed-xaml")));
    }

    [Theory]
    [InlineData("OneTime", "Editable", "Default", BindingMode.Default)]
    [InlineData("OneTime", "Editable", "TwoWay", BindingMode.TwoWay)]
    [InlineData("TwoWay", "Name", "OneWay", BindingMode.OneWay)]
    public void Explicit_binding_modes_take_precedence(
        string pageMode, string path, string mode, BindingMode expected)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind {path}, Mode={mode}}}\" />");

        Assert.Equal(expected, ReadBinding(fixture).Mode);
    }

    [Theory]
    [InlineData("TwoWay", "")]
    [InlineData("OneWay", ", Mode=Default")]
    [InlineData(null, "")]
    public void Keeps_TextBox_writer_requirements_when_effective_mode_writes_source(string? pageMode, string option)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind Name{option}}}\" />");

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError &&
            diagnostic.Message.Contains("public, non-init setter", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(" PropertyChanged ", "", UpdateSourceTrigger.PropertyChanged)]
    [InlineData("LostFocus", ", Mode=TwoWay", UpdateSourceTrigger.LostFocus)]
    [InlineData("Explicit", "", UpdateSourceTrigger.Explicit)]
    [InlineData("Default", "", UpdateSourceTrigger.Default)]
    [InlineData("PropertyChanged", ", UpdateSourceTrigger=Default", UpdateSourceTrigger.Default)]
    [InlineData("PropertyChanged", ", UpdateSourceTrigger=LostFocus", UpdateSourceTrigger.LostFocus)]
    [InlineData("Explicit", ", Debounce=150", UpdateSourceTrigger.PropertyChanged)]
    [InlineData("Explicit", ", Mode=OneWay", UpdateSourceTrigger.Default)]
    [InlineData("Explicit", ", Mode=OneTime", UpdateSourceTrigger.Default)]
    public void Resolves_the_view_trigger_on_the_generated_WPF_binding(
        string trigger, string options, UpdateSourceTrigger expected)
    {
        var fixture = NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind Editable{{options}}}" />""",
            dataType: "local:EditableModel", extraSource: Model,
            declarations: $$"""xmlns:tx="urn:typed-xaml" tx:Scope.DefaultUpdateSourceTrigger="{{trigger}}" """);

        var binding = ReadBinding(fixture);
        Assert.Equal(expected, binding.UpdateSourceTrigger);
        Assert.Null(XDocument.Parse(fixture.Result.PreparedXaml).Root!
            .Attribute(XName.Get("Scope.DefaultUpdateSourceTrigger", "urn:typed-xaml")));
    }

    [Fact]
    public void View_defaults_work_together_without_changing_stock_WPF()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{wx:Bind Editable}" />
              <TextBox Text="{Binding Editable}" />
            </StackPanel>
            """, dataType: "local:EditableModel", extraSource: Model,
            declarations: """wx:Scope.DefaultBindMode="TwoWay" wx:Scope.DefaultUpdateSourceTrigger="PropertyChanged" """);

        var binding = ReadBinding(fixture);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        Assert.Equal(UpdateSourceTrigger.PropertyChanged, binding.UpdateSourceTrigger);
        Assert.Contains("{Binding Editable}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wx:Scope.DefaultUpdateSourceTrigger='propertychanged'", "<TextBox />")]
    [InlineData("", "<TextBox wx:Scope.DefaultUpdateSourceTrigger='PropertyChanged' />")]
    public void Rejects_invalid_or_nested_update_defaults(string declarations, string body)
    {
        NativeTestSchema.Prepare(body, declarations: declarations).AssertFailure("TX0218");
    }

    [Fact]
    public void Leaves_stock_WPF_bindings_unchanged()
    {
        var fixture = Prepare("OneTime", """<TextBox Text="{Binding Name}" />""");

        fixture.AssertSuccess(0);
        var textBox = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("TextBox", NativeTestSchema.Presentation)));
        Assert.Equal("{Binding Name}", (string?)textBox.Attribute("Text"));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("oneway")]
    public void Rejects_invalid_view_defaults(string pageMode)
    {
        var fixture = Prepare(pageMode, """<TextBox Text="{wx:Bind Editable}" />""");

        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void Rejects_a_default_declared_on_a_child()
    {
        var fixture = Prepare(null, """<TextBox wx:Scope.DefaultBindMode="OneWay" Text="{wx:Bind Editable}" />""");

        fixture.AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("LiveEditing='True'", "", "", UpdateSourceTrigger.PropertyChanged)]
    [InlineData("", "LiveEditing='True'", "", UpdateSourceTrigger.PropertyChanged)]
    [InlineData("wx:Scope.LiveEditing='True'", "wx:Grid.LiveEditing='False'", "", UpdateSourceTrigger.Default)]
    [InlineData("", "wx:Grid.LiveEditing='True'", ", UpdateSourceTrigger=LostFocus", UpdateSourceTrigger.LostFocus)]
    public void Live_editing_scopes_reuse_the_native_trigger(string view, string grid, string options, UpdateSourceTrigger expected)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid {{grid}}><TextBox Text="{wx:Bind Editable{{options}}}" /></Grid>
            """, dataType: "local:EditableModel", declarations: view, implicitProperties: true, extraSource: Model);
        Assert.Equal(expected, ReadBinding(fixture).UpdateSourceTrigger);
        Assert.DoesNotContain("LiveEditing", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("LiveEditing='True'", "", "", UpdateSourceTrigger.Default)]
    [InlineData("wx:Scope.LiveEditing='True'", "", "", UpdateSourceTrigger.Default)]
    [InlineData("", "LiveEditing='True'", "", UpdateSourceTrigger.Default)]
    [InlineData("", "wx:Grid.LiveEditing='True'", "", UpdateSourceTrigger.Default)]
    [InlineData("LiveEditing='True'", "LiveEditing='False'", "", UpdateSourceTrigger.Default)]
    [InlineData("", "LiveEditing='True'", ", UpdateSourceTrigger=Explicit", UpdateSourceTrigger.Explicit)]
    public void Single_and_whole_view_migration_preserve_text_commit_timing_under_live_editing(
        string view, string grid, string options, UpdateSourceTrigger expected)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid {{grid}}><StackPanel><TextBox Text="{Binding Editable{{options}}}"/></StackPanel></Grid>
            """, dataType: "local:EditableModel", declarations: view, implicitProperties: true, extraSource: Model);
        var token = TestContext.Current.CancellationToken;
        var text = fixture.Input.Text;
        var single = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(text.IndexOf("{Binding", StringComparison.Ordinal), 0), fixture.Options, token);
        var whole = WpfViewMigration.Create(fixture.Input, fixture.Compilation, new TextSpan(1, 0),
            fixture.Options, true, false, token);
        Assert.NotNull(single);
        Assert.NotNull(whole);
        Assert.True(single.TryApply(text, out var migrated));
        Assert.True(whole.Fix.TryApply(text, out var updated));
        Assert.Equal(migrated, updated);
        var compiled = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true)
            .Prepare(fixture.Input with { Text = updated }, fixture.Compilation, fixture.Options, token);
        Assert.Equal(expected, ReadBinding(fixture with { Result = compiled }).UpdateSourceTrigger);
    }

    private static NativeFixture Prepare(string? pageMode, string body)
    {
        var declarations = pageMode is null
            ? ""
            : $"xmlns:scope=\"urn:typed-xaml\" scope:Scope.DefaultBindMode=\"{pageMode}\"";
        return NativeTestSchema.Prepare(body, dataType: "local:EditableModel",
            declarations: declarations, extraSource: Model);
    }

    private static Binding ReadBinding(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var factory = Assembly.Load(image.ToArray()).GetTypes().SelectMany(type => type.GetMethods(
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return Assert.IsType<Binding>(factory.Invoke(null, new object[] { 0 }));
    }
}
