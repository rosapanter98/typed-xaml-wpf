using System;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class Audit210RegressionTests
{
    private const string AwaitVmSource = """
        namespace NativePrepareFixture;
        public sealed class AwaitResult : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public string Text { get; set; } = "ok";
            public bool Busy { get; set; }
        }
        public sealed class AwaitVm
        {
            public System.Threading.Tasks.Task<AwaitResult> LoadTask { get; } = System.Threading.Tasks.Task.FromResult(new AwaitResult());
            public bool Flag { get; set; }
            public string Name { get; set; } = "hello";
            public int Count { get; set; }
            public string[] Items { get; set; } = [];
        }
        """;

    [Fact]
    public void Inline_state_setters_on_control_flow_host_are_rejected_without_duplicate_style()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:If When="{wx:Bind Flag}" Hover.Background="Red">
                <TextBlock Text="Hi" />
            </wx:If>
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);

        Assert.False(fixture.Result.Success);
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" || d.Id == "TX0226");
    }

    [Fact]
    public void Inline_state_setters_reject_no_space_expression_and_custom_typed_prefix()
    {
        var noSpace = NativeTestSchema.Prepare("""
            <Button Hover.Background="{=Name}" />
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);
        Assert.False(noSpace.Result.Success);
        Assert.Contains(noSpace.Result.Diagnostics, d => d.Id == "TX0226");

        var customPrefix = NativeTestSchema.Prepare("""
            <Button Hover.Background="{t:Bind Name}" />
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            declarations: " xmlns:t=\"urn:typed-xaml\"",
            implicitProperties: true, implicitExtensions: true);
        Assert.False(customPrefix.Result.Success);
        Assert.Contains(customPrefix.Result.Diagnostics, d => d.Id == "TX0226");
    }

    [Fact]
    public void Inline_state_setters_insert_style_after_element_resources()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button Style="{StaticResource LocalBtn}" Hover.Background="Red">
                <Button.Resources>
                    <Style x:Key="LocalBtn" TargetType="Button" />
                </Button.Resources>
            </Button>
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);
        fixture.AssertSuccess(0);

        var resourcesIdx = fixture.Result.PreparedXaml.IndexOf("Button.Resources", StringComparison.Ordinal);
        var styleIdx = fixture.Result.PreparedXaml.IndexOf("Button.Style", StringComparison.Ordinal);
        Assert.True(resourcesIdx >= 0 && styleIdx > resourcesIdx,
            $"Button.Style ({styleIdx}) must appear after Button.Resources ({resourcesIdx}):\n{fixture.Result.PreparedXaml}");
    }

    [Fact]
    public void Inline_state_setters_do_not_emit_double_animation_for_infinity()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border Opacity="1" Hover.Opacity="Infinity" Transition="150ms" />
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);
        fixture.AssertSuccess(0);
        Assert.DoesNotContain("DoubleAnimation", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void TX0241_traces_both_await_bindings_to_the_authored_task()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="{wx:Bind LoadTask}">
                <wx:Loaded><TextBlock /></wx:Loaded>
            </wx:Await>
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);
        fixture.AssertSuccess(2);
        Assert.Equal(2, fixture.Result.BindingExplanations.Length);
        Assert.All(fixture.Result.BindingExplanations, item =>
            Assert.Equal("{wx:Bind LoadTask}", fixture.Input.Text.Substring(item.Span.Start, item.Span.Length)));
    }

    [Fact]
    public void Await_extracts_task_path_when_Path_is_not_first_argument()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Await Task="{wx:Bind Mode=OneWay, Path=LoadTask}">
                <wx:Loaded>
                    <TextBlock Text="{wx:Bind Text}" />
                </wx:Loaded>
            </wx:Await>
            """, dataType: "local:AwaitVm", extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);
        fixture.AssertSuccess(3);
    }

    [Theory]
    [InlineData("<wx:Await Task=\"{wx:Bind LoadTask, FallbackValue=1}\"><wx:Loaded><TextBlock /></wx:Loaded></wx:Await>", "without other options")]
    [InlineData("<TextBlock Text=\"{wx:Expression 'Ready', FallbackValue='open}\" />", "unterminated quoted value")]
    [InlineData("<Border Hover.Background=\"Red\"><When Condition=\"Busy\" Opacity=\"0.5\" /></Border>", "cannot be combined with inline state setters", "local:AwaitResult")]
    public void Input_that_would_be_ignored_is_reported(string markup, string message, string dataType = "local:AwaitVm")
    {
        var fixture = NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: AwaitVmSource,
            implicitProperties: true, implicitExtensions: true);
        Assert.False(fixture.Result.Success);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains(message, diagnostic.Message);
        Assert.True(diagnostic.Line > 1);
    }

    [Fact]
    public void Spacing_accepts_a_child_with_a_margin_for_a_state()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel wx:StackPanel.Spacing=\"8\"><Button /><Button Hover.Margin=\"4\" /></StackPanel>",
            dataType: "local:AwaitVm", extraSource: AwaitVmSource, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join(System.Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Contains("0,8,0,0", fixture.Result.PreparedXaml);
    }
}
