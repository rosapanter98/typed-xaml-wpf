using XamlToCSharpGenerator.WPF.Framework;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeImplicitDiscoveryTests
{
    private const string Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Theory]
    [InlineData("<Style TargetType='Button' Padding='12'/>")]
    [InlineData("<Style TargetType='Button'><When IsEnabled='False' Opacity='0.5'/></Style>")]
    [InlineData("<Template TargetType='Button'><Border/></Template>")]
    [InlineData("<StackPanel Spacing='8'/>")]
    [InlineData("<Grid RowSpacing='8'/>")]
    [InlineData("<Grid ColumnSpacing='8'/>")]
    [InlineData("<Grid><Button Cell='0,1'/></Grid>")]
    [InlineData("<Grid><Grid.Children><Button Cell='0,1'/></Grid.Children></Grid>")]
    [InlineData("<Label For='Search'/>")]
    [InlineData("<TextBox Placeholder='Find'/>")]
    [InlineData("<TextBox SelectAllOnFocus='True'/>")]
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
    [InlineData("<TextBlock Text='Spacing'/>")]
    [InlineData("<d:Design xmlns:d='http://schemas.microsoft.com/expression/blend/2008'><StackPanel Spacing='8'/></d:Design>")]
    [InlineData("<f:Panel xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' xmlns:f='urn:extra' mc:Ignorable='f'><Grid ColumnSpacing='8'/></f:Panel>")]
    public void Unrelated_or_ignored_attributes_do_not_select_a_view(string body) =>
        Assert.False(Select(body, true));

    [Fact]
    public void Discovery_respects_project_prefixes_and_local_overrides()
    {
        var aliases = "p=" + Wpf;
        Assert.True(Select("<p:Label For='Search'/>", true, aliases));
        Assert.False(Select("<p:Label xmlns:p='urn:third-party' For='Search'/>", true, aliases));
    }

    private static bool Select(string body, bool enabled, string? aliases = null) =>
        new WpfNativeXamlDiscovery(aliases, enabled).IsAutomaticCandidate(
            $"<Window x:Class='Example.View'>{body}</Window>", false, out _, out _);
}
