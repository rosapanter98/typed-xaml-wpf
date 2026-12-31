using TypedXaml.Wpf.Core.Framework;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeImplicitDiscoveryTests
{
    private const string Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Theory]
    [InlineData("<Style TargetType='Button' Padding='12'/>")]
    [InlineData("<Style TargetType='Button'><When IsEnabled='False' Opacity='0.5'/></Style>")]
    [InlineData("<Template TargetType='Button'><Border/></Template>")]
    [InlineData("<StackPanel Spacing='8'/>")]
    [InlineData("<Grid Spacing='8'/>")]
    [InlineData("<Grid AutoRows='Auto'/>")]
    [InlineData("<Grid StackBelow='480'/>")]
    [InlineData("<TextBox Label='Name'/>")]
    [InlineData("<TextBox ShowValidation='True'/>")]
    [InlineData("<Button Shortcut='Ctrl+S' Command='{Binding Save}'/>")]
    [InlineData("<Grid RowSpacing='8'/>")]
    [InlineData("<Grid ColumnSpacing='8'/>")]
    [InlineData("<Grid><Button Cell='0,1'/></Grid>")]
    [InlineData("<Grid><Grid.Children><Button Cell='0,1'/></Grid.Children></Grid>")]
    [InlineData("<Label For='Search'/>")]
    [InlineData("<ListBox Virtualize='True'/>")]
    [InlineData("<ListView Virtualize='True'/>")]
    [InlineData("<DataGrid Virtualize='True'/>")]
    [InlineData("<DataGrid CoalesceWheel='True'/>")]
    [InlineData("<ItemsControl EmptyText='No items'/>")]
    [InlineData("<TreeView EmptyText='No items'/>")]
    [InlineData("<DataGrid><Column Bind='Name'/></DataGrid>")]
    [InlineData("<ListBox EmptyText='No loans'/>")]
    [InlineData("<DataGrid EmptyText='No rows'/>")]
    [InlineData("<Button ShowBusy='True'/>")]
    [InlineData("<ContextMenu InheritDataContext='True'/>")]
    [InlineData("<TextBox Placeholder='Find'/>")]
    [InlineData("<TextBox SelectAllOnFocus='True'/>")]
    [InlineData("<TextBox Submit='{Binding SearchCommand}'/>")]
    [InlineData("<p:StackPanel xmlns:p='" + Wpf + "' Spacing='8'/>")]
    [InlineData("<p:StackPanel xmlns:p='clr-namespace:System.Windows.Controls;assembly=PresentationFramework' Spacing='8'/>")]
    public void Bare_properties_can_select_a_view_only_with_opt_in(string body)
    {
        Assert.False(Select(body, false));
        Assert.True(Select(body, true));
    }

    [Theory]
    [InlineData("<Style TargetType='Button' BasedOn='{StaticResource Base}'><Setter Property='Padding' Value='6'/></Style>")]
    [InlineData("<Style TargetType='Button'><Style.Triggers><Trigger Property='IsEnabled' Value='False'/></Style.Triggers></Style>")]
    [InlineData("<Style xmlns='urn:third-party' Padding='8'><When/></Style>")]
    [InlineData("<Template xmlns='urn:third-party' TargetType='Button'/>")]
    [InlineData("<When/><Set/><Button.Template><ControlTemplate TargetType='Button'><Border/></ControlTemplate></Button.Template>")]
    [InlineData("<StackPanel spacing='8'/>")]
    [InlineData("<StackPanel xmlns='urn:third-party' Spacing='8'/>")]
    [InlineData("<StackPanel xmlns:f='urn:third-party' f:Spacing='8'/>")]
    [InlineData("<Grid><StackPanel><Button Cell='0,1'/></StackPanel></Grid>")]
    [InlineData("<Grid/><Button Cell='0,1'/>")]
    [InlineData("<DataGrid Columns='Name'/>")]
    [InlineData("<Button Placeholder='Find'/>")]
    [InlineData("<Button EmptyText='No loans'/>")]
    [InlineData("<ItemsControl Virtualize='True'/>")]
    [InlineData("<TreeView Virtualize='True'/>")]
    [InlineData("<Button xmlns='urn:third-party' ShowBusy='True'/>")]
    [InlineData("<MenuItem InheritDataContext='True'/>")]
    [InlineData("<TextBlock Text='Spacing'/>")]
    [InlineData("<d:Design xmlns:d='http://schemas.microsoft.com/expression/blend/2008'><StackPanel Spacing='8'/></d:Design>")]
    [InlineData("<f:Panel xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:f='urn:extra' mc:Ignorable='f'><Grid ColumnSpacing='8'/></f:Panel>")]
    public void Unrelated_or_ignored_attributes_do_not_select_a_view(string body) =>
        Assert.False(Select(body, true));

    [Theory]
    [InlineData(Wpf, true)]
    [InlineData("clr-namespace:System.Windows;assembly=PresentationFramework", true)]
    [InlineData("clr-namespace:System.Windows.Controls;assembly=PresentationFramework", false)]
    [InlineData("urn:third-party", false)]
    public void Window_placement_selects_only_WPF_windows_with_opt_in(string uri, bool expected)
    {
        var view = $"<w:Window xmlns:w='{uri}' x:Class='Example.View' RememberPlacement='True'/>";
        Assert.False(new WpfNativeXamlDiscovery(null).IsAutomaticCandidate(view, false, out _, out _));
        Assert.Equal(expected, new WpfNativeXamlDiscovery(null, implicitProperties: true)
            .IsAutomaticCandidate(view, false, out _, out _));
    }

    [Fact]
    public void Discovery_respects_project_prefixes_and_local_overrides()
    {
        var aliases = "p=" + Wpf;
        Assert.True(Select("<p:Label For='Search'/>", true, aliases));
        Assert.False(Select("<p:Label xmlns:p='urn:third-party' For='Search'/>", true, aliases));
    }

    [Theory]
    [InlineData("<TextBox Text='{Bind Query, Mode=TwoWay}'/>")]
    [InlineData("<Button Click='{Call Save()}'/>")]
    [InlineData("<TextBlock Visibility='{Visible IsReady}'/>")]
    [InlineData("<local:Editor xmlns:local='urn:custom' local:Grid.Title='{Bind Title}'/>")]
    public void Bare_extensions_select_views_independently_of_bare_properties(string body)
    {
        Assert.False(Select(body, false));
        Assert.False(Select(body, true));
        Assert.True(Select(body, false, extensions: true));
        Assert.True(Select(body, true, extensions: true));
    }

    [Theory]
    [InlineData("<StackPanel Spacing='8'/>")]
    [InlineData("<TextBlock Text='{Binding Title}'/>")]
    [InlineData("<TextBlock Text='{BindExtension Title}'/>")]
    [InlineData("<TextBlock Text='{bind Title}'/>")]
    [InlineData("<TextBlock Text='{}{Bind Title}'/>")]
    [InlineData("<TextBlock Text=' {Bind Title}'/>")]
    [InlineData("<TextBlock Text='{Binding Title, FallbackValue={Bind Other}}'/>")]
    [InlineData("<TextBlock xmlns:l='urn:custom' Text='{l:Bind Title}'/>")]
    [InlineData("<p:TextBlock xmlns:p='" + Wpf + "' xmlns='urn:custom' Text='{Bind Title}'/>")]
    [InlineData("<TextBlock xmlns:d='http://schemas.microsoft.com/expression/blend/2008' d:Text='{Bind Title}'/>")]
    [InlineData("<Grid xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:p='urn:preview' mc:Ignorable='p'><TextBlock p:Text='{Bind Title}'/><p:Box Text='{Bind Title}'/></Grid>")]
    public void Bare_extensions_leave_other_markup_and_ignored_content_unselected(string body) =>
        Assert.False(Select(body, false, extensions: true));

    [Fact]
    public void Extension_discovery_tracks_the_default_namespace_in_each_scope()
    {
        const string nested = "<Grid xmlns='urn:custom'><Box Text='{Bind Title}'/></Grid>";
        Assert.False(Select(nested, false, extensions: true));
        Assert.True(Select(nested + "<TextBlock Text='{Bind Title}'/>", false, extensions: true));
        Assert.False(Select("<Box Text='{Bind Title}'/>", false, "=urn:custom", extensions: true));
        Assert.True(Select("<TextBlock xmlns='" + Wpf + "' Text='{Bind Title}'/>", false, "=urn:custom", extensions: true));
    }

    private static bool Select(string body, bool enabled, string? aliases = null, bool extensions = false) =>
        new WpfNativeXamlDiscovery(aliases, enabled, extensions).IsAutomaticCandidate(
            $"<Window x:Class='Example.View'>{body}</Window>", false, out _, out _);
}
