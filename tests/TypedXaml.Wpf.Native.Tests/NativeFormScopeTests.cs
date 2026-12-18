using System;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormScopeTests
{
    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, "local:ParentModel",
            """xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" """,
            reference: NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", """
                using System.Windows;
                namespace TypedXaml.Wpf.Controls;
                [System.Windows.Markup.ContentProperty(nameof(Children))]
                public sealed class Form : FrameworkElement
                {
                    public static readonly DependencyProperty EditProperty =
                        DependencyProperty.Register(nameof(Edit), typeof(object), typeof(Form));
                    public object Edit { get => GetValue(EditProperty); set => SetValue(EditProperty, value); }
                    public System.Windows.Controls.UIElementCollection Children => throw new System.NotImplementedException();
                }
                public sealed class Field : FrameworkElement { public string Bind { get; set; } }
                """));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_form_children_bind_to_the_draft(bool explicitChildren)
    {
        const string children = """
            <StackPanel>
                <ui:Field Bind="Name"/>
                <TextBlock Text="{Binding Name}"/>
                <TextBlock Text="{Binding ParentOnly}"/>
            </StackPanel>
            """;
        var content = explicitChildren ? "<ui:Form.Children>" + children + "</ui:Form.Children>" : children;
        var fixture = Prepare("""<ui:Form Edit="{wx:Bind Child}" Tag="{Binding ParentOnly}">""" + content + "</ui:Form>");
        fixture.AssertSuccess(1);
        var token = TestContext.Current.CancellationToken;
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, false, fixture.Result, token);
        var warning = Assert.Single(diagnostics).Diagnostic;
        Assert.Equal("TX0210", warning.Id);
        Assert.Contains("ParentOnly", warning.Message);
        Assert.Contains("ChildModel", warning.Message);

        var caret = fixture.Input.Text.IndexOf("Name", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false, caret, token);
        Assert.NotNull(completion);
        Assert.Contains("Name", completion.Members);
        Assert.DoesNotContain("ParentOnly", completion.Members);
    }

    [Fact]
    public void Unproven_draft_does_not_inherit_the_parent_type()
    {
        var fixture = Prepare("""
            <ui:Form Edit="{Binding Child}">
                <ui:Field Bind="Name"/>
                <TextBlock Text="{Binding Name}"/>
            </ui:Form>
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, false, fixture.Result, TestContext.Current.CancellationToken));
    }
}
