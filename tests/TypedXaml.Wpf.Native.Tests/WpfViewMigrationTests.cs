using System;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfViewMigrationTests
{
    private const string Design = """
        xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        mc:Ignorable="d" d:DataContext="{d:DesignInstance Type=local:Order}"
        """;

    private const string Model = """
        namespace NativePrepareFixture
        {
            public sealed class Order : System.ComponentModel.INotifyPropertyChanged
            {
                public string Name { get; set; } = "";
                public bool Ready => true;
                public Order[] Children => [];
                public object Current => this;
                public System.Threading.Tasks.Task<Order> Latest => System.Threading.Tasks.Task.FromResult(this);
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            }
        }
        """;

    [Fact]
    public void A_confirmed_design_model_covers_editors_and_display_in_one_scope_without_reformatting_the_buffer()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Tag='🚲 &amp; Co'>
              <TextBlock Text="{Binding Name}" />
              <TextBox Text='{Binding Name, UpdateSourceTrigger=PropertyChanged}' />
              <Button IsEnabled="{Binding Ready}" />
            </StackPanel>
            """, dataType: null, declarations: Design, extraSource: Model);
        var source = fixture.Input.Text.Replace(" xmlns:wx=\"urn:typed-xaml\"", "").ReplaceLineEndings("\r\n");
        var plan = Plan(fixture, source);
        Assert.NotNull(plan);
        Assert.Equal("NativePrepareFixture.Order", plan.Model);
        Assert.True(plan.AddsScope);
        Assert.Equal(3, plan.Changes);
        Assert.Empty(plan.Kept);
        Assert.True(plan.Fix.TryApply(source, out var updated));
        Assert.Equal(source.Replace("<UserControl ", "<UserControl xmlns:tx=\"urn:typed-xaml\" ")
            .Replace("Type=local:Order}\"", "Type=local:Order}\" tx:Scope.DataType=\"local:Order\"")
            .Replace("{Binding Name}", "{tx:Bind Name, Mode=OneWay}")
            .Replace("{Binding Name,", "{tx:Bind Name,")
            .Replace("{Binding Ready}", "{tx:Bind Ready, Mode=OneWay}"), updated);
        var input = fixture.Input with { Text = updated };
        var result = new WpfNativeBindingCompiler().Prepare(input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        (fixture with { Input = input, Result = result }).AssertSuccess(3);
        Assert.Null(Plan(fixture, updated));
        var stale = source.Replace("Order}", "Other}");
        Assert.False(plan.Fix.TryApply(stale, out var preserved));
        Assert.Equal(stale, preserved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_root_conversions_are_included_and_ambiguous_or_explicit_sources_are_reviewable(bool shorthand)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{Binding Name}" />
              <TextBlock Text="{Binding Name, Converter={StaticResource Convert}}" />
              <TextBlock Tag="{Binding Name}" />
              <TextBlock><TextBlock.Text><Binding Path="Name" Mode="OneWay"/></TextBlock.Text></TextBlock>
              <TextBlock Text="{Binding Name, ElementName=Editor}" />
              <TextBlock Text="{Binding Missing}" />
              <TextBlock Text="{Binding Name}" wx:Scope.DataType="local:Order" />
              <TextBlock d:DataContext="{d:DesignInstance Type=local:Order}" Text="{Binding Name}" />
              <TextBlock DataContext="{Binding Child}" Text="{Binding Name}" />
            </StackPanel>
            """, dataType: "local:Order", declarations: """
            xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
            xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d"
            """, extraSource: Model);
        var source = fixture.Input.Text;
        var plan = Plan(fixture, source, shorthand);
        Assert.NotNull(plan);
        Assert.False(plan.AddsScope);
        Assert.Equal(1, plan.Changes);
        Assert.Equal(9, plan.Kept.Length);
        Assert.Contains(plan.Kept, item => item.Reason.Contains("Binding elements", StringComparison.Ordinal));
        Assert.Contains(plan.Kept, item => item.Reason.Contains("Converter", StringComparison.Ordinal));
        Assert.Contains(plan.Kept, item => item.Reason.Contains("TextBlock.Tag", StringComparison.Ordinal));
        Assert.Contains(plan.Kept, item => item.Reason.Contains("ElementName", StringComparison.Ordinal));
        Assert.Contains(plan.Kept, item => item.Path == "Missing" && item.PossibleError);
        Assert.DoesNotContain(plan.Kept, item => item.PossibleError && item.Reason.Contains("ElementName"));
        Assert.True(plan.Fix.TryApply(source, out var updated));
        var first = source.IndexOf("{Binding Name}", StringComparison.Ordinal);
        Assert.Equal(source.Remove(first, "{Binding Name}".Length)
            .Insert(first, shorthand ? "{Bind Name, Mode=OneWay}" : "{wx:Bind Name, Mode=OneWay}"), updated);
    }

    [Theory]
    [InlineData("""<wx:For Each="{wx:Bind Children}"><TextBlock Text="{Binding Name}"/></wx:For>""")]
    [InlineData("""<wx:Await Task="Latest"><wx:Loaded><TextBlock Text="{Binding Name}"/></wx:Loaded></wx:Await>""")]
    [InlineData("""<wx:Match Value="{wx:Bind Current}"><wx:When Type="local:Order"><TextBlock Text="{Binding Name}"/></wx:When></wx:Match>""")]
    [InlineData("""<ListBox x:Name="Master" ItemsSource="{wx:Bind Children}"/><ContentControl wx:ContentControl.DetailOf="Master"><TextBlock Text="{Binding Name}"/></ContentControl>""")]
    [InlineData("""<ListBox x:Name="Master" ItemsSource="{wx:Bind Children}"/><ContentControl DetailOf="Master"><TextBlock Text="{Binding Name}"/></ContentControl>""")]
    public void Inferred_item_templates_do_not_use_the_confirmed_root_contract(string nested)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{Binding Name}"/>
              {{nested}}
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var token = TestContext.Current.CancellationToken;
        var text = fixture.Input.Text;
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(text.LastIndexOf("{Binding Name}", StringComparison.Ordinal), 0), fixture.Options, token));
        var plan = WpfViewMigration.Create(fixture.Input, fixture.Compilation, new TextSpan(1, 0),
            fixture.Options, true, false, token);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Changes);
        Assert.Single(plan.Kept);
        Assert.True(plan.Fix.TryApply(fixture.Input.Text, out var updated));
        Assert.Contains(nested, updated);
    }

    [Theory]
    [InlineData("""<Binding Path="Missing"/>""")]
    [InlineData("""<Binding><Binding.Path>Missing</Binding.Path></Binding>""")]
    public void A_misspelled_object_binding_in_the_root_scope_stays_in_the_preview(string binding)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{Binding Name}"/>
              <TextBlock><TextBlock.Text>{{binding}}</TextBlock.Text></TextBlock>
              <StackPanel wx:Scope.DataType="local:Order">
                <TextBlock><TextBlock.Text>{{binding}}</TextBlock.Text></TextBlock>
              </StackPanel>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model);
        var plan = Plan(fixture, fixture.Input.Text);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Changes);
        Assert.Collection(plan.Kept, first => Assert.True(first.PossibleError),
            second => Assert.False(second.PossibleError));
    }

    [Theory]
    [InlineData("""<ContextMenu IsEnabled="{Binding Ready}"/>""")]
    [InlineData("""<ContextMenu><MenuItem IsEnabled="{Binding Ready}"/></ContextMenu>""")]
    [InlineData("""<ContextMenu><ContextMenu.Items><MenuItem IsEnabled="{Binding Ready}"/></ContextMenu.Items></ContextMenu>""")]
    [InlineData("""<ContextMenu wx:ContextMenu.InheritDataContext="False" IsEnabled="{Binding Ready}"/>""")]
    public void Untyped_popup_bindings_do_not_use_the_confirmed_root_contract(string popup)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{Binding Name}"/>
              <Button><Button.ContextMenu>{{popup}}</Button.ContextMenu></Button>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model);
        fixture.AssertSuccess(0);
        var text = fixture.Input.Text;
        var plan = Plan(fixture, text);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Changes);
        Assert.False(Assert.Single(plan.Kept).PossibleError);
        Assert.True(plan.Fix.TryApply(text, out var updated));
        Assert.Contains(popup, updated);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(text.IndexOf("{Binding Ready}", StringComparison.Ordinal), 0), fixture.Options,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("ContextMenuService.PlacementTarget='{Binding ElementName=Other}'", "", "", "")]
    [InlineData("", "<ContextMenuService.PlacementTarget><Binding ElementName='Other'/></ContextMenuService.PlacementTarget>", "", "")]
    [InlineData("", "", "PlacementTarget='{Binding ElementName=Other}'", "")]
    [InlineData("", "", "", "<ContextMenu.PlacementTarget><Binding ElementName='Other'/></ContextMenu.PlacementTarget>")]
    [InlineData("", "<Button.Style><Style TargetType='Button'><Setter Property='ContextMenuService.PlacementTarget' Value='{Binding ElementName=Other}'/></Style></Button.Style>", "", "")]
    [InlineData("", "<Button.Style><Style TargetType='Button'><Setter Property='{x:Static ContextMenuService.PlacementTargetProperty}' Value='{Binding ElementName=Other}'/></Style></Button.Style>", "", "")]
    [InlineData("", "<Button.Style><Style TargetType='Button'><Setter><Setter.Property>ContextMenuService.PlacementTarget</Setter.Property><Setter.Value><Binding ElementName='Other'/></Setter.Value></Setter></Style></Button.Style>", "", "")]
    public void A_redirected_menu_does_not_inherit_the_view_contract(
        string ownerAttribute, string ownerProperty, string menuAttribute, string menuProperty)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{Binding Name}"/>
              <TextBlock x:Name="Other" DataContext="Another model"/>
              <Button {{ownerAttribute}}>
                {{ownerProperty}}
                <Button.ContextMenu>
                  <ContextMenu wx:ContextMenu.InheritDataContext="True" {{menuAttribute}}>
                    {{menuProperty}}
                    <MenuItem IsEnabled="{Binding Ready}"/>
                  </ContextMenu>
                </Button.ContextMenu>
              </Button>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model);
        fixture.AssertSuccess(0);
        var text = fixture.Input.Text;
        var plan = Plan(fixture, text);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Changes);
        Assert.False(Assert.Single(plan.Kept, item => item.Path == "Ready").PossibleError);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(text.IndexOf("{Binding Ready}", StringComparison.Ordinal), 0), fixture.Options,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("InheritDataContext='True'", true)]
    [InlineData("wx:ContextMenu.InheritDataContext='True'", true)]
    [InlineData("wx:Scope.DataType='local:Order'", false)]
    [InlineData("wx:Scope.DataType='local:Order' wx:ContextMenu.InheritDataContext='True' PlacementTarget='{Binding ElementName=Other}'", false)]
    public void A_menu_can_inherit_the_view_contract_or_declare_a_separate_one(string contract, bool inherited)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock x:Name="Other" Text="{Binding Name}"/>
              <Button>
                <Button.Style>
                  <Style TargetType="Button">
                    <Setter Property="Padding" Value="4"/>
                    <Setter><Setter.Property>Margin</Setter.Property><Setter.Value>2</Setter.Value></Setter>
                  </Style>
                </Button.Style>
                <Button.ContextMenu>
                  <ContextMenu {{contract}}>
                    <ContextMenu.Items><MenuItem IsEnabled="{Binding Ready}"/></ContextMenu.Items>
                  </ContextMenu>
                </Button.ContextMenu>
              </Button>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model, implicitProperties: true);
        var token = TestContext.Current.CancellationToken;
        var caret = new TextSpan(fixture.Input.Text.IndexOf("{Binding Ready}", StringComparison.Ordinal), 0);
        Assert.NotNull(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, caret,
            fixture.Options, token));
        var plan = WpfViewMigration.Create(fixture.Input, fixture.Compilation, new TextSpan(1, 0),
            fixture.Options, true, false, token);
        Assert.NotNull(plan);
        Assert.Equal(inherited ? 2 : 1, plan.Changes);
        Assert.True(plan.Fix.TryApply(fixture.Input.Text, out var updated));
        Assert.Contains(inherited ? "{wx:Bind Ready, Mode=OneWay}" : "{Binding Ready}", updated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_design_only_editor_preserves_an_existing_tx_mapping(bool projectPrefix)
    {
        var fixture = NativeTestSchema.Prepare("""<TextBox Text="{Binding Name}" />""",
            dataType: null, declarations: Design, extraSource: Model);
        var source = fixture.Input.Text.Replace("xmlns:wx=\"urn:typed-xaml\"", projectPrefix ? "" : "xmlns:tx=\"urn:foreign\"");
        if (projectPrefix)
            fixture = fixture with { Options = fixture.Options with { GlobalXmlnsPrefixes = "tx=urn:foreign" } };
        var plan = Plan(fixture, source);
        Assert.NotNull(plan);
        Assert.True(plan.Fix.TryApply(source, out var updated));
        if (!projectPrefix) Assert.Contains("xmlns:tx=\"urn:foreign\"", updated);
        Assert.Contains("xmlns:tx1=\"urn:typed-xaml\"", updated);
        Assert.Contains("tx1:Scope.DataType=\"local:Order\"", updated);
        Assert.Contains("{tx1:Bind Name}", updated);
    }

    [Fact]
    public void No_action_for_inference_alone_bad_design_hints_conflicting_scopes_or_a_non_view_selection()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{Binding Name}" />""",
            dataType: null, declarations: Design, extraSource: Model + """
            namespace NativePrepareFixture
            {
                public partial class View { public View() { DataContext = new Order(); } }
            }
            """);
        var source = fixture.Input.Text;
        Assert.Null(Plan(fixture, source.Replace(Design, "")));
        Assert.Null(Plan(fixture, source.Replace("Type=local:Order", "Type=local:Unknown")));
        Assert.Null(Plan(fixture, source.Replace("Type=local:Order", "Type=local:Order, Type=local:Model")));
        Assert.Null(Plan(fixture, source.Replace("x:Class=", "x:DataType=\"local:Order\" wx:Scope.DataType=\"local:Order\" x:Class=")));
        Assert.Null(Plan(fixture, source.Replace("x:Class=\"NativePrepareFixture.View\"", "")));
        Assert.Null(Plan(fixture with { Input = fixture.Input with { SourceItemGroup = "ApplicationDefinition" } }, source));
        Assert.Null(Plan(fixture, source, position: source.IndexOf("Binding Name", StringComparison.Ordinal)));
        Assert.Throws<OperationCanceledException>(() => Plan(fixture, source, token: new CancellationToken(true)));
    }

    private static WpfViewMigration? Plan(NativeFixture fixture, string source, bool shorthand = false,
        int position = 1, CancellationToken? token = null) =>
        WpfViewMigration.Create(fixture.Input with { Text = source }, fixture.Compilation, new TextSpan(position, 0),
            fixture.Options, false, shorthand, token ?? TestContext.Current.CancellationToken);
}
