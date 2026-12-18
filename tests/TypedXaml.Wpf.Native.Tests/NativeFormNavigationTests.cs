using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormNavigationTests
{
    [Theory]
    [InlineData("<ItemsControl wx:Form.ValidationSummary='Editor'/>", "ValidationSummary", "FocusFirstError")]
    [InlineData("<ItemsControl ValidationSummary='Editor'/>", "ValidationSummary", "FocusFirstError")]
    [InlineData("<Button wx:Button.FocusFirstError='Editor'/>", "FocusFirstError", "ValidationSummary")]
    [InlineData("<Button FocusFirstError='Editor'/>", "FocusFirstError", "ValidationSummary")]
    public void Actions_bind_to_forward_page_names_and_emit_only_their_own_support(string action, string present, string absent)
    {
        var fixture = NativeTestSchema.Prepare($"<StackPanel>{action}<Grid x:Name='Editor'/></StackPanel>",
            dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.Contains("." + present + "=", fixture.Result.PreparedXaml);
        Assert.Contains(present + "Property", fixture.Result.GeneratedSource);
        Assert.DoesNotContain(absent + "Property", fixture.Result.GeneratedSource);
        if (present == "FocusFirstError") Assert.DoesNotContain("__WXSG_FormValidation", fixture.Result.GeneratedSource);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("<ItemsControl ValidationSummary='Missing'/>")]
    [InlineData("<ItemsControl ValidationSummary='Editor.Text'/>")]
    [InlineData("<ItemsControl ValidationSummary='Input'/>")]
    [InlineData("<Button FocusFirstError='{Binding Editor}'/>")]
    [InlineData("<Button FocusFirstError='Input'/>")]
    [InlineData("<Button wx:Form.ValidationSummary='Editor'/>")]
    [InlineData("<TextBox wx:Button.FocusFirstError='Editor'/>")]
    [InlineData("<ItemsControl ValidationSummary='Editor' ItemsSource='{Binding Items}'/>")]
    [InlineData("<ItemsControl ValidationSummary='Editor'><TextBlock/></ItemsControl>")]
    [InlineData("<ItemsControl ValidationSummary='Editor'><ItemsControl.ItemTemplate><DataTemplate><TextBlock/></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>")]
    public void Navigation_rejects_bad_hosts_targets_and_conflicting_item_sources(string action)
        => NativeTestSchema.Prepare($"<StackPanel><Border x:Name='Editor'><TextBox x:Name='Input'/></Border>{action}</StackPanel>",
            dataType: null, implicitProperties: true).AssertFailure("TX0218");
}
