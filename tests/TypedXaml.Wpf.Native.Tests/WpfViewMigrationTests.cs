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
    [InlineData("<StackPanel.Style><Style TargetType='StackPanel'><Setter Property='DataContext' Value='{Binding Current}'/></Style></StackPanel.Style>", "")]
    [InlineData("", "Style='{StaticResource Other}'")]
    [InlineData("", "Style='{StaticResource Inherited}'")]
    [InlineData("<StackPanel.Resources><Style TargetType='TextBlock'><Setter Property='DataContext' Value='{Binding Current}'/></Style></StackPanel.Resources>", "")]
    [InlineData("<StackPanel.Resources><Style x:Key='{x:Type TextBlock}' TargetType='TextBlock'><Setter Property='DataContext' Value='{Binding Current}'/></Style></StackPanel.Resources>", "")]
    [InlineData("<StackPanel.Style><Style TargetType='StackPanel'><Style.Triggers><Trigger Property='IsEnabled' Value='True'><Setter Property='DataContext' Value='{Binding Current}'/></Trigger></Style.Triggers></Style></StackPanel.Style>", "")]
    public void A_style_setting_DataContext_keeps_its_subtree_out_of_view_and_single_binding_migration(string inline, string attribute)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Other" TargetType="StackPanel">
                  <Setter Property="FrameworkElement.DataContext" Value="{Binding Current}"/>
                </Style>
                <Style x:Key="Inherited" TargetType="StackPanel" BasedOn="{StaticResource Other}"/>
                <Style x:Key="Plain" TargetType="TextBlock"><Setter Property="Margin" Value="6"/></Style>
                <Style x:Key="Normal" TargetType="TextBlock" BasedOn="{StaticResource Plain}"/>
              </StackPanel.Resources>
              <TextBlock Style="{StaticResource Normal}" Text="{Binding Name}"/>
              <StackPanel {{attribute}}>
                {{inline}}
                <TextBlock Text="{Binding Name}"/>
                <TextBlock Text="{Binding Missing}"/>
              </StackPanel>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model);
        var source = fixture.Input.Text;
        var plan = Plan(fixture, source);
        Assert.NotNull(plan);
        Assert.Equal(1, plan.Changes);
        Assert.True(plan.Fix.TryApply(source, out var updated));
        Assert.Contains("Style=\"{StaticResource Normal}\" Text=\"{wx:Bind Name, Mode=OneWay}\"", updated);
        Assert.DoesNotContain(plan.Kept, item => item.PossibleError);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(source.LastIndexOf("{Binding Name}", StringComparison.Ordinal), 0),
            fixture.Options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_local_style_or_nearer_implicit_style_can_restore_the_inherited_model_for_migration()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <StackPanel.Resources>
                <Style TargetType="TextBlock">
                  <Setter Property="DataContext" Value="{Binding Current}"/>
                </Style>
              </StackPanel.Resources>
              <TextBlock Text="{Binding Name}"/>
              <TextBlock Style="{x:Null}" Text="{Binding Name}"/>
              <Border>
                <Border.Resources>
                  <Style TargetType="TextBlock"><Setter Property="Margin" Value="4"/></Style>
                </Border.Resources>
                <TextBlock Text="{Binding Name}"/>
              </Border>
            </StackPanel>
            """, dataType: "local:Order", extraSource: Model);
        var source = fixture.Input.Text;
        var plan = Plan(fixture, source);
        Assert.NotNull(plan);
        Assert.Equal(2, plan.Changes);
        Assert.True(plan.Fix.TryApply(source, out var updated));
        Assert.Contains("<TextBlock Text=\"{Binding Name}\"/>", updated);
        Assert.Contains("Style=\"{x:Null}\" Text=\"{wx:Bind Name, Mode=OneWay}\"", updated);
        Assert.Contains("<TextBlock Text=\"{wx:Bind Name, Mode=OneWay}\"/>", updated);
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

    [Theory]
    [InlineData("DataContext = model;")]
    [InlineData("this.DataContext = model ?? throw new System.ArgumentNullException(nameof(model));")]
    [InlineData("DataContext = new Order();")]
    public void A_constructor_can_suggest_the_runtime_contract_without_changing_the_batch_migration(string assignment)
    {
        var fixture = WithConstructor(assignment);
        var source = fixture.Input.Text;
        var plan = Discover(fixture, out var needsChoice);
        Assert.NotNull(plan);
        Assert.False(needsChoice);
        Assert.Equal("NativePrepareFixture.Order", plan.Model);
        Assert.Contains("DataContext =", plan.Evidence);
        Assert.True(plan.Fix.TryApply(source, out var result));
        Assert.Contains("wx:Scope.DataType=\"local:Order\"", result);
        Assert.Contains("{wx:Bind Name, Mode=OneWay}", result);
        Assert.Contains("{wx:Bind Name}", result);
        Assert.Contains("Text=\"{Binding Ready, ElementName=Details}\"", result);
        Assert.Null(Plan(fixture, source));
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(source.IndexOf("{Binding Name}", StringComparison.Ordinal), 0),
            fixture.Options, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("if (model is not null) DataContext = model;")]
    [InlineData("if (model is null) return; DataContext = model;")]
    [InlineData("if (model is null) goto Skip; DataContext = model; Skip: return;")]
    [InlineData("System.Action reset = () => DataContext = model;")]
    [InlineData("DataContext = model; DataContext = new Order();")]
    [InlineData("DataContext = model; SetValue(DataContextProperty, new object());")]
    [InlineData("DataContext = model; ClearValue(DataContextProperty);")]
    [InlineData("DataContext = model; SetCurrentValue(System.Windows.FrameworkElement.DataContextProperty, new object());")]
    [InlineData("DataContext = model; ((System.Windows.FrameworkElement)this).DataContext = new object();")]
    [InlineData("DataContext = model; (DataContext) = new object();")]
    [InlineData("DataContext = model; var view = this; view.DataContext = new object();")]
    [InlineData("DataContext = model; (DataContext, _) = (new object(), 1);")]
    [InlineData("var other = new System.Windows.Controls.UserControl { DataContext = model };")]
    [InlineData("var other = new System.Windows.Controls.UserControl(); other.DataContext = model;")]
    [InlineData("var observed = DataContext as Order;")]
    [InlineData("object DataContext; DataContext = model;")]
    [InlineData("object boxed = model; DataContext = boxed;")]
    [InlineData("DataContext = model;", "public View() { }")]
    [InlineData("DataContext = model;", "public void Replace() { DataContext = null; }")]
    public void An_unproven_runtime_model_needs_a_choice(string assignment, string extraMember = "")
    {
        var fixture = WithConstructor(assignment, extraMember);
        Assert.Null(Discover(fixture, out var needsChoice));
        Assert.True(needsChoice);
        var selected = Discover(fixture, out var afterSelection, "NativePrepareFixture.Order");
        Assert.NotNull(selected);
        Assert.False(afterSelection);
        Assert.Contains("explicitly", selected.Evidence);
    }

    [Theory]
    [InlineData("DataContext")]
    [InlineData("FrameworkElement.DataContext")]
    [InlineData("w:FrameworkElement.DataContext")]
    public void A_runtime_root_context_requires_a_choice_even_when_owner_qualified(string property)
    {
        var fixture = WithConstructor("DataContext = model;");
        var source = fixture.Input.Text.Replace("x:Class=",
            $"xmlns:w=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" {property}=\"{{Binding Child}}\" x:Class=");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        Assert.Null(Discover(fixture, out var needsChoice));
        Assert.True(needsChoice);
        Assert.NotNull(Discover(fixture, out _, "NativePrepareFixture.Order"));
    }

    [Fact]
    public void A_picked_type_must_be_accessible_unambiguous_and_have_a_safe_conversion()
    {
        var fixture = WithConstructor("");
        foreach (var name in new[] { "System.Object", "NativePrepareFixture.Unknown", "NativePrepareFixture.View",
                     "NativePrepareFixture.Order+Nested", "NativePrepareFixture.Order\"" })
        {
            Assert.Null(Discover(fixture, out var retry, name));
            Assert.False(retry);
        }
        var typed = fixture with { Input = fixture.Input with
            { Text = fixture.Input.Text.Replace("x:Class=", "x:DataType=\"local:Order\" x:Class=") } };
        Assert.Null(Discover(typed, out _, "NativePrepareFixture.Order"));
        var existing = Discover(typed, out _);
        Assert.NotNull(existing);
        Assert.False(existing.AddsScope);
        var scoped = NativeTestSchema.Prepare("""<StackPanel><TextBlock wx:Scope.DataType="local:Order" Text="{Binding Name}" /></StackPanel>""",
            dataType: null, extraSource: Model);
        Assert.Null(Discover(scoped, out var onlyNested));
        Assert.False(onlyNested);
        var redirected = NativeTestSchema.Prepare("""<TextBlock Text="{Binding Name, ElementName=Other}"/>""", dataType: null);
        Assert.Null(Discover(redirected, out var onlyRedirected));
        Assert.False(onlyRedirected);
    }

    [Fact]
    public void The_picker_excludes_models_that_cannot_guarantee_property_lookup()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{Binding Name}" />""",
            dataType: null, extraSource: Model + Model.Replace("namespace NativePrepareFixture", "namespace OpenModels")
                .Replace("public sealed class Order", "public class Order"));
        var names = WpfViewModelSource.Choices([fixture.Compilation], TestContext.Current.CancellationToken);
        Assert.Contains("NativePrepareFixture.Order", names);
        Assert.DoesNotContain("OpenModels.Order", names);
        Assert.Null(Discover(fixture, out _, "OpenModels.Order"));
    }

    [Fact]
    public void A_referenced_model_uses_its_assembly_and_respects_accessibility()
    {
        var reference = NativeTestSchema.ControlReference("Shop.Contracts", Model
            .Replace("namespace NativePrepareFixture", "namespace Shop.Models") +
            Model.Replace("namespace NativePrepareFixture", "namespace Shop.Internal")
                .Replace("public sealed class Order", "internal sealed class Order"));
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{Binding Name}" />""",
            dataType: null, reference: reference);
        Assert.Null(Discover(fixture, out _, "Shop.Internal.Order"));
        var plan = Discover(fixture, out _, "Shop.Models.Order");
        Assert.NotNull(plan);
        Assert.True(plan.Fix.TryApply(fixture.Input.Text, out var updated));
        Assert.Contains("xmlns:vm=\"clr-namespace:Shop.Models;assembly=Shop.Contracts\"", updated);
        Assert.Contains("wx:Scope.DataType=\"vm:Order\"", updated);
        Assert.Contains("{wx:Bind Name, Mode=OneWay}", updated);
    }

    [Fact]
    public void An_import_adds_only_missing_prefixes_and_preserves_the_original_attribute_coordinates()
    {
        var fixture = WithConstructor("DataContext = model;");
        var source = fixture.Input.Text.Replace("xmlns:local=\"clr-namespace:NativePrepareFixture\"", "xmlns:vm=\"urn:other\"")
            .Replace("xmlns:wx=\"urn:typed-xaml\"", "").Replace("x:Class=", "\r\n    x:Class=")
            .Replace("<StackPanel>", "<StackPanel xmlns:vm1=\"urn:child\">");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        var plan = Discover(fixture, out _);
        Assert.NotNull(plan);
        Assert.True(plan.Fix.TryApply(source, out var updated));
        Assert.Contains("xmlns:vm2=\"clr-namespace:NativePrepareFixture\"", updated);
        Assert.Contains("tx:Scope.DataType=\"vm2:Order\"", updated);
        Assert.Contains("xmlns:vm=\"urn:other\"", updated);
        Assert.Contains("xmlns:vm1=\"urn:child\"", updated);
        Assert.Contains("{tx:Bind Name, Mode=OneWay}", updated);
        Assert.False(plan.Fix.TryApply(" " + source, out _));
        Assert.Null(Discover(fixture with { Input = fixture.Input with { Text = updated } }, out _));
    }

    [Fact]
    public void Conflicting_designer_and_runtime_evidence_never_auto_selects_a_model()
    {
        var fixture = WithConstructor("DataContext = model;");
        var source = fixture.Input.Text.Replace("x:Class=", Design.Replace("local:Order", "local:Model") + " x:Class=");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        Assert.Null(Discover(fixture, out var needsChoice));
        Assert.True(needsChoice);
        var selected = Discover(fixture, out _, "NativePrepareFixture.Order");
        Assert.NotNull(selected);
        Assert.True(selected.Fix.TryApply(source, out var updated));
        Assert.Contains("Type=local:Model", updated);
        Assert.Contains("wx:Scope.DataType=\"local:Order\"", updated);
    }

    private static NativeFixture WithConstructor(string statement, string extraMember = "") =>
        NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{Binding Name}" />
              <TextBox Text="{Binding Name}" />
              <TextBlock Text="{Binding Ready, ElementName=Details}" />
            </StackPanel>
            """, dataType: null, extraSource: Model + $$"""
            namespace NativePrepareFixture
            {
                public partial class View
                {
                    public View(Order model) { {{statement}} }
                    {{extraMember}}
                }
            }
            """);

    private static WpfViewMigration? Discover(NativeFixture fixture, out bool needsChoice, string? selected = null) =>
        WpfViewMigration.Analyze(fixture.Input, fixture.Compilation, new TextSpan(1, 0), fixture.Options, false, false,
            TestContext.Current.CancellationToken, false, false, true, selected, out needsChoice);

    private static WpfViewMigration? Plan(NativeFixture fixture, string source, bool shorthand = false,
        int position = 1, CancellationToken? token = null) =>
        WpfViewMigration.Create(fixture.Input with { Text = source }, fixture.Compilation, new TextSpan(position, 0),
            fixture.Options, false, shorthand, token ?? TestContext.Current.CancellationToken);
}
