using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeShortcutCallTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    private const string ShortcutModel = """
        using System.ComponentModel;
        using System.Threading.Tasks;

        namespace NativePrepareFixture;

        public sealed class ShortcutModel : INotifyPropertyChanged
        {
            public bool CanSave => true;
            public string Name => "Checkout";
            public int Count => 1;
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

            public void Save(string name) { }
            public Task SaveAsync(string name) => Task.CompletedTask;
            public ValueTask SaveLater(string name) => default;
            public int ReadCount() => Count;
        }
        """;

    [Theory]
    [InlineData("Save(Name)", "Save", false)]
    [InlineData("SaveAsync(Name), When='CanSave'", "SaveAsync", true)]
    [InlineData("SaveLater(Name), When='CanSave &amp;&amp; Name.Length > 0'", "SaveLater", true)]
    public void Keeps_the_stock_KeyBinding_and_compiles_a_command_for_the_typed_method(
        string call, string method, bool guarded)
    {
        var fixture = Prepare(InInputBindings(KeyBinding(call)));
        fixture.AssertSuccess(1);

        var binding = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "KeyBinding"));
        Assert.Equal(Wpf + "UserControl.InputBindings", binding.Parent!.Name);
        Assert.Equal("Ctrl+S", (string?)binding.Attribute("Gesture"));
        Assert.Null(binding.Attribute("CommandParameter"));
        Assert.Null(binding.Attribute("CommandTarget"));

        var command = Assert.IsType<XAttribute>(binding.Attribute("Command")).Value;
        Assert.StartsWith("{", command, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Call", command, StringComparison.Ordinal);

        var source = fixture.Result.GeneratedSource;
        Assert.Contains(CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>(),
            invocation => invocation.Expression is MemberAccessExpressionSyntax member &&
                member.Name.Identifier.ValueText == method);
        Assert.Equal(guarded, source.Contains("CanSave", StringComparison.Ordinal));
    }

    [Fact]
    public void Uses_the_scope_of_a_nested_InputBindings_owner_and_keeps_ordinary_commands()
    {
        var fixture = Prepare($$"""
            <Grid wx:Scope.DataType="local:ShortcutModel">
              <Grid.InputBindings>
                {{KeyBinding("Save(Name)")}}
                <KeyBinding Gesture="Ctrl+O" Command="{x:Static ApplicationCommands.Open}" />
              </Grid.InputBindings>
            </Grid>
            """, dataType: null);
        fixture.AssertSuccess(1);

        var bindings = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "KeyBinding");
        Assert.Collection(bindings, typed =>
        {
            Assert.Equal(Wpf + "Grid.InputBindings", typed.Parent!.Name);
            Assert.DoesNotContain("wx:Call", (string)typed.Attribute("Command")!, StringComparison.Ordinal);
        }, stock =>
        {
            Assert.Equal("Ctrl+O", (string?)stock.Attribute("Gesture"));
            Assert.Equal("{x:Static ApplicationCommands.Open}", (string?)stock.Attribute("Command"));
        });
    }

    [Theory]
    [InlineData("Missing()")]
    [InlineData("Save(Count)")]
    [InlineData("ReadCount()")]
    [InlineData("Save(sender)")]
    [InlineData("Save(args)")]
    [InlineData("Save(Name), When='Count'")]
    [InlineData("Save(Name), When='UnknownGuard'")]
    public void Reports_bad_calls_and_guards_at_the_authored_Command(string call)
    {
        AssertCommandFailure(Prepare(InInputBindings(KeyBinding(call))));
    }

    [Theory]
    [InlineData(""" CommandParameter="ignored" """)]
    [InlineData(""" CommandTarget="{x:Null}" """)]
    public void Rejects_an_authored_CommandParameter_or_CommandTarget(string conflict)
    {
        AssertCommandFailure(Prepare(InInputBindings(KeyBinding("Save(Name)", conflict))));
    }

    [Fact]
    public void Rejects_an_authored_property_element_for_CommandParameter()
    {
        AssertCommandFailure(Prepare(InInputBindings("""
            <KeyBinding Gesture="Ctrl+S" Command="{wx:Call Save(Name)}">
              <KeyBinding.CommandParameter><x:Null /></KeyBinding.CommandParameter>
            </KeyBinding>
            """)));
    }

    [Theory]
    [InlineData("""
        <UserControl.InputBindings>
          <MouseBinding MouseAction="LeftClick" Command="{wx:Call Save(Name)}" />
        </UserControl.InputBindings>
        """)]
    [InlineData("""
        <UserControl.Resources>
          <KeyBinding x:Key="Shortcut" Gesture="Ctrl+S" Command="{wx:Call Save(Name)}" />
        </UserControl.Resources>
        """)]
    [InlineData("""
        <UserControl.Resources>
          <DataTemplate x:Key="Deferred" wx:Scope.DataType="local:ShortcutModel">
            <Grid>
              <Grid.InputBindings>
                <KeyBinding Gesture="Ctrl+S" Command="{wx:Call Save(Name)}" />
              </Grid.InputBindings>
            </Grid>
          </DataTemplate>
        </UserControl.Resources>
        """)]
    public void Rejects_non_keyboard_or_non_eager_placement(string markup)
    {
        AssertCommandFailure(Prepare(markup));
    }

    [Fact]
    public void Requires_a_typed_source_on_the_InputBindings_owner()
    {
        AssertCommandFailure(Prepare(InInputBindings(KeyBinding("Save(Name)")), dataType: null));
    }

    private static NativeFixture Prepare(string markup, string? dataType = "local:ShortcutModel") =>
        NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: ShortcutModel);

    private static string InInputBindings(string binding) => $"""
        <UserControl.InputBindings>
          {binding}
        </UserControl.InputBindings>
        """;

    private static string KeyBinding(string call, string otherAttributes = "") => $$"""
        <KeyBinding Gesture="Ctrl+S" Command="{wx:Call {{call}}}"{{otherAttributes}} />
        """;

    private static void AssertCommandFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0233");
        var authored = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants().Attributes("Command"));
        var location = (IXmlLineInfo)authored;
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Id == "TX0233" && diagnostic.IsError && diagnostic.FilePath == fixture.Input.FilePath &&
            diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition);
    }
}
