using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData("Text, ElementName=Editor", "Text.Length, ElementName=Editor")]
    [InlineData("#Editor.Text", "#Editor.Text.Length")]
    public void Named_text_survives_recycling_and_uses_the_current_registered_editor(string text, string lengthPath)
    {
        var fixture = PrepareDirect($$"""
            <StackPanel>
                <TextBlock x:Name="Echo" Text="{Bind {{text}}}" />
                <TextBlock x:Name="Length" Text="{Bind {{lengthPath}}, Mode=OneWay}" />
                <TextBox x:Name="Editor" Text="initial" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var original = (TextBox)view.FindName("Editor");
            var echo = (TextBlock)view.FindName("Echo");
            var length = (TextBlock)view.FindName("Length");
            Assert.False(BindingOperations.IsDataBound(echo, TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(length, TextBlock.TextProperty));
            Assert.Equal("initial", echo.Text);
            Assert.Equal("7", length.Text);

            original.TextChanged += (_, args) => args.Handled = true;
            original.Text = "one";
            Assert.Equal("one", echo.Text);
            Assert.Equal("3", length.Text);

            var panel = (StackPanel)view.Content;
            var replacement = new TextBox { Text = "second" };
            view.UnregisterName("Editor");
            panel.Children.Add(replacement);
            view.RegisterName("Editor", replacement);
            view.DataContext = new object();
            Assert.Equal("second", echo.Text);
            original.Text = "stale";
            Assert.Equal("second", echo.Text);
            panel.Children.Remove(original);
            replacement.Text = "last";
            Assert.Equal("4", length.Text);
            view.DataContext = null;
            Assert.Equal("last", echo.Text);
        });
    }

    [Fact]
    public void Named_text_and_model_reads_are_independent_of_deferred_instances()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <StackPanel.Resources>
                    <DataTemplate x:Key="Row">
                        <StackPanel>
                            <TextBox x:Name="Editor" Text="{Binding Mode=OneWay}" />
                            <TextBlock Text="{Binding Text, ElementName=Editor}" />
                        </StackPanel>
                    </DataTemplate>
                </StackPanel.Resources>
                <TextBox Name="Editor" Text="{Bind Title, Mode=OneWay}" />
                <TextBlock x:Name="Echo" Text="{Bind Text, ElementName=Editor}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var modelType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var panel = (StackPanel)view.Content;
            var pageEcho = (TextBlock)view.FindName("Echo");
            Assert.False(BindingOperations.IsDataBound(pageEcho, TextBlock.TextProperty));
            view.DataContext = System.Activator.CreateInstance(modelType);
            Assert.Equal("Hello", pageEcho.Text);

            var template = (DataTemplate)panel.Resources["Row"];
            var row = (StackPanel)template.LoadContent();
            panel.Children.Add(row);
            var rowEcho = (TextBlock)row.Children[1];
            Assert.True(BindingOperations.IsDataBound(rowEcho, TextBlock.TextProperty));
            foreach (var value in new[] { "first", "second", "third" })
            {
                row.DataContext = value;
                PumpDispatcher(5);
                Assert.Equal(value, rowEcho.Text);
                Assert.Equal("Hello", pageEcho.Text);
            }
            view.DataContext = null;
            Assert.Equal(string.Empty, pageEcho.Text);
        });
    }

    [Fact]
    public void Named_text_outside_the_simple_display_contract_keeps_native_bindings()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="Editor" />
                <TextBox Text="{Bind Text, ElementName=Editor, Mode=TwoWay}" />
                <TextBlock Text="{Bind Text, ElementName=Editor, Mode=OneTime}" />
                <TextBlock Text="{Bind Text, ElementName=Editor, FallbackValue=missing}" />
                <Border><TextBlock Text="{Bind Text, ElementName=Editor}" /></Border>
                <TextBlock Text="{Bind Text, ElementName=Editor, NotifyOnTargetUpdated=True}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(5);
        Assert.DoesNotContain("__TxDirectBinder_", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Named_text_requires_direct_opt_in_and_reports_the_route(bool direct)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBox x:Name="Editor" Text="draft" />
                <TextBlock Text="{wx:Bind Text.Length, ElementName=Editor}" />
            </StackPanel>
            """, directBindings: direct, directBindingsReport: true, directTwoWay: false);
        fixture.AssertSuccess(1);
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__TxDirectBinder_"));
        if (direct)
            Assert.Contains(fixture.Result.Diagnostics, item =>
                item.Id == "TX0241" && item.Message.Contains("[direct-element-name]"));
    }

    [Fact]
    public void Named_text_reports_the_change_handler_when_the_namescope_is_valid()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBox x:Name="Editor" TextChanged="Consume" />
                <TextBlock Text="{wx:Bind Text.Length, ElementName=Editor}" />
            </StackPanel>
            """, directBindings: true, directBindingsReport: true, directTwoWay: false);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0241" &&
            item.Message.Contains("[change-handler]") && item.Message.Contains("TextChanged"));
    }

    [Fact]
    public void Named_text_cannot_resolve_a_template_local_editor_from_the_page()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <StackPanel.Resources>
                    <DataTemplate x:Key="Row"><TextBox x:Name="Editor" /></DataTemplate>
                </StackPanel.Resources>
                <TextBlock Text="{Bind Text, ElementName=Editor}" />
            </StackPanel>
            """);
        fixture.AssertFailure("TX0215");
    }
}
