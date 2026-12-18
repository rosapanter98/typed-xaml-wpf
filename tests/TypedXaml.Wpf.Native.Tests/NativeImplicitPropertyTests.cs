using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeImplicitPropertyTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;

    [Fact]
    public void Virtualize_attached_settings_keep_the_WPF_namespace()
    {
        var view = NativeTestSchema.Prepare("""
            <p:ListBox xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                       xmlns="clr-namespace:NativePrepareFixture" wx:Items.Virtualize="True"/>
            """, dataType: null);
        view.AssertSuccess(0);
        var box = XDocument.Parse(view.Result.PreparedXaml).Descendants(Wpf + "ListBox").Single();
        Assert.Equal("True", (string?)box.Attribute(Wpf + "ScrollViewer.CanContentScroll"));
        Assert.Equal("Recycling", (string?)box.Attribute(Wpf + "VirtualizingPanel.VirtualizationMode"));
    }

    [Fact]
    public void Virtualize_expands_to_native_settings_without_runtime_code()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <ListBox Virtualize="True" />
              <ListView wx:Items.Virtualize="True" />
              <DataGrid Virtualize="True" />
              <ListBox Virtualize="False" />
            </StackPanel>
            """, dataType: null, implicitProperties: true);
        fixture.AssertSuccess(0);
        var controls = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "StackPanel").Single().Elements().ToArray();
        foreach (var control in controls.Take(3))
        {
            Assert.Equal("True", (string?)control.Attribute("ScrollViewer.CanContentScroll"));
            Assert.Equal("Recycling", (string?)control.Attribute("VirtualizingPanel.VirtualizationMode"));
            Assert.Equal("True", (string?)control.Attribute("VirtualizingPanel.IsVirtualizingWhenGrouping"));
        }
        Assert.Equal("True", (string?)controls[2].Attribute("EnableColumnVirtualization"));
        Assert.Empty(controls[3].Attributes());
        Assert.Empty(fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("<ListBox Virtualize='True' ScrollViewer.CanContentScroll='False'/>")]
    [InlineData("<DataGrid Virtualize='True' EnableRowVirtualization='False' />")]
    [InlineData("<ListView Virtualize='True'><ListView.ItemsPanel><ItemsPanelTemplate><StackPanel/></ItemsPanelTemplate></ListView.ItemsPanel></ListView>")]
    [InlineData("<ListBox Virtualize='True' wx:Items.Virtualize='False'/>")]
    [InlineData("<StackPanel wx:Items.Virtualize='True' />")]
    public void Virtualize_rejects_unsupported_controls_and_conflicting_settings(string body)
    {
        Assert.False(NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true).Result.Success);
    }

    [Fact]
    public void Bare_and_prefixed_attributes_prepare_the_same_WPF_view()
    {
        const string body = """
            <Grid RowDefinitions="Auto,*" ColumnDefinitions="Auto,*" RowSpacing="8" ColumnSpacing="5">
              <StackPanel Cell="1,0,1,2" Spacing="4">
                <Label For="Input" />
                <TextBox x:Name="Input" Placeholder="Search" SelectAllOnFocus="True" />
              </StackPanel>
            </Grid>
            """;
        var plain = NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true);
        var explicitForm = NativeTestSchema.Prepare("""
            <Grid RowDefinitions="Auto,*" ColumnDefinitions="Auto,*" wx:Grid.RowSpacing="8" wx:Grid.ColumnSpacing="5">
              <StackPanel wx:Grid.Cell="1,0,1,2" wx:Spacing="4">
                <Label wx:Label.For="Input" />
                <TextBox x:Name="Input" wx:TextBox.Placeholder="Search" wx:TextBox.SelectAllOnFocus="True" />
              </StackPanel>
            </Grid>
            """, dataType: null);
        Assert.True(plain.Result.Success, string.Join(Environment.NewLine, plain.Result.Diagnostics));
        Assert.True(explicitForm.Result.Success);
        Assert.Equal(explicitForm.Result.PreparedXaml, plain.Result.PreparedXaml);
        Assert.Equal(explicitForm.Result.GeneratedSource, plain.Result.GeneratedSource);
        var view = XDocument.Parse(plain.Result.PreparedXaml);
        Assert.Equal("2", (string?)view.Descendants(Wpf + "StackPanel").Single().Attribute("Grid.Row"));
        Assert.Equal("{Binding ElementName=Input}", (string?)view.Descendants(Wpf + "Label").Single().Attribute("Target"));
    }

    [Fact]
    public void Feedback_and_popup_aliases_produce_the_same_view_as_attached_properties()
    {
        var plain = NativeTestSchema.Prepare("""
            <StackPanel>
              <ListBox EmptyText="No loans" />
              <Button ShowBusy="True" Command="{Binding SaveCommand}">
                <Button.ContextMenu><ContextMenu InheritDataContext="True" /></Button.ContextMenu>
              </Button>
            </StackPanel>
            """, dataType: null, implicitProperties: true);
        var canonical = NativeTestSchema.Prepare("""
            <StackPanel>
              <ListBox wx:Items.EmptyText="No loans" />
              <Button wx:Button.ShowBusy="True" Command="{Binding SaveCommand}">
                <Button.ContextMenu><ContextMenu wx:ContextMenu.InheritDataContext="True" /></Button.ContextMenu>
              </Button>
            </StackPanel>
            """, dataType: null);
        Assert.True(plain.Result.Success, string.Join(Environment.NewLine, plain.Result.Diagnostics));
        Assert.True(canonical.Result.Success, string.Join(Environment.NewLine, canonical.Result.Diagnostics));
        Assert.Equal(canonical.Result.PreparedXaml, plain.Result.PreparedXaml);
        Assert.Equal(canonical.Result.GeneratedSource, plain.Result.GeneratedSource);
    }

    [Fact]
    public void A_project_without_the_option_leaves_bare_names_for_WPF()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Spacing="8"><Label For="Field"/><TextBox Placeholder="Search"/></StackPanel>
            """, dataType: null);
        fixture.AssertSuccess(0);
        var view = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Equal("8", (string?)view.Descendants(Wpf + "StackPanel").Single().Attribute("Spacing"));
        Assert.Equal("Field", (string?)view.Descendants(Wpf + "Label").Single().Attribute("For"));
        Assert.Equal("Search", (string?)view.Descendants(Wpf + "TextBox").Single().Attribute("Placeholder"));
    }

    [Fact]
    public void Real_members_and_unrelated_receivers_are_never_rewritten()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid>
              <local:StackPanel Spacing="Custom" Cell="Keep"/>
              <local:SearchBox Placeholder="Local" Cell="1,2"/>
              <StackPanel><Button Cell="OutsideGrid"/></StackPanel>
              <DataGrid Columns="Original" />
            </Grid>
            """, dataType: null, implicitProperties: true, extraSource: """
            namespace NativePrepareFixture
            {
                public class StackPanel : System.Windows.Controls.StackPanel
                {
                    public string Cell { get; set; } = "";
                    public string Spacing { get; set; } = "";
                }
                public class SearchBox : System.Windows.Controls.TextBox
                {
                    public string Placeholder { get; set; } = "";
                }
            }
            """);
        fixture.AssertSuccess(0);
        var children = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Grid").Single().Elements().ToArray();
        Assert.Equal("Custom", (string?)children[0].Attribute("Spacing"));
        Assert.Equal("Keep", (string?)children[0].Attribute("Cell"));
        Assert.Equal("Local", (string?)children[1].Attribute("Placeholder"));
        Assert.Equal("2", (string?)children[1].Attribute("Grid.Column"));
        Assert.Equal("OutsideGrid", (string?)children[2].Element(Wpf + "Button")!.Attribute("Cell"));
        Assert.Equal("Original", (string?)children[3].Attribute("Columns"));
    }

    [Theory]
    [InlineData("<StackPanel Spacing='8' wx:Spacing='9' />", "TX0226")]
    [InlineData("<Grid wx:Grid.RowSpacing='2' RowSpacing='3' />")]
    [InlineData("<Grid><Button Cell='0,0' wx:Grid='1,1'/></Grid>")]
    [InlineData("<TextBox wx:TextBox.Placeholder='A' Placeholder='B' />")]
    [InlineData("<TextBox SelectAllOnFocus='True' wx:TextBox.SelectAllOnFocus='False' />")]
    [InlineData("<Label For='Field' wx:Label.For='Field'/><TextBox x:Name='Field'/>")]
    [InlineData("<Label For='Missing' />")]
    [InlineData("<TextBox SelectAllOnFocus='Invalid' />")]
    [InlineData("<StackPanel Spacing='-8' />", "TX0226")]
    public void Invalid_or_duplicate_options_report_the_source_attribute(string markup, string diagnostic = "TX0218")
    {
        var fixture = NativeTestSchema.Prepare("<StackPanel>\n" + markup + "\n</StackPanel>",
            dataType: null, implicitProperties: true);
        fixture.AssertFailure(diagnostic);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Message.Contains("__WXSG_", StringComparison.Ordinal));
        Assert.Contains(fixture.Result.Diagnostics, d => d.FilePath == fixture.Input.FilePath && d.Line == 3 && d.Column > 1);
    }
}
