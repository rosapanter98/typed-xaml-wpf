using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeShortcutCallTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    private const string ShortcutModel = """
        using System.ComponentModel;
        using System.Threading.Tasks;

        namespace NativePrepareFixture;

        public sealed class ShortcutModel : INotifyPropertyChanged
        {
            public ShortcutRow[] Rows => new ShortcutRow[0];
            public bool CanSave => true;
            public string Name => "Checkout";
            public int Count => 1;
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

            public void Save(string name) { }
            public void SaveAll() { }
            public void Return(ShortcutRow row) { }
            public Task ReturnAsync(ShortcutRow row) => Task.CompletedTask;
            public Task SaveAsync(string name) => Task.CompletedTask;
            public ValueTask SaveLater(string name) => default;
            public int ReadCount() => Count;
        }

        public sealed class ShortcutRow : INotifyPropertyChanged
        {
            public string Code => "A";
            public bool CanReturn => true;
            public ShortcutRow[] Children => new ShortcutRow[0];
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public void RemoveChild(ShortcutRow child) { }
            public void Remove() { }
        }

        public sealed class CommandEventSource : System.Windows.FrameworkElement
        {
            public event System.Windows.RoutedEventHandler Command { add { } remove { } }
        }

        public sealed class ShadowButton : System.Windows.Controls.Button
        {
            public new object Command { get; set; } = null!;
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
    [InlineData("Button")]
    [InlineData("ToggleButton")]
    [InlineData("MenuItem")]
    [InlineData("Hyperlink")]
    public void Command_guard_leaves_the_authored_IsEnabled_rule_in_place(string control)
    {
        var fixture = Prepare($$"""
            <{{control}} IsEnabled="False" Command="{wx:Call SaveLater(Name), When='CanSave'}" />
            """);
        fixture.AssertSuccess(1);
        var target = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + control));
        Assert.Equal("False", (string?)target.Attribute("IsEnabled"));
        Assert.DoesNotContain("wx:Call", (string)target.Attribute("Command")!, StringComparison.Ordinal);
    }

    [Fact]
    public void Uses_the_inferred_item_type_for_a_command_in_a_template()
    {
        NativeFixture WithCall(string method) => Prepare($$"""
            <ItemsControl ItemsSource="{wx:Bind Rows}">
              <ItemsControl.ItemTemplate>
                <DataTemplate>
                  <Button Command="{wx:Call {{method}}()}" />
                </DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        WithCall("Remove").AssertSuccess(2);
        AssertCommandFailure(WithCall("SaveAll"));
    }

    [Theory]
    [InlineData("Parent.Return(Item)")]
    [InlineData("Parent.ReturnAsync(Item), When='Parent.CanSave &amp;&amp; Item.CanReturn'")]
    [InlineData("Parent.SaveLater(Item.Code), When='Parent.Name.Length > 0'")]
    [InlineData("Parent.SaveAll(), When='Item.CanReturn'")]
    public void Checks_parent_method_and_item_arguments_in_an_inferred_template(string call)
    {
        Prepare(InItemTemplate($$"""<Button Command="{wx:Call {{call}}}" />""")).AssertSuccess(2);
    }

    [Fact]
    public void Uses_an_explicit_template_type_without_an_inferred_collection()
    {
        Prepare("""
            <ListBox>
              <ListBox.ItemTemplate>
                <DataTemplate wx:Scope.DataType="local:ShortcutRow">
                  <StackPanel>
                    <Button Command="{wx:Call Parent.Return(Item)}" />
                    <Button Command="{wx:Call Remove()}" />
                  </StackPanel>
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """).AssertSuccess(2);
    }

    [Theory]
    [InlineData("Parent.Remove()")]
    [InlineData("Parent.Return(Item.Code)")]
    [InlineData("Parent.Save(Item.Name)")]
    [InlineData("Parent.Return(Item), When='Parent.CanReturn'")]
    [InlineData("Parent.Return(Item), When='Item.CanSave'")]
    [InlineData("Parent.Return(Item), When='Parent.Count'")]
    [InlineData("Parent.ReadCount()")]
    public void Reports_parent_and_row_type_errors_at_the_command(string call)
    {
        AssertCommandFailure(Prepare(InItemTemplate($$"""<Button Command="{wx:Call {{call}}}" />""")));
    }

    [Fact]
    public void Resolves_nested_parent_calls_on_the_immediate_owner()
    {
        string Nested(string call) => InItemTemplate($$"""
            <ItemsControl ItemsSource="{wx:Bind Children}">
              <ItemsControl.ItemTemplate>
                <DataTemplate><Button Command="{wx:Call {{call}}}" /></DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        Prepare(Nested("Parent.RemoveChild(Item)")).AssertSuccess(3);
        AssertCommandFailure(Prepare(Nested("Parent.Return(Item)")));
    }

    [Fact]
    public void Parent_calls_require_a_proven_owner_and_an_unchanged_row_scope()
    {
        const string button = """<Button Command="{wx:Call Parent.SaveAll()}" />""";
        AssertCommandFailure(Prepare(button));
        AssertCommandFailure(Prepare(InItemTemplate($$"""
            <StackPanel wx:Scope.DataType="local:ShortcutRow" DataContext="{Binding}">
              {{button}}
            </StackPanel>
            """)));
        AssertCommandFailure(Prepare(InItemTemplate($"""
            <ContentControl>
              <ContentControl.ContentTemplate>
                <DataTemplate wx:Scope.DataType="local:ShortcutRow">{button}</DataTemplate>
              </ContentControl.ContentTemplate>
            </ContentControl>
            """)));
    }

    [Theory]
    [InlineData("TreeView")]
    [InlineData("Menu")]
    public void Rejects_ambiguous_parents_with_item_containers_that_are_also_items_controls(string control)
    {
        AssertCommandFailure(Prepare($$"""
            <{{control}} ItemsSource="{wx:Bind Rows}">
              <{{control}}.ItemTemplate>
                <DataTemplate wx:Scope.DataType="local:ShortcutRow">
                  <Button Command="{wx:Call Parent.Return(Item)}" />
                </DataTemplate>
              </{{control}}.ItemTemplate>
            </{{control}}>
            """));
    }

    private static string InItemTemplate(string body) => $$"""
        <ItemsControl ItemsSource="{wx:Bind Rows}">
          <ItemsControl.ItemTemplate>
            <DataTemplate>{{body}}</DataTemplate>
          </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    [Fact]
    public void A_custom_event_named_Command_still_uses_an_event_handler()
    {
        var fixture = Prepare("""<local:CommandEventSource Command="{wx:Call SaveAll()}" />""");
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var handler = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes("Command"));
        Assert.Matches(@"^[A-Za-z_][A-Za-z0-9_]*$", handler.Value);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Fact]
    public void Keeps_the_WPF_mouse_gesture()
    {
        var fixture = Prepare(InInputBindings("""
            <MouseBinding MouseAction="LeftDoubleClick" Command="{wx:Call Save(Name)}" />
            """));
        fixture.AssertSuccess(1);
        var mouse = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "MouseBinding"));
        Assert.Equal("LeftDoubleClick", (string?)mouse.Attribute("MouseAction"));
    }

    [Theory]
    [InlineData("""<Button Command="{wx:Call Save(Count)}" />""")]
    [InlineData("""<Button Command="{wx:Call Save(sender)}" />""")]
    [InlineData("""<MenuItem Command="{wx:Call Save(Name), When='Count'}" />""")]
    [InlineData("""<Button Command="{wx:Call Save(Name)}" CommandParameter="other" />""")]
    [InlineData("""<MenuItem Command="{wx:Call Save(Name)}"><MenuItem.CommandTarget><Button /></MenuItem.CommandTarget></MenuItem>""")]
    [InlineData("""<local:ShadowButton Command="{wx:Call Save(Name)}" />""")]
    [InlineData("""<TextBox Command="{wx:Call Save(Name)}" />""")]
    [InlineData("""
        <UserControl.InputBindings>
          <MouseBinding MouseAction="LeftClick" Command="{wx:Call Save(Name)}" CommandTarget="{x:Null}" />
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
    public void Rejects_invalid_commands_conflicting_options_and_unsupported_placements(string markup)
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
