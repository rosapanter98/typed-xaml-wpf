using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeProductivityTests
{
    [Fact]
    public void Shortcut_tips_are_opt_in_and_conflicts_are_warnings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button ShowShortcut="True" Command="{Binding Save}" Shortcut="Ctrl+Shift+S"/>
              <Button wx:Button.Shortcut="Shift+Control+S" Command="{Binding Send}"/>
              <Button Shortcut="Ctrl+S" Command="{Binding Store}" ToolTip="Save to disk"/>
            </StackPanel>
            """, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var conflict = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0237");
        Assert.False(conflict.IsError);
        var buttons = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("Button", NativeTestSchema.Presentation)).ToArray();
        Assert.Equal("Ctrl+Shift+S", (string?)buttons[0].Attribute("ToolTip"));
        Assert.Null(buttons[1].Attribute("ToolTip"));
        Assert.Equal("Save to disk", (string?)buttons[2].Attribute("ToolTip"));
    }

    [Theory]
    [InlineData("Enter", "Return")]
    [InlineData("Prior", "PageUp")]
    [InlineData("1", "D1")]
    public void Shortcut_conflicts_use_the_WPF_key_value(string first, string alias)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <Button Shortcut="Ctrl+{{first}}" Command="{Binding Save}"/>
              <Button Shortcut="Ctrl+{{alias}}" Command="{Binding Send}"/>
              <Button Shortcut="Alt+{{alias}}" Command="{Binding Store}"/>
            </StackPanel>
            """, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var conflict = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0237");
        Assert.Contains("Ctrl+" + alias, conflict.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Grid LiveEditing='Always'/>")]
    [InlineData("<Grid wx:Scope.LiveEditing='True'/>")]
    [InlineData("<Button ShowShortcut='True'/>")]
    [InlineData("<Button ShowShortcut='True' ToolTip='Existing' Shortcut='F5' Command='{Binding Save}'/>")]
    public void Reject_ambiguous_settings(string body)
        => NativeTestSchema.Prepare(body, dataType: null, implicitProperties: true).AssertFailure("TX0218");
}
