using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeItemsSourceInferenceTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Theory]
    [InlineData("<PriorityBinding><wx:Bind Path='RowOnly' /></PriorityBinding>")]
    [InlineData("<MultiBinding StringFormat='{}{0}'><MultiBinding.Bindings><wx:Bind Path='RowOnly' /></MultiBinding.Bindings></MultiBinding>")]
    public void An_inline_item_template_supplies_the_row_to_binding_collection_children(string collection)
    {
        var fixture = Prepare($$"""
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate>
                <DataTemplate>
                  <TextBlock><TextBlock.Text>{{collection}}</TextBlock.Text></TextBlock>
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{Binding Rows}")]
    [InlineData("{Binding Rows, NotifyOnTargetUpdated=True}")]
    [InlineData("{wx:Bind Rows, NotifyOnTargetUpdated=True}")]
    [InlineData("{wx:Bind Groups[0].Rows, NotifyOnTargetUpdated=True}")]
    [InlineData("{Binding Path=Child.Rows, Mode=OneWay}")]
    [InlineData("{Binding Path=ValueCatalog.Rows, Mode=OneWay}")]
    [InlineData("{Binding ArrayRows}")]
    [InlineData("{wx:Bind Rows, Mode=OneTime}")]
    [InlineData("{wx:Bind Catalog.Rows}")]
    [InlineData("{wx:Bind Groups[0].Rows}")]
    [InlineData("{wx:Bind Batches[0], Mode=OneTime}")]
    [InlineData("{wx:Bind 'Categories[&quot;active&quot;].Rows'}")]
    public void DataGrid_rows_infer_the_collection_item_type(string items)
    {
        var fixture = PrepareGrid(items, """<DataGridTextColumn Binding="{wx:Bind RowOnly}" />""");
        fixture.AssertSuccess(items.StartsWith("{wx:", StringComparison.Ordinal) ? 2 : 1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var column = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn"));
        Assert.Equal("RowOnly", (string?)column.Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("ItemsSource=\"{Binding}\"", "")]
    [InlineData("ItemsSource=\"{Binding Path=.}\"", "")]
    [InlineData("ItemsSource=\"{Binding Mode=OneWay}\"", "")]
    [InlineData("", "<ListBox.ItemsSource><Binding /></ListBox.ItemsSource>")]
    public void Binding_the_collection_data_context_itself_infers_its_item_template(string attribute, string property)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <ListBox {{attribute}}>
              {{property}}
              <ListBox.ItemTemplate><DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """, dataType: "local:ItemGroup", extraSource: Models);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TreeView", "Children", false, false)]
    [InlineData("TreeViewItem", "Children", false, false)]
    [InlineData("Menu", "Children", false, false)]
    [InlineData("MenuItem", "Children", false, false)]
    [InlineData("ContextMenu", "Children", false, false)]
    [InlineData("TreeView", "Peers", false, false)]
    [InlineData("TreeView", "Children", true, false)]
    [InlineData("ListBox", "Children", false, true)]
    public void A_hierarchical_header_needs_a_row_contract_for_every_level_that_reuses_it(
        string host, string path, bool separateChildTemplate, bool inferred)
    {
        var child = separateChildTemplate
            ? """<HierarchicalDataTemplate.ItemTemplate><DataTemplate x:DataType="local:AlternateItemsRow"><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate></HierarchicalDataTemplate.ItemTemplate>"""
            : "";
        var fixture = NativeTestSchema.Prepare($$"""
            <{{host}} ItemsSource="{Binding Rows}">
              <{{host}}.ItemTemplate>
                <HierarchicalDataTemplate ItemsSource="{Binding {{path}}}">
                  {{child}}
                  <TextBlock Text="{wx:Bind RowOnly}" />
                </HierarchicalDataTemplate>
              </{{host}}.ItemTemplate>
            </{{host}}>
            """, dataType: "local:ItemsHost", extraSource: Models);
        if (inferred) fixture.AssertSuccess(separateChildTemplate ? 2 : 1);
        else
        {
            fixture.AssertFailure("TX0215");
            Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
                diagnostic.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("x:DataType='local:IHeaderRow'")]
    [InlineData("DataType='{x:Type local:IHeaderRow}'")]
    public void A_reused_tree_header_accepts_an_explicit_shared_row_type(string scope)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <TreeView ItemsSource="{Binding Rows}">
              <TreeView.ItemTemplate>
                <HierarchicalDataTemplate {{scope}} ItemsSource="{Binding Children}">
                  <TextBlock Text="{wx:Bind Label}" />
                </HierarchicalDataTemplate>
              </TreeView.ItemTemplate>
            </TreeView>
            """, dataType: "local:ItemsHost", extraSource: Models);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.IHeaderRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reused_tree_header_leaves_ordinary_binding_to_the_runtime_row()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TreeView ItemsSource="{Binding Rows}">
              <TreeView.ItemTemplate>
                <HierarchicalDataTemplate ItemsSource="{Binding Children}">
                  <TextBlock Text="{Binding AlternateOnly}" />
                </HierarchicalDataTemplate>
              </TreeView.ItemTemplate>
            </TreeView>
            """, dataType: "local:ItemsHost", extraSource: Models);
        fixture.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("ListBox", "ListBoxItem", "Content", "Direct")]
    [InlineData("ComboBox", "ComboBoxItem", "ContentControl.Content", "Setters")]
    [InlineData("ListView", "ListViewItem", "Content", "Trigger")]
    [InlineData("ListBox", "ListBoxItem", "Content", "BasedOn")]
    [InlineData("TreeView", "TreeViewItem", "Header", "Direct")]
    public void A_container_style_can_replace_the_source_for_its_inline_item_template(
        string control, string container, string content, string placement)
    {
        var setter = $"<Setter Property=\"{content}\" Value=\"{{Binding Detail}}\" />";
        var style = placement switch
        {
            "Setters" => $"<Style.Setters>{setter}</Style.Setters>",
            "Trigger" => $$"""
                <Style.Triggers>
                  <DataTrigger Binding="{Binding Approved}" Value="True">
                    <DataTrigger.Setters>{{setter}}</DataTrigger.Setters>
                  </DataTrigger>
                </Style.Triggers>
                """,
            "BasedOn" => $"<Style.BasedOn><Style TargetType=\"{container}\">{setter}</Style></Style.BasedOn>",
            _ => setter
        };
        var markup = $$"""
            <{{control}} ItemsSource="{Binding Rows}">
              <{{control}}.ItemContainerStyle><Style TargetType="{{container}}">{{style}}</Style></{{control}}.ItemContainerStyle>
              <{{control}}.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate>
              </{{control}}.ItemTemplate>
            </{{control}}>
            """;

        var inferred = Prepare(markup.Replace("AlternateOnly", "RowOnly", StringComparison.Ordinal));
        inferred.AssertFailure("TX0215");
        Assert.Contains(inferred.Result.Diagnostics, issue => issue.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
        Prepare(markup.Replace("<DataTemplate>", "<DataTemplate x:DataType='local:AlternateItemsRow'>", StringComparison.Ordinal))
            .AssertSuccess(1);

        var stock = Prepare(markup.Replace("{wx:Bind AlternateOnly}", "{Binding AlternateOnly}", StringComparison.Ordinal));
        stock.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(stock.ParseOriginal(), stock.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("ItemContainerStyle='{StaticResource Styling}'", "")]
    [InlineData("ItemContainerStyle='{StaticResource ResourceKey=Styling}'", "")]
    [InlineData("", "<ListBox.ItemContainerStyle><StaticResource ResourceKey='Styling' /></ListBox.ItemContainerStyle>")]
    public void A_keyed_container_style_can_replace_the_source_for_its_inline_item_template(string attribute, string property)
    {
        var markup = $$"""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Styling" TargetType="ListBoxItem"><Setter Property="Content" Value="{Binding Detail}" /></Style>
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" {{attribute}}>
                {{property}}
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """;

        var inferred = Prepare(markup.Replace("AlternateOnly", "RowOnly", StringComparison.Ordinal));
        inferred.AssertFailure("TX0215");
        Assert.Contains(inferred.Result.Diagnostics, issue =>
            issue.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));

        var explicitScope = Prepare(markup.Replace("<DataTemplate>", "<DataTemplate wx:Scope.DataType='local:AlternateItemsRow'>", StringComparison.Ordinal));
        explicitScope.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", explicitScope.Result.GeneratedSource, StringComparison.Ordinal);

        var stock = Prepare(markup.Replace("{wx:Bind AlternateOnly}", "{Binding AlternateOnly}", StringComparison.Ordinal));
        stock.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(stock.ParseOriginal(), stock.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("FrameworkElement.Margin", "4", false)]
    [InlineData("ContentControl.Content", "{Binding Detail}", true)]
    public void A_keyed_style_without_target_type_can_name_the_setter_owner(string property, string value, bool redirects)
    {
        var fixture = Prepare($$"""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Styling"><Setter Property="{{property}}" Value="{{value}}" /></Style>
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" ItemContainerStyle="{StaticResource Styling}">
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """);

        if (redirects) fixture.AssertFailure("TX0215");
        else fixture.AssertSuccess(1);
    }

    [Fact]
    public void A_keyed_style_with_an_unresolved_base_does_not_remove_the_style_selector_safeguard()
    {
        Prepare("""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="BaseStyling" TargetType="ListBoxItem"><Setter Property="Content" Value="{Binding Detail}" /></Style>
                <Style x:Key="Styling" TargetType="ListBoxItem" BasedOn="{StaticResource BaseStyling}" />
                <local:ContainerStyleSelector x:Key="ContainerStyleSelector" />
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" ItemContainerStyle="{StaticResource Styling}"
                       ItemContainerStyleSelector="{StaticResource ContainerStyleSelector}">
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("ItemContainerStyle='{StaticResource Styling}'", "", false)]
    [InlineData("", "<ListBox.ItemContainerStyle><StaticResource ResourceKey='Styling' /></ListBox.ItemContainerStyle>", true)]
    public void A_keyed_container_style_lookup_respects_resource_order(string attribute, string property, bool redirects)
    {
        var fixture = Prepare($$"""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Styling" TargetType="ListBoxItem"><Setter Property="Padding" Value="4" /></Style>
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" {{attribute}}>
                <ListBox.Resources>
                  <Style x:Key="Styling" TargetType="ListBoxItem"><Setter Property="Content" Value="{Binding Detail}" /></Style>
                </ListBox.Resources>
                {{property}}
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """);

        if (redirects) fixture.AssertFailure("TX0215");
        else fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("ItemContainerStyleSelector='{StaticResource ContainerStyleSelector}'", "")]
    [InlineData("", "<ListBox.ItemContainerStyleSelector><StaticResource ResourceKey='ContainerStyleSelector' /></ListBox.ItemContainerStyleSelector>")]
    public void A_container_style_selector_can_replace_the_inferred_source(string selectorAttribute, string selectorElement)
    {
        Prepare($$"""
            <ListBox ItemsSource="{Binding Rows}" {{selectorAttribute}}>
              {{selectorElement}}
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("<ListBox.ItemContainerStyle><Style TargetType='ListBoxItem'><Setter Property='Margin' Value='4'/></Style></ListBox.ItemContainerStyle>", "")]
    [InlineData("<ListBox.ItemContainerStyle><Style TargetType='ListBoxItem'><Style.Triggers><Trigger Property='IsSelected' Value='True'><Setter Property='Background' Value='Red'/></Trigger></Style.Triggers></Style></ListBox.ItemContainerStyle>", "")]
    [InlineData("", "ItemContainerStyle='{StaticResource Styling}'")]
    [InlineData("<ListBox.ItemContainerStyle><Style TargetType='ListBoxItem'><Setter Property='Margin' Value='4'/></Style></ListBox.ItemContainerStyle>", "ItemContainerStyleSelector='{StaticResource ContainerStyleSelector}'")]
    [InlineData("", "ItemContainerStyleSelector='{x:Null}'")]
    [InlineData("<ListBox.ItemContainerStyleSelector><x:Null /></ListBox.ItemContainerStyleSelector>", "")]
    public void A_non_redirecting_container_style_keeps_item_inference(string style, string styleAttribute)
    {
        Prepare($$"""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Styling" TargetType="ListBoxItem"><Setter Property="Background" Value="Red"/></Style>
                <local:ContainerStyleSelector x:Key="ContainerStyleSelector" />
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" {{styleAttribute}}>
                {{style}}
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """).AssertSuccess(1);
    }

    [Theory]
    [InlineData("local:OpenItemGroup", "{Binding}")]
    [InlineData("local:ItemGroup", "{Binding Converter={StaticResource Other}}")]
    [InlineData("local:MixedItems", "{Binding}")]
    [InlineData("local:SplitItems", "{Binding}")]
    [InlineData("local:SplitIndexer", "{Binding}")]
    [InlineData("local:SplitEnumerator", "{Binding .}")]
    [InlineData("local:SplitCopy", "{Binding}")]
    [InlineData("local:ProviderItemGroup", "{Binding}")]
    public void A_runtime_shaped_whole_source_does_not_type_the_template(string scope, string items)
    {
        NativeTestSchema.Prepare($$"""
            <ListBox ItemsSource="{{items}}">
              <ListBox.ItemTemplate><DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """, dataType: scope, extraSource: Models).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("Rows")]
    [InlineData("Next.Rows")]
    public void Sealed_dependency_property_sources_supply_an_inline_template_and_grid_columns(string path)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <ListBox ItemsSource="{wx:Bind {{path}}}">
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
              <DataGrid ItemsSource="{wx:Bind {{path}}}">
                <DataGrid.Columns><DataGridTextColumn Binding="{wx:Bind RowOnly}" /></DataGrid.Columns>
              </DataGrid>
            </StackPanel>
            """, dataType: "local:FinalRowPicker", extraSource: Models);
        fixture.AssertSuccess(4);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local:OpenRowPicker", "{wx:Bind Rows}")]
    [InlineData("local:FinalRowPicker", "{wx:Bind Rows, FallbackValue={x:Null}}")]
    public void A_polymorphic_or_modified_dependency_property_path_requires_an_explicit_row(
        string dataType, string source)
    {
        var markup = $$"""
            <ListBox ItemsSource="{{source}}">
              <ListBox.ItemTemplate><DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """;
        var inferred = NativeTestSchema.Prepare(markup, dataType, extraSource: Models);
        inferred.AssertFailure("TX0215");
        Assert.Contains(inferred.Result.Diagnostics, d => d.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
        NativeTestSchema.Prepare(markup.Replace("<DataTemplate>", "<DataTemplate x:DataType='local:ItemsRow'>"),
            dataType, extraSource: Models).AssertSuccess(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dependency_property_item_inference_defers_to_custom_items_controls(bool classBackedRoot)
    {
        const string body = """
            <ListBox.ItemTemplate>
              <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
            </ListBox.ItemTemplate>
            """;
        var fixture = NativeTestSchema.Prepare($$"""
            <local:OpenSelfItemsRoot ItemsSource="{wx:Bind Rows}">{{body}}</local:OpenSelfItemsRoot>
            """, dataType: "local:FinalRowPicker", extraSource: Models);
        if (classBackedRoot)
        {
            var input = fixture.Input with
            {
                Text = $$"""
                    <ListBox xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                             xmlns:wx="urn:typed-xaml" xmlns:local="clr-namespace:NativePrepareFixture"
                             x:Class="NativePrepareFixture.OpenSelfItemsRoot" x:DataType="local:FinalRowPicker"
                             ItemsSource="{wx:Bind Rows}">{{body}}</ListBox>
                    """
            };
            fixture = fixture with { Input = input, Result = new WpfNativeBindingCompiler().Prepare(input,
                fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken) };
        }
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_grid_and_column_types_override_inference_in_their_respective_scopes()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Binding Rows}" wx:RowType="local:AlternateItemsRow">
              <DataGrid.Columns>
                <DataGridTextColumn Binding="{wx:Bind AlternateOnly}" />
                <DataGridTextColumn x:DataType="local:ItemsRow" Binding="{wx:Bind RowOnly}" />
              </DataGrid.Columns>
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("DataType='{x:Type local:AlternateItemsRow}'")]
    [InlineData("x:DataType='local:AlternateItemsRow'")]
    public void Inline_item_template_uses_inference_unless_it_authors_a_type(string declaration)
    {
        var member = declaration.Length == 0 ? "RowOnly" : "AlternateOnly";
        var fixture = Prepare($$"""
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate>
                <DataTemplate {{declaration}}>
                  <TextBlock Text="{wx:Bind {{member}}}" />
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """);
        fixture.AssertSuccess(1);
        var template = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataTemplate"));
        Assert.Equal(declaration.StartsWith("DataType", StringComparison.Ordinal) ? "{x:Type local:AlternateItemsRow}" : null,
            (string?)template.Attribute("DataType"));
        Assert.Contains("global::NativePrepareFixture." + (declaration.Length == 0 ? "ItemsRow" : "AlternateItemsRow"),
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("local:ItemsHost", "")]
    [InlineData("local:ItemsHost", ", NotifyOnTargetUpdated=True")]
    public void Named_root_items_source_types_the_inline_template_in_its_own_namescope(string? dataType, string options)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind Rows, ElementName=Root{{options}}}">
              <ComboBox.ItemTemplate>
                <DataTemplate><TextBlock x:Name="Root" Text="{tx:Bind AlternateOnly}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """, dataType);

        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("ElementName = \"Root\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        if (options.Length != 0)
            Assert.Contains("NotifyOnTargetUpdated = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "AlternateOnly", false)]
    [InlineData("x:DataType='local:ItemsRow'", "RowOnly", true)]
    public void An_unsealed_named_root_requires_an_explicit_row_scope(string declaration, string member, bool explicitScope)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind Rows, ElementName=Root}">
              <ComboBox.ItemTemplate>
                <DataTemplate {{declaration}}><TextBlock Text="{tx:Bind {{member}}}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """, sealedRoot: false);

        if (explicitScope)
        {
            fixture.AssertSuccess(2);
            Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
            return;
        }

        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(4, error.Line);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RowInfo.Rows", "RowInfo.Rows")]
    [InlineData("RowInfo . @event", "RowInfo.event")]
    [InlineData("MutableRowInfo.Rows", "MutableRowInfo.Rows")]
    public void Named_items_source_reuses_validated_read_only_path(string path, string stockPath)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind {{path}}, ElementName=Root, Mode=OneWay}">
              <ComboBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{tx:Bind AlternateOnly}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """);

        fixture.AssertSuccess(2);
        Assert.Contains($"PropertyPath(\"{stockPath}\", (object[])null)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Catalog.Rows")]
    [InlineData("DescriptorCatalog.Rows")]
    public void Named_items_source_defers_when_wpf_can_resolve_another_collection(string path)
    {
        var fixture = PrepareTemplate("", "RowOnly");
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(4, error.Line);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);

        var annotated = PrepareTemplate("""x:DataType='local:AlternateItemsRow'""", "AlternateOnly");
        annotated.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", annotated.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains($"PropertyPath(\"{path}\", (object[])null)", annotated.Result.GeneratedSource, StringComparison.Ordinal);

        NativeFixture PrepareTemplate(string declaration, string member) => PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind {{path}}, ElementName=Root}">
              <ComboBox.ItemTemplate>
                <DataTemplate {{declaration}}><TextBlock Text="{tx:Bind {{member}}}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """);
    }

    [Theory]
    [InlineData("Rows", "AlternateOnly", "AlternateItemsRow")]
    [InlineData("Catalog.Rows", "RowOnly", "ItemsRow")]
    public void A_direct_named_element_can_supply_a_proven_item_type(string path, string member, string rowType)
    {
        var fixture = PrepareNamedItems($$"""
            <StackPanel>
              <local:NamedCatalog x:Name="Source" />
              <ComboBox ItemsSource="{tx:Bind {{path}}, ElementName=Source}">
                <ComboBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{tx:Bind {{member}}}" /></DataTemplate>
                </ComboBox.ItemTemplate>
              </ComboBox>
            </StackPanel>
            """, sealedRoot: false);

        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture." + rowType, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Hidden.Rows", "must be a public readable instance property")]
    [InlineData("Ambiguous.Rows", "Ambiguity between")]
    public void A_rejected_named_source_path_does_not_type_the_template(string path, string pathError)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind {{path}}, ElementName=Root}">
              <ComboBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{tx:Bind AlternateOnly}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """);

        fixture.AssertFailure("TX0215");
        var errors = fixture.Result.Diagnostics.Where(item => item.IsError).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.Contains(errors, item => item.Line == 2 && item.Message.Contains(pathError, StringComparison.Ordinal));
        Assert.Contains(errors, item => item.Line == 4 && item.Message.Contains(
            "This scope requires an explicit, resolvable x:DataType", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(", Converter={x:Null}", false)]
    public void Ordinary_item_binding_advice_uses_the_prepared_named_row_type(string options, bool expectsWarning)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind RowInfo . @event, ElementName=Root{{options}}}">
              <ComboBox.ItemTemplate>
                <DataTemplate>
                  <StackPanel>
                    <TextBlock Text="{Binding AlternateOnly}" />
                    <TextBlock Text="{Binding RowOnly}" />
                  </StackPanel>
                </DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """, "local:ItemsHost");
        fixture.AssertSuccess(1);

        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, resourceDictionary: false, fixture.Result, TestContext.Current.CancellationToken);
        if (!expectsWarning)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0210", warning.Diagnostic.Id);
        Assert.Contains("AlternateItemsRow", warning.Diagnostic.Message, StringComparison.Ordinal);
        var span = Assert.IsType<Microsoft.CodeAnalysis.Text.TextSpan>(warning.Span);
        Assert.Equal("RowOnly", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Named_root_items_source_types_direct_data_grid_rows()
    {
        var fixture = PrepareNamedItems("""
            <DataGrid ItemsSource="{tx:Bind Rows, ElementName=Root}">
              <DataGrid.Columns>
                <DataGridTextColumn Binding="{tx:Bind AlternateOnly}" />
              </DataGrid.Columns>
            </DataGrid>
            """);

        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var column = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn"));
        Assert.Equal("AlternateOnly", (string?)column.Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("Self")]
    [InlineData("Mode=Self")]
    public void Self_items_source_types_an_inline_template(string relativeSource)
    {
        var fixture = NativeTestSchema.Prepare($$$"""
            <local:SelfItemsListBox ItemsSource="{wx:Bind Rows, RelativeSource={RelativeSource {{{relativeSource}}}}}">
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </local:SelfItemsListBox>
            """, dataType: null, extraSource: Models);

        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("RelativeSource = global::System.Windows.Data.RelativeSource.Self",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Self_items_source_types_direct_data_grid_rows()
    {
        var fixture = NativeTestSchema.Prepare("""
            <local:CustomGrid ItemsSource="{wx:Bind Rows, RelativeSource={RelativeSource Self}}">
              <DataGrid.Columns>
                <DataGridTextColumn Binding="{wx:Bind RowOnly}" />
              </DataGrid.Columns>
            </local:CustomGrid>
            """, dataType: null, extraSource: Models);

        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var column = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn"));
        Assert.Equal("RowOnly", (string?)column.Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("OpenSelfItemsRoot", false)]
    [InlineData("SealedSelfItemsRoot", true)]
    public void Self_items_source_only_infers_from_a_sealed_class_backed_root(string className, bool inferRow)
    {
        var schema = NativeTestSchema.Prepare("<Border />", extraSource: Models);
        var input = schema.Input with
        {
            Text = $$$"""
                <ListBox xmlns="{{{NativeTestSchema.Presentation}}}" xmlns:x="{{{NativeTestSchema.Xaml}}}"
                         xmlns:wx="urn:typed-xaml" x:Class="NativePrepareFixture.{{{className}}}"
                         ItemsSource="{wx:Bind Rows, RelativeSource={RelativeSource Self}}">
                  <ListBox.ItemTemplate>
                    <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                  </ListBox.ItemTemplate>
                </ListBox>
                """
        };
        var result = new WpfNativeBindingCompiler().Prepare(input, schema.Compilation, schema.Options,
            TestContext.Current.CancellationToken);
        var fixture = schema with { Input = input, Result = result };

        if (inferRow)
        {
            fixture.AssertSuccess(2);
            return;
        }

        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Rows", ", Converter={x:Null}")]
    [InlineData("Rows", ", FallbackValue={x:Null}")]
    [InlineData("Rows", ", NotifyOnTargetUpdated=True, Converter={x:Null}")]
    [InlineData("Rows", ", NotifyOnTargetUpdated=True, FallbackValue={x:Null}")]
    [InlineData("Catalog.Rows", "")]
    public void Self_items_source_requires_an_unmodified_stable_path_to_infer_the_row_type(string path, string options)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <local:SelfItemsListBox ItemsSource="{wx:Bind {{path}}, RelativeSource={RelativeSource Self}{{options}}}">
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </local:SelfItemsListBox>
            """, dataType: null, extraSource: Models);

        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Root", "<Border x:Name='Root' />")]
    [InlineData("Hidden", "")]
    public void Ambiguous_or_deferred_named_items_source_does_not_infer_a_type(string elementName, string extra)
    {
        var fixture = PrepareNamedItems($$"""
            <StackPanel>
              {{extra}}
              <ComboBox ItemsSource="{tx:Bind Rows, ElementName={{elementName}}}">
                <ComboBox.ItemTemplate>
                  <DataTemplate><TextBlock x:Name="Hidden" Text="{tx:Bind AlternateOnly}" /></DataTemplate>
                </ComboBox.ItemTemplate>
              </ComboBox>
            </StackPanel>
            """);

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains(
            "ElementName '" + elementName + "' must identify one unconditional named object", StringComparison.Ordinal));
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains(
            "This scope requires an explicit, resolvable x:DataType", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(", Converter={x:Null}")]
    [InlineData(", FallbackValue={x:Null}")]
    public void Named_items_source_with_runtime_replacement_options_does_not_infer_a_type(string option)
    {
        var fixture = PrepareNamedItems($$"""
            <ComboBox ItemsSource="{tx:Bind Rows, ElementName=Root{{option}}}">
              <ComboBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{tx:Bind AlternateOnly}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </ComboBox>
            """);

        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ignorable_foreign_items_source_does_not_conflict_with_the_stock_source()
    {
        var fixture = Prepare("""
            <ListBox ItemsSource="{Binding Rows}">
              <fake:ListBox.ItemsSource><Binding Path="UntypedRows" /></fake:ListBox.ItemsSource>
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """, IgnorableOwnerDeclaration);

        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var foreign = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("ListBox.ItemsSource", "urn:ignored-owner")));
        Assert.Equal("UntypedRows", (string?)foreign.Element(Wpf + "Binding")?.Attribute("Path"));
    }

    [Fact]
    public void An_ignorable_foreign_item_template_does_not_receive_the_stock_item_type()
    {
        var fixture = Prepare("""
            <ListBox xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <p:ItemsControl.ItemsSource>
                <Binding Path="Rows" />
              </p:ItemsControl.ItemsSource>
              <fake:ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{Binding ForeignOnly}" /></DataTemplate>
              </fake:ListBox.ItemTemplate>
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """, IgnorableOwnerDeclaration);

        fixture.AssertSuccess(1);
        var foreign = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("ListBox.ItemTemplate", "urn:ignored-owner")));
        Assert.Equal("{Binding ForeignOnly}", (string?)Assert.Single(foreign.Descendants(Wpf + "TextBlock")).Attribute("Text"));
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("ItemsSource='{Binding Catalog.Rows}'", "")]
    [InlineData("", "<ListBox.ItemsSource><Binding Path='Catalog.Rows' /></ListBox.ItemsSource>")]
    public void Stock_items_source_does_not_infer_through_a_polymorphic_receiver(string attribute, string property)
    {
        var untyped = PrepareTemplate("", "{wx:Bind RowOnly}");
        untyped.AssertFailure("TX0215");
        var error = Assert.Single(untyped.Result.Diagnostics, item => item.IsError);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);

        var typed = PrepareTemplate("x:DataType='local:AlternateItemsRow'", "{wx:Bind AlternateOnly}");
        typed.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", typed.Result.GeneratedSource, StringComparison.Ordinal);

        var ordinary = PrepareTemplate("", "{Binding Missing}");
        ordinary.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(ordinary.ParseOriginal(), ordinary.Compilation,
            TestContext.Current.CancellationToken));

        NativeFixture PrepareTemplate(string rowType, string binding) => Prepare($$"""
            <ListBox {{attribute}}>
              {{property}}
              <ListBox.ItemTemplate>
                <DataTemplate {{rowType}}><TextBlock Text="{{binding}}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """);
    }

    [Fact]
    public void Stock_items_source_requires_a_proven_public_member_on_the_declared_data_context()
    {
        var markup = """
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """;
        var polymorphic = NativeTestSchema.Prepare(markup, dataType: "local:BaseCatalog", extraSource: Models);
        polymorphic.AssertFailure("TX0215");
        var error = Assert.Single(polymorphic.Result.Diagnostics, item => item.IsError);
        Assert.Contains("This scope requires an explicit, resolvable x:DataType", error.Message, StringComparison.Ordinal);

        var exact = NativeTestSchema.Prepare(markup.Replace("RowOnly", "AlternateOnly", StringComparison.Ordinal),
            dataType: "local:DerivedCatalog", extraSource: Models);
        exact.AssertSuccess(1);
        Prepare(markup.Replace("Binding Rows", "Binding PrivateCatalog.Rows", StringComparison.Ordinal)).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("NotifyOnTargetUpdated", "True")]
    [InlineData("NotifyOnSourceUpdated", "False")]
    public void A_plain_Binding_object_on_ItemsSource_supplies_an_inline_template(string option, string value)
    {
        var notification = option.Length == 0 ? "" : option + "='" + value + "'";
        var fixture = Prepare($$"""
            <ItemsControl>
              <ItemsControl.ItemsSource>
                <Binding Path="Rows" Mode="OneTime" {{notification}} />
              </ItemsControl.ItemsSource>
              <ItemsControl.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        fixture.AssertSuccess(1);
        var binding = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Binding"));
        Assert.Equal("Rows", (string?)binding.Attribute("Path"));
        if (option.Length != 0)
            Assert.Equal(value, (string?)binding.Attribute(option));
    }

    [Theory]
    [InlineData(" {Binding Rows}")]
    [InlineData("{Binding MixedRows}")]
    [InlineData("{Binding UntypedRows}")]
    [InlineData("{Binding ObjectRows}")]
    [InlineData("{Binding StringValue}")]
    [InlineData("{Binding Rows, Source={StaticResource Other}}")]
    [InlineData("{Binding Rows, ElementName=Other}")]
    [InlineData("{Binding Rows, Converter={StaticResource Other}}")]
    [InlineData("{Binding Rows, FallbackValue={StaticResource Other}}")]
    [InlineData("{Binding Rows, Mode=OneWayToSource, NotifyOnTargetUpdated=True}")]
    [InlineData("{Binding Rows, NotifyOnTargetUpdated=Maybe}")]
    [InlineData("{Binding Rows, NotifyOnTargetUpdated=True, NotifyOnTargetUpdated=False}")]
    [InlineData("{Binding Rows[0]}")]
    [InlineData("{Binding Groups[0].Rows}")]
    public void Unsupported_or_nondeterministic_sources_do_not_infer_a_row_type(string items)
    {
        var fixture = PrepareGrid(items, """<DataGridTextColumn Binding="{Binding RowOnly}" />""");
        fixture.AssertSuccess(0);
        var grid = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid"));
        Assert.Equal(items, (string?)grid.Attribute("ItemsSource"));
        PrepareGrid(items, """<DataGridTextColumn Binding="{wx:Bind RowOnly}" />""").AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("DataType='ordinary-key'")]
    [InlineData("x:DataType=''")]
    public void Explicit_untyped_template_markup_does_not_fall_back_to_the_collection(string declaration)
    {
        Prepare($$"""
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate>
                <DataTemplate {{declaration}}><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """).AssertFailure("TX0215");
    }

    [Fact]
    public void Item_context_does_not_follow_a_template_resource_reference()
    {
        Prepare("""
            <StackPanel>
              <StackPanel.Resources>
                <DataTemplate x:Key="Shared"><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </StackPanel.Resources>
              <ListBox ItemsSource="{Binding Rows}" ItemTemplate="{StaticResource Shared}" />
            </StackPanel>
            """).AssertFailure("TX0215");
    }

    [Fact]
    public void Native_path_validation_checks_inferred_rows_and_templates()
    {
        var fixture = Prepare("""
            <StackPanel>
              <DataGrid ItemsSource="{Binding Rows}">
                <DataGrid.Columns>
                  <DataGridTextColumn Binding="{Binding UnknownColumnPath}" />
                </DataGrid.Columns>
              </DataGrid>
              <ListBox ItemsSource="{Binding Rows}">
                <ListBox.ItemTemplate>
                  <DataTemplate><TextBlock Text="{Binding UnknownTemplatePath}" /></DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        var document = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, issue =>
        {
            Assert.Equal("TX0210", issue.Id);
            Assert.Contains("ItemsRow", issue.Message, StringComparison.Ordinal);
        });
        Assert.Contains(diagnostics, issue => issue.Message.Contains("UnknownColumnPath", StringComparison.Ordinal));
        Assert.Contains(diagnostics, issue => issue.Message.Contains("UnknownTemplatePath", StringComparison.Ordinal));
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(document, fixture.Compilation, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{Binding Rows}", 1)]
    [InlineData("{wx:Bind Rows}", 2)]
    [InlineData("{wx:Bind Groups[0].Rows}", 2)]
    public void Classless_typed_template_infers_the_inline_item_template(string items, int bindings)
    {
        var fixture = PrepareDictionary($$"""
            <ListBox ItemsSource="{{items}}">
                <ListBox.ItemTemplate>
                    <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>
            """);

        fixture.AssertSuccess(bindings);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData(false, "", true)]
    [InlineData(true, "", true)]
    [InlineData(false, ", FallbackValue={x:Null}", false)]
    public void Indexed_item_source_advice_uses_the_prepared_binding_type(bool dictionary, string options, bool expectsWarning)
    {
        var markup = $$"""
            <ListBox ItemsSource="{wx:Bind Groups[0].Rows{{options}}}">
              <ListBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{Binding AbsentLabel}" /></DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """;
        var fixture = dictionary ? PrepareDictionary(markup) : Prepare(markup);
        fixture.AssertSuccess(1);
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, dictionary, fixture.Result, TestContext.Current.CancellationToken);
        if (!expectsWarning)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0210", warning.Diagnostic.Id);
        Assert.Contains("ItemsRow", warning.Diagnostic.Message, StringComparison.Ordinal);
        var span = Assert.IsType<Microsoft.CodeAnalysis.Text.TextSpan>(warning.Span);
        Assert.Equal("AbsentLabel", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Classless_native_path_validation_checks_an_inferred_item_template()
    {
        var fixture = PrepareDictionary("""
            <ListBox ItemsSource="{Binding Rows}">
                <ListBox.ItemTemplate>
                    <DataTemplate><TextBlock Text="{Binding UnknownTemplatePath}" /></DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>
            """);

        fixture.AssertSuccess(0);
        var issue = Assert.Single(WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(
            fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal("TX0210", issue.Id);
        Assert.Contains("UnknownTemplatePath", issue.Message, StringComparison.Ordinal);
        Assert.Contains("ItemsRow", issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "{Binding Rows}", "TX0218")]
    [InlineData("x:DataType='local:ItemsHost'", "{Binding Source={x:Null}, Path=Rows}", "TX0215")]
    public void Classless_item_template_requires_an_items_source_with_a_proven_type(string scope, string items, string diagnostic)
    {
        PrepareDictionary($$"""
            <ListBox ItemsSource="{{items}}">
                <ListBox.ItemTemplate>
                    <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>
            """, scope).AssertFailure(diagnostic);
    }

    [Theory]
    [InlineData("DataGridTextColumn", "Binding", "RowOnly", false)]
    [InlineData("DataGridTextColumn", "Binding", "EditableName", true)]
    [InlineData("DataGridCheckBoxColumn", "Binding", "Approved", true)]
    [InlineData("DataGridHyperlinkColumn", "Binding", "EditableName", true)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding", "EditableName", true)]
    public void Classless_data_grid_infers_primary_stock_column_bindings(
        string column, string binding, string member, bool editable)
    {
        var mode = editable ? "" : ", Mode=OneWay";
        var fixture = PrepareDictionary(DictionaryGrid("{Binding Rows}", $$"""
            <{{column}} {{binding}}="{wx:Bind {{member}}{{mode}}}" />
            """));

        fixture.AssertSuccess(1);
        var prepared = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + column));
        Assert.Equal(member, (string?)prepared.Attribute("SortMemberPath"));
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("BindingMode." + (editable ? "Default" : "OneWay"), fixture.Result.GeneratedSource, StringComparison.Ordinal);
        if (editable)
            Assert.Contains("(__source, __value) => __source.@" + member + " = __value",
                fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Classless_stock_column_path_validation_uses_the_inferred_row_type()
    {
        var fixture = PrepareDictionary(DictionaryGrid("{Binding Rows}",
            """<DataGridTextColumn Binding="{Binding UnknownColumnPath}" />"""));
        fixture.AssertSuccess(0);
        var issue = Assert.Single(WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(
            fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal("TX0210", issue.Id);
        Assert.Contains("UnknownColumnPath", issue.Message, StringComparison.Ordinal);
        Assert.Contains("ItemsRow", issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGrid", "DataGridTextColumn", "Binding", "{Binding Source={x:Null}, Path=Rows}", "x:DataType='local:ItemsHost'")]
    [InlineData("DataGrid", "DataGridTextColumn", "Binding", "{Binding Rows}", "")]
    [InlineData("local:CustomGrid", "DataGridTextColumn", "Binding", "{Binding Rows}", "x:DataType='local:ItemsHost'")]
    [InlineData("DataGrid", "local:CustomTextColumn", "Binding", "{Binding Rows}", "x:DataType='local:ItemsHost'")]
    [InlineData("DataGrid", "DataGridTextColumn", "ClipboardContentBinding", "{Binding Rows}", "x:DataType='local:ItemsHost'")]
    public void Classless_columns_require_a_proven_canonical_primary_binding(
        string grid, string column, string binding, string items, string scope)
    {
        PrepareDictionary(DictionaryGrid(items, $$"""<{{column}} {{binding}}="{wx:Bind RowOnly}" />""", grid: grid),
            scope).AssertFailure("TX0218");
    }

    [Fact]
    public void Classless_data_grid_still_rejects_an_explicit_row_type()
    {
        PrepareDictionary(DictionaryGrid("{Binding Rows}", """<DataGridTextColumn Binding="{wx:Bind RowOnly}" />""",
            """wx:RowType='local:ItemsRow'""")).AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("Rows")]
    [InlineData("RowOnly, RelativeSource=Self")]
    public void Classless_inferred_column_checks_the_row_and_rejects_runtime_source_options(string path)
    {
        PrepareDictionary(DictionaryGrid("{Binding Rows}", $$"""<DataGridTextColumn Binding="{wx:Bind {{path}}}" />"""))
            .AssertFailure("TX0215");
    }

    [Theory]
    [InlineData(false, "", "RowOnly", "ItemsRow")]
    [InlineData(true, "", "RowOnly", "ItemsRow")]
    [InlineData(false, "DataType='{x:Type local:AlternateItemsRow}'", "AlternateOnly", "AlternateItemsRow")]
    public void Inline_row_details_use_the_grid_row_unless_the_template_declares_a_type(
        bool classless, string declaration, string member, string expected)
    {
        var markup = $$"""
            <DataGrid ItemsSource="{Binding Rows}">
              <DataGrid.RowDetailsTemplate>
                <DataTemplate {{declaration}}>
                  <StackPanel>
                    <TextBlock Text="{wx:Bind {{member}}}" />
                    <TextBlock Text="{Binding MissingDetailsMember}" />
                  </StackPanel>
                </DataTemplate>
              </DataGrid.RowDetailsTemplate>
            </DataGrid>
            """;
        var fixture = classless ? PrepareDictionary(markup) : Prepare(markup);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture." + expected, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;
        var issues = classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(), fixture.Compilation, token)
            : WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation, token);
        var issue = Assert.Single(issues);
        Assert.Equal("TX0210", issue.Id);
        Assert.Contains("MissingDetailsMember", issue.Message, StringComparison.Ordinal);
        Assert.Contains(expected, issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGrid", "{Binding Rows, Source={x:Null}}")]
    [InlineData("local:CustomGrid", "{Binding Rows}")]
    [InlineData("DataGrid", "{Binding ContainerRows}")]
    [InlineData("DataGrid", "{Binding ElementRows}")]
    [InlineData("DataGrid", "{Binding InterfaceRows}")]
    public void Inline_row_details_require_a_stock_grid_and_proven_row(string grid, string items)
    {
        Prepare($$"""
            <{{grid}} ItemsSource="{{items}}">
              <DataGrid.RowDetailsTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </DataGrid.RowDetailsTemplate>
            </{{grid}}>
            """).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("wx:RowType='local:AlternateItemsRow'", true)]
    public void Class_backed_grid_root_can_replace_the_details_item(string declaration, bool hasContract)
    {
        var schema = NativeTestSchema.Prepare("<Border />", extraSource: Models + """
            namespace NativePrepareFixture
            {
                public partial class DetailsGrid : System.Windows.Controls.DataGrid
                {
                    protected override void PrepareContainerForItemOverride(System.Windows.DependencyObject element, object item)
                    {
                        base.PrepareContainerForItemOverride(element, item);
                        ((System.Windows.Controls.DataGridRow)element).Item = new AlternateItemsRow();
                    }
                }
            }
            """);
        var input = schema.Input with
        {
            Text = $$"""
                <DataGrid xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                          xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml"
                          x:Class="NativePrepareFixture.DetailsGrid" x:DataType="local:ItemsHost"
                          ItemsSource="{Binding Rows}" {{declaration}}>
                  <DataGrid.RowDetailsTemplate>
                    <DataTemplate><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate>
                  </DataGrid.RowDetailsTemplate>
                </DataGrid>
                """
        };
        var result = new WpfNativeBindingCompiler().Prepare(input, schema.Compilation, schema.Options,
            TestContext.Current.CancellationToken);
        var fixture = schema with { Input = input, Result = result };
        if (hasContract) fixture.AssertSuccess(1);
        else Assert.Contains(fixture.Result.Diagnostics, issue =>
            issue.Id == "TX0215" && issue.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_grid_row_contract_can_describe_the_item_held_by_a_row_container()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Binding ContainerRows}" wx:RowType="local:ItemsRow">
              <DataGrid.RowDetailsTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </DataGrid.RowDetailsTemplate>
            </DataGrid>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "{Binding Rows}", 2)]
    [InlineData(true, "{Binding Rows}", 2)]
    [InlineData(false, "{wx:Bind Rows}", 3)]
    [InlineData(true, "{wx:Bind Rows}", 3)]
    public void Inline_data_grid_cell_templates_infer_display_and_editor_scope(bool classless, string items, int bindings)
    {
        var markup = DictionaryGrid(items, """
            <DataGridTemplateColumn>
              <DataGridTemplateColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </DataGridTemplateColumn.CellTemplate>
              <DataGridTemplateColumn.CellEditingTemplate>
                <DataTemplate><TextBox Text="{wx:Bind EditableName, UpdateSourceTrigger=PropertyChanged}" /></DataTemplate>
              </DataGridTemplateColumn.CellEditingTemplate>
            </DataGridTemplateColumn>
            """);

        var fixture = classless ? PrepareDictionary(markup) : Prepare(markup);
        fixture.AssertSuccess(bindings);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@EditableName = __value",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "x:DataType='local:AlternateItemsRow'")]
    [InlineData(false, "DataType='{x:Type local:AlternateItemsRow}'")]
    [InlineData(true, "x:DataType='local:AlternateItemsRow'")]
    [InlineData(true, "DataType='{x:Type local:AlternateItemsRow}'")]
    public void An_explicit_cell_template_type_wins_over_the_inferred_row(bool classless, string declaration)
    {
        var markup = DictionaryGrid("{Binding Rows}", $$"""
            <DataGridTemplateColumn>
              <DataGridTemplateColumn.CellTemplate>
                <DataTemplate {{declaration}}><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate>
              </DataGridTemplateColumn.CellTemplate>
            </DataGridTemplateColumn>
            """);

        var fixture = classless ? PrepareDictionary(markup) : Prepare(markup);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_grid_row_type_supplies_inline_cell_templates()
    {
        var fixture = Prepare(DictionaryGrid("{Binding UntypedRows}", """
            <DataGridTemplateColumn>
              <DataGridTemplateColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind AlternateOnly}" /></DataTemplate>
              </DataGridTemplateColumn.CellTemplate>
            </DataGridTemplateColumn>
            """, """wx:RowType='local:AlternateItemsRow'"""));

        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.AlternateItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_path_validation_checks_inline_cell_template_bindings(bool classless)
    {
        var markup = DictionaryGrid("{Binding Rows}", """
            <DataGridTemplateColumn>
              <DataGridTemplateColumn.CellTemplate>
                <DataTemplate><TextBlock Text="{Binding UnknownDisplayPath}" /></DataTemplate>
              </DataGridTemplateColumn.CellTemplate>
              <DataGridTemplateColumn.CellEditingTemplate>
                <DataTemplate><TextBox Text="{Binding UnknownEditPath}" /></DataTemplate>
              </DataGridTemplateColumn.CellEditingTemplate>
            </DataGridTemplateColumn>
            """);
        var fixture = classless ? PrepareDictionary(markup) : Prepare(markup);
        fixture.AssertSuccess(0);

        var document = fixture.ParseOriginal();
        var token = TestContext.Current.CancellationToken;
        var diagnostics = classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(document, fixture.Compilation, token)
            : WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, token);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, issue =>
        {
            Assert.Equal("TX0210", issue.Id);
            Assert.Contains("ItemsRow", issue.Message, StringComparison.Ordinal);
        });
        Assert.Contains(diagnostics, issue => issue.Message.Contains("UnknownDisplayPath", StringComparison.Ordinal));
        Assert.Contains(diagnostics, issue => issue.Message.Contains("UnknownEditPath", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("local:CustomTemplateColumn", "", "{Binding Rows}")]
    [InlineData("DataGridTemplateColumn", "x:Key='Shared'", "{Binding Rows}")]
    [InlineData("DataGridTemplateColumn", "", "{Binding Source={x:Null}, Path=Rows}")]
    public void Cell_template_inference_requires_an_owned_stock_column_and_a_proven_row(
        string column, string templateAttributes, string items)
    {
        Prepare(DictionaryGrid(items, $$"""
            <{{column}}>
              <DataGridTemplateColumn.CellTemplate>
                <DataTemplate {{templateAttributes}}><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </DataGridTemplateColumn.CellTemplate>
            </{{column}}>
            """)).AssertFailure("TX0215");
    }

    [Fact]
    public void Cell_template_inference_does_not_follow_a_resource_reference()
    {
        Prepare("""
            <DataGrid ItemsSource="{Binding Rows}">
              <DataGrid.Resources>
                <DataTemplate x:Key="Shared"><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate>
              </DataGrid.Resources>
              <DataGrid.Columns>
                <DataGridTemplateColumn CellTemplate="{StaticResource Shared}" />
              </DataGrid.Columns>
            </DataGrid>
            """).AssertFailure("TX0215");
    }

    private static string DictionaryGrid(string items, string columns, string attributes = "", string grid = "DataGrid") => $$"""
        <{{grid}} ItemsSource="{{items}}" AutoGenerateColumns="False" {{attributes}}>
            <DataGrid.Columns>{{columns}}</DataGrid.Columns>
        </{{grid}}>
        """;

    private static NativeFixture PrepareDictionary(string body, string scope = "x:DataType='local:ItemsHost'")
    {
        var schema = NativeTestSchema.Prepare("<TextBlock />", extraSource: Models);
        const string target = "Resources/Items.xaml";
        var input = new XamlFileInput("E:/TestSpace/typed-xaml-wpf/classless/" + target, target, "Page", $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml">
                <DataTemplate x:Key="T" {{scope}}>{{body}}</DataTemplate>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }

    private static NativeFixture PrepareGrid(string items, string columns) =>
        Prepare("<DataGrid ItemsSource=\"" + items + "\"><DataGrid.Columns>" + columns + "</DataGrid.Columns></DataGrid>");

    [Theory]
    [InlineData("{Binding Table}")]
    [InlineData("{wx:Bind Table}")]
    public void Stock_row_view_members_do_not_raise_advice_for_a_typed_data_table(string source)
    {
        var fixture = PrepareTableTemplate(source, "{Binding RowVersion}");
        fixture.AssertSuccess(source.Contains("wx:Bind", StringComparison.Ordinal) ? 1 : 0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, false, fixture.Result, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Table", "providers or collections")]
    [InlineData("OpenTable", "explicit, resolvable x:DataType")]
    [InlineData("Redirected", "explicit, resolvable x:DataType")]
    [InlineData("Factory", "explicit, resolvable x:DataType")]
    [InlineData("Custom", "explicit, resolvable x:DataType")]
    public void Compiled_template_never_uses_the_generic_enumerator_of_a_list_source(string source, string reason)
    {
        var fixture = PrepareTableTemplate("{Binding " + source + "}", "{wx:Bind RowOnly}");
        Assert.Contains(fixture.Result.Diagnostics, issue => issue.IsError && issue.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{Binding FactoryRows}", 1)]
    [InlineData("{wx:Bind FactoryRows}", 2)]
    [InlineData("{Binding DirectViewRows}", 1)]
    [InlineData("{wx:Bind DirectViewRows}", 2)]
    public void A_WPF_view_can_expose_different_rows_than_its_generic_enumerator(string source, int explicitBindingCount)
    {
        var markup = $$"""
            <ListBox ItemsSource="{{source}}">
              <ListBox.ItemTemplate><DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """;
        var unknown = Prepare(markup);
        unknown.AssertFailure("TX0215");
        Assert.Contains(unknown.Result.Diagnostics, issue => issue.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));

        var annotated = markup.Replace("<DataTemplate>", "<DataTemplate x:DataType='local:AlternateItemsRow'>", StringComparison.Ordinal)
            .Replace("Bind RowOnly", "Bind AlternateOnly", StringComparison.Ordinal);
        Prepare(annotated).AssertSuccess(explicitBindingCount);
    }

    [Fact]
    public void List_source_with_an_explicit_template_contract_keeps_its_checked_binding()
    {
        var fixture = PrepareTableTemplate("{Binding Custom}", "{wx:Bind RowOnly}", "x:DataType='local:TypedLoan'");
        fixture.AssertSuccess(1);
    }

    [Fact]
    public void User_interface_named_like_IListSource_does_not_hide_ordinary_generic_rows()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate><DataTemplate><TextBlock Text="{wx:Bind RowOnly}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """, dataType: "local:LookalikeHost", extraSource: Models + """

            namespace System.ComponentModel { public interface IListSource { } }
            namespace NativePrepareFixture
            {
                public sealed class LookalikeHost { public LookalikeRows Rows => new(); }
                public sealed class LookalikeRows : List<ItemsRow>, System.ComponentModel.IListSource { }
            }
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ItemsRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{Binding Rows}")]
    [InlineData("{wx:Bind Rows}")]
    [InlineData("{wx:Bind Groups[0]}")]
    public void A_framework_collection_with_a_different_WPF_indexer_requires_a_row_contract(string items)
    {
        var markup = $$"""
            <ListBox ItemsSource="{{items}}"><ListBox.ItemTemplate><DataTemplate>
              <TextBlock Text="{wx:Bind RowOnly}" />
            </DataTemplate></ListBox.ItemTemplate></ListBox>
            """;
        NativeTestSchema.Prepare(markup, dataType: "local:NamedSplitHost", extraSource: Models).AssertFailure("TX0215");
        var explicitTemplate = markup.Replace("<DataTemplate>", "<DataTemplate x:DataType='local:AlternateItemsRow'>")
            .Replace("RowOnly", "AlternateOnly");
        NativeTestSchema.Prepare(explicitTemplate, dataType: "local:NamedSplitHost", extraSource: Models)
            .AssertSuccess(items.StartsWith("{wx:", StringComparison.Ordinal) ? 2 : 1);
    }

    private static NativeFixture PrepareTableTemplate(string itemsSource, string text, string declaration = "") =>
        NativeTestSchema.Prepare($$"""
            <ListBox ItemsSource="{{itemsSource}}">
              <ListBox.ItemTemplate><DataTemplate {{declaration}}><TextBlock Text="{{text}}" /></DataTemplate></ListBox.ItemTemplate>
            </ListBox>
            """, dataType: "local:Tables", extraSource: """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Data;
            namespace NativePrepareFixture
            {
                public sealed class Tables : INotifyPropertyChanged
                {
                    public LoanTable Table => null!;
                    public OpenLoans OpenTable => null!;
                    public RedirectedLoans Redirected => null!;
                    public FactoryLoans Factory => null!;
                    public CustomLoans Custom => null!;
                    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }
                public sealed class TypedLoan : DataRow, INotifyPropertyChanged
                {
                    public TypedLoan(DataRowBuilder builder) : base(builder) { }
                    public string RowOnly => "typed loan";
                    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }
                public class OpenLoans : TypedTableBase<TypedLoan> { }
                public sealed class LoanTable : OpenLoans { }
                public sealed class RedirectedLoans : OpenLoans, IListSource
                {
                    IList IListSource.GetList() => new ArrayList();
                }
                public sealed class FactoryLoans : OpenLoans, System.ComponentModel.ICollectionViewFactory
                {
                    public ICollectionView CreateView() => throw new NotSupportedException();
                }
                public sealed class CustomLoans : List<TypedLoan>, IListSource
                {
                    public bool ContainsListCollection => false;
                    public IList GetList() => new ArrayList();
                }
            }
            """);

    private static NativeFixture Prepare(string markup, string declarations = "") =>
        NativeTestSchema.Prepare(markup, dataType: "local:ItemsHost", declarations: declarations, extraSource: Models);

    private static NativeFixture PrepareNamedItems(string markup, string? dataType = null, bool sealedRoot = true) =>
        NativeTestSchema.Prepare(markup, dataType, """xmlns:tx="urn:typed-xaml" x:Name="Root" """,
            extraSource: sealedRoot ? Models + "\nnamespace NativePrepareFixture { public sealed partial class View { } }" : Models);

    private const string IgnorableOwnerDeclaration = """
        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
        xmlns:fake="urn:ignored-owner" mc:Ignorable="fake"
        """;

    private const string Models = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Collections.ObjectModel;
        using System.ComponentModel;

        namespace NativePrepareFixture
        {
            public partial class View
            {
                public IEnumerable<AlternateItemsRow> Rows { get; } = [];
                public NamedRowInfo RowInfo => default;
                public MutableNamedRowInfo MutableRowInfo => default;
                public HidingRows Hidden { get; } = new();
                public IAmbiguousRows Ambiguous => throw new NotImplementedException();
                public BaseCatalog Catalog { get; } = new DerivedCatalog();
                public DescriptorCatalog DescriptorCatalog { get; } = new();
            }

            public class OpenRowPicker : System.Windows.DependencyObject
            {
                public static readonly System.Windows.DependencyProperty RowsProperty =
                    System.Windows.DependencyProperty.Register(nameof(Rows), typeof(ObservableCollection<ItemsRow>), typeof(OpenRowPicker));
                public ObservableCollection<ItemsRow> Rows => (ObservableCollection<ItemsRow>)GetValue(RowsProperty);
            }

            public sealed class FinalRowPicker : OpenRowPicker
            {
                public static readonly System.Windows.DependencyProperty NextProperty =
                    System.Windows.DependencyProperty.Register(nameof(Next), typeof(FinalRowPicker), typeof(FinalRowPicker));
                public FinalRowPicker Next => (FinalRowPicker)GetValue(NextProperty);
            }

            public class NamedCatalog : System.Windows.FrameworkElement
            {
                public IEnumerable<AlternateItemsRow> Rows { get; } = [];
                public ItemsHost Catalog { get; } = new();
            }

            public class BaseCatalog : INotifyPropertyChanged
            {
                public IEnumerable<ItemsRow> Rows { get; } = [];
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }

            public sealed class DerivedCatalog : BaseCatalog
            {
                public new IEnumerable<AlternateItemsRow> Rows { get; } = [];
            }

            public sealed class PrivateHidingCatalog : BaseCatalog
            {
                private new IEnumerable<AlternateItemsRow> Rows { get; } = [];
            }

            public sealed class DescriptorCatalog
            {
                public IEnumerable<ItemsRow> Rows { get; } = [];
            }

            public readonly struct NamedRowInfo
            {
                public IEnumerable<AlternateItemsRow> Rows => [];
                public IEnumerable<AlternateItemsRow> @event => [];
            }

            public struct MutableNamedRowInfo
            {
                public int Revision { get; set; }
                public IEnumerable<AlternateItemsRow> Rows => [];
            }

            public class BaseRows
            {
                public IEnumerable<AlternateItemsRow> Rows { get; } = [];
            }

            public sealed class HidingRows : BaseRows
            {
                public new readonly IEnumerable<AlternateItemsRow> Rows = [];
            }

            public interface IAlternateRows
            {
                IEnumerable<AlternateItemsRow> Rows { get; }
            }

            public interface IOrdinaryRows
            {
                IEnumerable<ItemsRow> Rows { get; }
            }

            public interface IAmbiguousRows : IAlternateRows, IOrdinaryRows { }

            public sealed class ItemsHost : INotifyPropertyChanged
            {
                public ObservableCollection<ItemsRow> Rows { get; } = new();
                public System.Windows.Controls.DataGridRow[] ContainerRows => [];
                public System.Windows.FrameworkElement[] ElementRows => [];
                public IOrdinaryRows[] InterfaceRows => [];
                public FactoryRows FactoryRows { get; } = new();
                public DirectViewRows DirectViewRows { get; } = new();
                public ObservableCollection<ItemsHost> Groups { get; } = new();
                public ObservableCollection<IEnumerable<ItemsRow>> Batches { get; } = new();
                public Dictionary<string, ItemsHost> Categories { get; } = new();
                public ItemsRow[] ArrayRows => [];
                public ItemHolder Child { get; } = new();
                public ItemsValueCatalog ValueCatalog => default;
                public BaseCatalog Catalog { get; } = new DerivedCatalog();
                public PrivateHidingCatalog PrivateCatalog { get; } = new();
                public IEnumerable UntypedRows => Rows;
                public IEnumerable<object> ObjectRows => Rows;
                public MixedItems MixedRows { get; } = new();
                public string StringValue => "";
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }

            public struct ItemsValueCatalog
            {
                public IEnumerable<ItemsRow> Rows => [];
            }

            public sealed class ItemHolder
            {
                public IEnumerable<ItemsRow> Rows => [];
            }

            public class OpenItemGroup : ObservableCollection<ItemsRow> { }
            public sealed class ItemGroup : OpenItemGroup { }
            public sealed class SplitItems : IEnumerable<ItemsRow>
            {
                public IEnumerator<ItemsRow> GetEnumerator() { yield return new ItemsRow(); }
                IEnumerator IEnumerable.GetEnumerator() { yield return "alternate"; }
            }
            public sealed class SplitIndexer : ObservableCollection<ItemsRow>, IList
            {
                object? IList.this[int index] { get => new AlternateItemsRow(); set => throw new NotSupportedException(); }
            }
            public sealed class SplitCopy : ObservableCollection<ItemsRow>, ICollection
            {
                void ICollection.CopyTo(Array target, int index) => target.SetValue("alternate", index);
            }
            public sealed class SplitEnumerator : ObservableCollection<ItemsRow>, IEnumerable
            {
                IEnumerator IEnumerable.GetEnumerator() { yield return "alternate"; }
            }
            public sealed class NamedSplitHost : INotifyPropertyChanged
            {
                public SplitIndexer Rows { get; } = new();
                public SplitIndexer[] Groups { get; } = [];
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            public sealed class ProviderItemGroup : System.Windows.Data.DataSourceProvider, IEnumerable<ItemsRow>
            {
                public IEnumerator<ItemsRow> GetEnumerator() => throw new NotSupportedException();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public interface IHeaderRow : INotifyPropertyChanged { string Label { get; } }

            public sealed class ContainerStyleSelector : System.Windows.Controls.StyleSelector { }

            public sealed class ItemsRow : IHeaderRow
            {
                public string Label => RowOnly;
                public ItemsRow[] Peers => [];
                public AlternateItemsRow[] Children => [];
                public AlternateItemsRow Detail { get; } = new();
                public string RowOnly => "row";
                public string EditableName { get; set; } = "";
                public bool Approved { get; set; }
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }

            public sealed class AlternateItemsRow : IHeaderRow
            {
                public string Label => AlternateOnly;
                public string AlternateOnly => "alternate";
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }

            public class SelfItemsListBox : System.Windows.Controls.ListBox
            {
                public ObservableCollection<ItemsRow> Rows { get; } = new();
                public BaseCatalog Catalog { get; } = new DerivedCatalog();
            }

            public partial class OpenSelfItemsRoot : SelfItemsListBox { }
            public sealed partial class SealedSelfItemsRoot : SelfItemsListBox { }

            public sealed class CustomGrid : System.Windows.Controls.DataGrid
            {
                public ObservableCollection<ItemsRow> Rows { get; } = new();
            }
            public sealed class CustomTextColumn : System.Windows.Controls.DataGridTextColumn { }
            public sealed class CustomTemplateColumn : System.Windows.Controls.DataGridTemplateColumn { }

            public sealed class FactoryRows : ObservableCollection<ItemsRow>, ICollectionViewFactory
            {
                public ICollectionView CreateView() =>
                    new System.Windows.Data.ListCollectionView(new[] { new AlternateItemsRow() });
            }

            public sealed class DirectViewRows : System.Windows.Data.ListCollectionView, IEnumerable<ItemsRow>
            {
                public DirectViewRows() : base(new[] { new AlternateItemsRow() }) { }
                IEnumerator<ItemsRow> IEnumerable<ItemsRow>.GetEnumerator() =>
                    ((IEnumerable<ItemsRow>)new[] { new ItemsRow() }).GetEnumerator();
            }

            public sealed class MixedItems : IEnumerable<ItemsRow>, IEnumerable<AlternateItemsRow>
            {
                IEnumerator<ItemsRow> IEnumerable<ItemsRow>.GetEnumerator() => throw new NotSupportedException();
                IEnumerator<AlternateItemsRow> IEnumerable<AlternateItemsRow>.GetEnumerator() => throw new NotSupportedException();
                IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
            }
        }
        """;
}
