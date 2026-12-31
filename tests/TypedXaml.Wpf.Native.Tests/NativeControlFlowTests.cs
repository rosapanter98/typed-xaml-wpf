using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeControlFlowTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace Tx = "urn:typed-xaml";
    private const string Model = """
        namespace NativePrepareFixture;
        public enum LoadState { Idle, Loading, Ready }
        public sealed class OrderResult : Model { public string CustomerName { get; set; } = "Ada"; }
        public class ViewModel : Model
        {
            public Line[] Lines { get; } = [];
            public LoadState State { get; set; } = LoadState.Idle;
            public LoadState? NullableState { get; set; }
            public string EmptyMessage => "Nothing here";
            public System.Threading.Tasks.Task<OrderResult>? LoadOrderTask { get; set; }
        }
        public class Line : Model
        {
            public string ItemText => "Item";
        }
        """;

    [Theory]
    [InlineData("""<wx:If When="{wx:Bind Flag}"><Border><TextBlock Text="{wx:Bind Name}"/></Border></wx:If>""")]
    [InlineData("""<Border wx:Load="{wx:Bind Flag}"><TextBlock Text="{wx:Bind Name}"/></Border>""")]
    [InlineData("""<wx:If When="{Bind Flag}"><Border><TextBlock Text="{Bind Name}"/></Border></wx:If>""")]
    public void Mounts_a_typed_subtree_only_when_the_guard_is_true(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, implicitExtensions: true);
        fixture.AssertSuccess(2);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(view.Descendants(Wpf + "ContentControl"));
        var trigger = Assert.Single(host.Descendants(Wpf + "DataTrigger"));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
        Assert.Single(trigger.Descendants(Wpf + "ControlTemplate"));
        Assert.Single(trigger.Descendants(Wpf + "Border"));
        Assert.DoesNotContain(view.Descendants(), e => e.Name.Namespace == Tx);
        Assert.DoesNotContain(view.Descendants().Attributes(), a => a.Name.Namespace == Tx);
    }

    [Theory]
    [InlineData("Grid.Row", false)]
    [InlineData("Row", true)]
    public void The_conditional_host_keeps_its_panels_layout(string placement, bool implicitProperties)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <Grid>
              <Border {{placement}}="1" Grid.ColumnSpan="2" wx:Load="{wx:Bind Flag}"/>
            </Grid>
            """, implicitProperties: implicitProperties);
        fixture.AssertSuccess(1);
        var host = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "ContentControl"));
        Assert.Equal("1", (string?)host.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)host.Attribute("Grid.ColumnSpan"));
        Assert.Null(Assert.Single(host.Descendants(Wpf + "Border")).Attribute("Grid.Row"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mounting_preserves_an_application_owned_Row_member(bool aliases)
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid>
              <local:Editor Row="custom" wx:Load="{wx:Bind Flag}" />
            </Grid>
            """, implicitProperties: aliases, extraSource: """
            namespace NativePrepareFixture;
            public sealed class Editor : System.Windows.Controls.TextBox { public string Row { get; set; } = ""; }
            """);
        fixture.AssertSuccess(1);
        var host = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "ContentControl"));
        Assert.Null(host.Attribute("Grid.Row"));
        Assert.Equal("custom", (string?)host.Descendants().Single(e => e.Name.LocalName == "Editor").Attribute("Row"));
    }

    [Fact]
    public void A_conditional_mount_can_defer_an_entire_items_control()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:If When="{Bind Flag}">
                <wx:For Each="{Bind Lines}">
                    <TextBlock Text="{Bind ItemText}"/>
                </wx:For>
            </wx:If>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(3);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var template = Assert.Single(xml.Descendants(Wpf + "ControlTemplate"));
        var items = Assert.Single(template.Descendants(Wpf + "ItemsControl"));
        Assert.NotNull(items.Attribute("ItemsSource"));
        Assert.Single(items.Descendants(Wpf + "DataTemplate"));
    }

    [Fact]
    public void Repeated_views_infer_their_source_and_keep_conditional_scope()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:For Each="{Bind Lines}">
                <wx:If When="{Bind Flag}">
                    <TextBlock Text="{Bind ItemText}"/>
                </wx:If>
            </wx:For>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(3);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var items = Assert.Single(xml.Descendants(Wpf + "ItemsControl"));
        Assert.NotNull(items.Attribute("ItemsSource"));
        Assert.Null(items.Attribute("Each"));
        var template = Assert.Single(items.Descendants(Wpf + "DataTemplate"));
        Assert.Single(template.Descendants(Wpf + "DataTrigger"));
        Assert.Single(template.Descendants(Wpf + "TextBlock"));
    }

    [Theory]
    [InlineData("""<wx:If When="{wx:Bind Count}"><TextBlock/></wx:If>""")]
    [InlineData("""<wx:If When="{wx:Bind Flag}"><Button/><Button/></wx:If>""")]
    [InlineData("""<wx:For><Button/></wx:For>""")]
    [InlineData("""<wx:For Each="{wx:Bind Lines}" ItemsSource="{Binding Other}"><Button/></wx:For>""")]
    public void Invalid_declarations_fail_in_authored_xaml(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.Line == 2);
    }

    [Fact]
    public void Invalid_row_members_point_to_the_authored_child()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:For Each="{wx:Bind Lines}">
                <TextBlock Text="{wx:Bind Lines}"/>
            </wx:For>
            """, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0215" && d.Line == 3);
    }

    [Fact]
    public void If_with_Else_compiles_both_branches_as_typed_templates()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:If When="{Bind Flag}">
                <TextBlock Text="{Bind Name}" />
                <wx:Else>
                    <Border><TextBlock Text="{Bind Name}" /></Border>
                </wx:Else>
            </wx:If>
            """, implicitExtensions: true);
        fixture.AssertSuccess(3);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(view.Descendants(Wpf + "ContentControl"));
        var style = Assert.Single(host.Descendants(Wpf + "Style"));
        // Base template is the Else branch (Border) with no Collapsed visibility setter
        var baseSetter = style.Elements(Wpf + "Setter").Single(s => (string?)s.Attribute("Property") == "Template");
        Assert.Single(baseSetter.Descendants(Wpf + "Border"));
        Assert.DoesNotContain(style.Elements(Wpf + "Setter"), s => (string?)s.Attribute("Property") == "Visibility");
        // DataTrigger swaps to the Then branch when Flag is True
        var trigger = Assert.Single(style.Descendants(Wpf + "DataTrigger"));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
        Assert.Empty(trigger.Descendants(Wpf + "Border"));
        Assert.Single(trigger.Descendants(Wpf + "TextBlock"));
        Assert.DoesNotContain(view.Descendants(), e => e.Name.Namespace == Tx);
    }

    [Theory]
    [InlineData("""<wx:If When="{wx:Bind Flag}"><TextBlock/><wx:Else/><wx:Else><TextBlock/></wx:Else></wx:If>""")]
    [InlineData("""<wx:If When="{wx:Bind Flag}"><TextBlock/><wx:Else></wx:Else></wx:If>""")]
    [InlineData("""<wx:If When="{wx:Bind Flag}"><TextBlock/><wx:Else Tag="x"><TextBlock/></wx:Else></wx:If>""")]
    public void Invalid_Else_declarations_fail_with_TX0218(string body)
    {
        var fixture = NativeTestSchema.Prepare(body);
        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void Invalid_binding_inside_Else_reports_TX0215()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:If When="{wx:Bind Flag}">
                <TextBlock Text="{wx:Bind Name}" />
                <wx:Else>
                    <TextBlock Text="{wx:Bind MissingMember}" />
                </wx:Else>
            </wx:If>
            """);
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void Switch_compiles_enum_cases_and_default_into_data_triggers()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Switch Value="{Bind State}">
                <wx:Case Is="Loading">
                    <TextBlock Text="Loading..." />
                </wx:Case>
                <wx:Case Is="Ready">
                    <TextBlock Text="{Bind Name}" />
                </wx:Case>
                <wx:Default>
                    <TextBlock Text="{Bind EmptyMessage}" />
                </wx:Default>
            </wx:Switch>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(3);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(view.Descendants(Wpf + "ContentControl"));
        var style = Assert.Single(host.Descendants(Wpf + "Style"));
        var triggers = style.Descendants(Wpf + "DataTrigger").ToArray();
        Assert.Equal(2, triggers.Length);
        Assert.Equal("Loading", (string?)triggers[0].Attribute("Value"));
        Assert.Equal("Ready", (string?)triggers[1].Attribute("Value"));
        Assert.DoesNotContain(view.Descendants(), e => e.Name.Namespace == Tx);
    }

    [Theory]
    [InlineData("""<wx:Switch Value="{wx:Bind State}"><wx:Case Is="Loadng"><TextBlock/></wx:Case></wx:Switch>""")]
    [InlineData("""<wx:Switch Value="{wx:Bind State}"><wx:Case Is="Ready"><TextBlock/></wx:Case><wx:Case Is="Ready"><Border/></wx:Case></wx:Switch>""")]
    [InlineData("""<wx:Switch Value="{wx:Bind State}"></wx:Switch>""")]
    public void Invalid_Switch_cases_fail_with_TX0218(string body)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void For_with_Empty_binds_outer_scope_and_emits_HasItems_trigger()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:For Each="{Bind Lines}">
                <TextBlock Text="{Bind ItemText}" />
                <wx:Empty>
                    <TextBlock Text="{Bind EmptyMessage}" />
                </wx:Empty>
            </wx:For>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(3);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        var items = Assert.Single(view.Descendants(Wpf + "ItemsControl"));
        var trigger = Assert.Single(items.Descendants(Wpf + "DataTrigger"));
        Assert.Equal("False", (string?)trigger.Attribute("Value"));
        Assert.Contains("HasItems", (string?)trigger.Attribute("Binding"));
        Assert.DoesNotContain(view.Descendants(), e => e.Name.Namespace == Tx);
    }

    [Fact]
    public void Await_infers_Task_result_type_in_Loaded_and_keeps_outer_scope_in_Loading_and_Error()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="{Bind LoadOrderTask}">
                <wx:Loading>
                    <TextBlock Text="{Bind EmptyMessage}" />
                </wx:Loading>
                <wx:Error>
                    <TextBlock Text="{Bind Name}" />
                </wx:Error>
                <wx:Loaded>
                    <TextBlock Text="{Bind CustomerName}" />
                </wx:Loaded>
            </wx:Await>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(5);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(view.Descendants(Wpf + "ContentControl"));
        var triggers = host.Descendants(Wpf + "DataTrigger").ToArray();
        Assert.Equal(["RanToCompletion", "Faulted", "Canceled"], triggers.Select(trigger => (string?)trigger.Attribute("Value")));
        Assert.DoesNotContain(view.Descendants(), e => e.Name.Namespace == Tx);
    }

    [Fact]
    public void Await_canceled_keeps_the_outer_scope_and_branch_local_namespaces()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="LoadOrderTask">
                <wx:Canceled xmlns:inner="urn:typed-xaml">
                    <TextBlock Text="{inner:Bind EmptyMessage}" />
                </wx:Canceled>
                <wx:Loaded><TextBlock Text="{wx:Bind CustomerName}" /></wx:Loaded>
            </wx:Await>
            """, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertSuccess(4);
        Assert.DoesNotContain(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(), e => e.Name.Namespace == Tx);
    }

    [Theory]
    [InlineData("<wx:Canceled><Border /></wx:Canceled><wx:Canceled><Border /></wx:Canceled>", "TX0218")]
    [InlineData("<wx:Canceled />", "TX0218")]
    [InlineData("<wx:Canceled><TextBlock Text=\"{wx:Bind CustomerName}\" /></wx:Canceled>", "TX0215")]
    public void Await_reports_invalid_canceled_branches(string branch, string diagnostic) =>
        NativeTestSchema.Prepare("<wx:Await Task=\"LoadOrderTask\">" + branch +
            "<wx:Loaded><Border /></wx:Loaded></wx:Await>", dataType: "local:ViewModel", extraSource: Model)
            .AssertFailure(diagnostic);

    [Theory]
    [InlineData("{:Bind LoadOrderTask}")]
    [InlineData("{:Async LoadOrderTask}")]
    [InlineData("{wx:Bind LoadOrderTask, Mode=OneWay, Mode=OneWay}")]
    [InlineData("{wx:Bind LoadOrderTask, Path=LoadOrderTask}")]
    [InlineData("{wx:Bind LoadOrderTask,}")]
    [InlineData("{wx:Bind ,LoadOrderTask}")]
    [InlineData("{wx:Bind Path='LoadOrderTask}")]
    [InlineData("{wx:Bind Path=LoadOrderTask'}")]
    [InlineData("{wx:Bind Path='{Binding LoadOrderTask}'}")]
    public void Malformed_await_sources_report_a_XAML_diagnostic(string value) =>
        NativeTestSchema.Prepare("<wx:Await Task=\"" + value +
            "\"><wx:Loaded><TextBlock /></wx:Loaded></wx:Await>", dataType: "local:ViewModel", extraSource: Model)
            .AssertFailure("TX0218");

    [Theory]
    [InlineData("{wx:Bind Path='LoadOrderTask', Mode=OneWay}")]
    [InlineData("{wx:Async Mode=OneWay, Path=&quot;LoadOrderTask&quot;}")]
    [InlineData("{wx:Bind 'LoadOrderTask', Mode='OneWay'}")]
    public void Quoted_await_paths_preserve_the_result_type(string value) =>
        NativeTestSchema.Prepare("<wx:Await Task=\"" + value +
            "\"><wx:Loaded><TextBlock Text=\"{wx:Bind CustomerName}\" /></wx:Loaded></wx:Await>",
            dataType: "local:ViewModel", extraSource: Model).AssertSuccess(3);

    [Fact]
    public void Await_reports_TX0215_for_unknown_member_inside_Loaded()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="{wx:Bind LoadOrderTask}">
                <wx:Loaded>
                    <TextBlock Text="{wx:Bind MissingOnOrder}" />
                </wx:Loaded>
            </wx:Await>
            """, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void Await_without_Loaded_fails_with_TX0218()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="{wx:Bind LoadOrderTask}">
                <wx:Loading><TextBlock Text="Loading..." /></wx:Loading>
            </wx:Await>
            """, dataType: "local:ViewModel", extraSource: Model);
        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void Nested_Switch_Await_IfElse_and_Transition_compose_cleanly()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Switch Value="{Bind NullableState}">
                <wx:Case Is="Ready">
                    <wx:Await Task="LoadOrderTask">
                        <wx:Loading>
                            <TextBlock Text="{Bind EmptyMessage}" />
                        </wx:Loading>
                        <wx:Loaded>
                            <Border Background="#111111" Hover.Background="#222222" Disabled.Background="#333333" Transition="120ms">
                                <wx:If When="{Bind Flag}">
                                    <TextBlock Text="{Bind CustomerName}" />
                                    <wx:Else>
                                        <TextBlock Text="Hidden" />
                                    </wx:Else>
                                </wx:If>
                            </Border>
                        </wx:Loaded>
                    </wx:Await>
                </wx:Case>
            </wx:Switch>
            """, dataType: "local:ViewModel", extraSource: Model, implicitProperties: true, implicitExtensions: true);
        fixture.AssertSuccess(6);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.DoesNotContain(xml.Descendants(), e => e.Name.Namespace == Tx);
        Assert.Contains("ColorAnimation", fixture.Result.PreparedXaml);
        Assert.Contains("RanToCompletion", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void For_with_Empty_and_nested_IfElse_inside_row_preserves_both_scopes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:For Each="{Bind Lines}">
                <wx:If When="{Bind Flag}">
                    <TextBlock Text="{Bind ItemText}" />
                    <wx:Else>
                        <TextBlock Text="Inactive" />
                    </wx:Else>
                </wx:If>
                <wx:Empty>
                    <TextBlock Text="{Bind EmptyMessage}" />
                </wx:Empty>
            </wx:For>
            """, dataType: "local:ViewModel", extraSource: Model, implicitExtensions: true);
        fixture.AssertSuccess(4);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.DoesNotContain(xml.Descendants(), e => e.Name.Namespace == Tx);
    }
}
