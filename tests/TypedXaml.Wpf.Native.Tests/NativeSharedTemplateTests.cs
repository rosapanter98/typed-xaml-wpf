using System;
using System.Linq;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSharedTemplateTests
{
    private const string Model = """
        namespace NativePrepareFixture;
        public class Equipment { public string Label => "Camera"; }
        public sealed class Camera : Equipment { public Location Location => new(); }
        public sealed class Location { public string Label => "Depot"; }
        public sealed class Inventory : System.ComponentModel.INotifyPropertyChanged
        {
            public Camera[] Rows => throw new System.NotImplementedException();
            public Camera Selected => throw new System.NotImplementedException();
            public object Unknown => throw new System.NotImplementedException();
            public Equipment Base => throw new System.NotImplementedException();
            public int? Count => 5;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
        }
        """;

    private static NativeFixture Prepare(string control, string expected = "local:Location", bool shorthand = false) =>
        NativeTestSchema.Prepare($$"""
            <UserControl.Resources>
                <DataTemplate x:Key="Row" DataType="{x:Type {{expected}}}">
                    <TextBlock Text="{Binding}" />
                </DataTemplate>
            </UserControl.Resources>
            {{control}}
            """, dataType: "local:Inventory", extraSource: Model, implicitExtensions: shorthand);

    [Fact]
    public void Grid_view_template_consumes_the_list_item()
    {
        const string list = "<ListView ItemsSource='{wx:Bind Rows}'><ListView.View><GridView><GridViewColumn CellTemplate='{StaticResource Row}' /></GridView></ListView.View></ListView>";
        Prepare(list).AssertFailure("TX0234");
        Prepare(list, "local:Equipment").AssertSuccess(1);
    }

    [Theory]
    [InlineData("CellTemplate")]
    [InlineData("CellEditingTemplate")]
    public void Grid_template_consumes_the_row_type(string member)
    {
        var grid = $"<DataGrid ItemsSource='{{wx:Bind Rows}}'><DataGrid.Columns><DataGridTemplateColumn {member}='{{StaticResource Row}}' /></DataGrid.Columns></DataGrid>";
        var invalid = Prepare(grid);
        invalid.AssertFailure("TX0234");
        Assert.Contains(member + " 'Row'", Assert.Single(invalid.Result.Diagnostics, d => d.Id == "TX0234").Message);
        Prepare(grid, "local:Equipment").AssertSuccess(1);
        Prepare(grid.Replace("StaticResource", "DynamicResource")).AssertSuccess(1);
    }

    [Theory]
    [InlineData("<GroupBox HeaderTemplate='{StaticResource Row}' Header='{wx:Bind Selected}' />", "HeaderTemplate")]
    [InlineData("<ListBox ItemTemplate='{StaticResource Row}' ItemsSource='{wx:Bind Rows}' />", "ItemTemplate")]
    [InlineData("<ListBox ItemsSource='{Bind Rows}' ItemTemplate='{wx:Resource Row}' />", "ItemTemplate")]
    [InlineData("<ContentControl Content='{wx:Bind Selected}' ContentTemplate='{StaticResource ResourceKey=Row}' />", "ContentTemplate")]
    [InlineData("<ContentControl ContentTemplate='{wx:Resource Key=Row}' Content='{Bind Selected}' />", "ContentTemplate")]
    [InlineData("<ContentControl ContentTemplate='{StaticResource Row}' Content='{Binding Selected}' />", "ContentTemplate")]
    public void Known_mismatch_reports_the_consumer_regardless_of_order(string control, string property)
    {
        var fixture = Prepare(control, shorthand: true);
        fixture.AssertFailure("TX0234");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.Id == "TX0234");
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(7, error.Line);
        Assert.Equal(control.IndexOf(property, StringComparison.Ordinal) + 1, error.Column);
        Assert.Contains(property + " 'Row'", error.Message);
        Assert.Contains("Location", error.Message);
        Assert.Contains("Camera", error.Message);
    }

    [Theory]
    [InlineData("<ListBox ItemsSource='{wx:Bind Rows}' ItemTemplate='{StaticResource Row}' />", "local:Equipment")]
    [InlineData("<ContentControl Content='{wx:Bind Selected}' ContentTemplate='{StaticResource Row}' />", "local:Equipment")]
    [InlineData("<ContentControl Content='{wx:Bind Base}' ContentTemplate='{StaticResource Row}' />", "local:Camera")]
    [InlineData("<ContentControl Content='{wx:Bind Unknown}' ContentTemplate='{StaticResource Row}' />", "local:Location")]
    [InlineData("<ListBox ItemsSource='{wx:Bind Rows}' ItemTemplate='{DynamicResource Row}' />", "local:Location")]
    [InlineData("<ContentControl Content='{wx:Bind Selected}' ContentTemplate='{StaticResource HostTemplate}' />", "local:Location")]
    public void Compatible_or_runtime_choices_stay_with_WPF(string control, string expected) =>
        Prepare(control, expected).AssertSuccess(1);

    [Theory]
    [InlineData("Style='{DynamicResource Wrapper}'")]
    [InlineData("ItemContainerStyle='{DynamicResource Redirect}'")]
    [InlineData("ItemContainerStyle='{StaticResource UnknownStyle}'")]
    [InlineData("ItemContainerStyleSelector='{StaticResource ChooseStyle}'")]
    public void Runtime_container_content_is_unknown(string style) =>
        Prepare($"<ListBox ItemsSource='{{wx:Bind Rows}}' ItemTemplate='{{StaticResource Row}}' {style} />")
            .AssertSuccess(1);

    [Theory]
    [InlineData("", true)]
    [InlineData("BasedOn='{StaticResource Redirect}'", false)]
    public void Only_known_container_styles_can_prove_a_mismatch(string inherited, bool mismatch)
    {
        var fixture = Prepare($$"""
            <Grid>
                <Grid.Resources>
                    <Style x:Key="Container" TargetType="ListBoxItem" {{inherited}}>
                        <Setter Property="Padding" Value="2" />
                    </Style>
                </Grid.Resources>
                <ListBox ItemTemplate="{StaticResource Row}" ItemsSource="{wx:Bind Rows}"
                         ItemContainerStyle="{StaticResource Container}" />
            </Grid>
            """);
        if (mismatch) fixture.AssertFailure("TX0234");
        else fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("ListBox", true)]
    [InlineData("ListView", false)]
    public void Implicit_container_redirect_only_applies_to_its_target(string target, bool redirects)
    {
        var fixture = Prepare($$"""
            <Grid>
                <Grid.Resources>
                    <Style TargetType="{{target}}">
                        <Setter Property="ItemContainerStyle">
                            <Setter.Value>
                                <Style TargetType="ListBoxItem">
                                    <Setter Property="Content" Value="{Binding Location}" />
                                </Style>
                            </Setter.Value>
                        </Setter>
                    </Style>
                </Grid.Resources>
                <ListBox ItemTemplate="{StaticResource Row}" ItemsSource="{wx:Bind Rows}" />
            </Grid>
            """);
        if (redirects) fixture.AssertSuccess(1);
        else fixture.AssertFailure("TX0234");
    }

    [Fact]
    public void A_nearer_template_wins_over_an_incompatible_outer_key() =>
        Prepare("""
            <Grid>
                <Grid.Resources>
                    <DataTemplate x:Key="Row" DataType="{x:Type local:Equipment}" />
                </Grid.Resources>
                <ListBox ItemTemplate="{StaticResource Row}" ItemsSource="{wx:Bind Rows}" />
            </Grid>
            """).AssertSuccess(1);

    [Fact]
    public void Stock_conversion_does_not_prove_the_content_type() =>
        Prepare("""
            <ContentControl Content="{Binding Selected, Converter={StaticResource ConvertItem}}"
                            ContentTemplate="{StaticResource Row}" />
            """).AssertSuccess(0);

    [Theory]
    [InlineData("", true)]
    [InlineData(", Mode=OneTime", true)]
    [InlineData(", Mode=OneWay", false)]
    public void Dictionary_default_is_consumed_and_respects_explicit_binding_modes(string mode, bool valid)
    {
        var schema = NativeTestSchema.Prepare("", extraSource: Model);
        var input = schema.Input with { Text = $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:NativePrepareFixture"
                tx:Scope.DefaultBindMode="OneTime">
                <DataTemplate x:Key="Row" DataType="{x:Type local:Camera}">
                    <TextBlock Text="{tx:Bind Label{{mode}}}" />
                </DataTemplate>
            </ResourceDictionary>
            """ };
        var result = new WpfNativeBindingCompiler(true).PrepareResourceDictionary(input,
            schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        var fixture = schema with { Input = input, Result = result };
        if (!valid) { fixture.AssertFailure("TX0215"); return; }
        fixture.AssertSuccess(1);
        Assert.Null(XDocument.Parse(result.PreparedXaml).Root!.Attribute(XName.Get("Scope.DefaultBindMode", "urn:typed-xaml")));
    }
}
