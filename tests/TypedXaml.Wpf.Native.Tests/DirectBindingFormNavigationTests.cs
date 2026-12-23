using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Collapsed_expander_errors_appear_in_summary_before_content_is_presented()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Grid x:Name="Editor">
                <Expander x:Name="Details">
                  <Expander.Template>
                    <ControlTemplate TargetType="Expander">
                      <ContentPresenter x:Name="Body" Content="{x:Null}"/>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsExpanded" Value="True">
                          <Setter TargetName="Body" Property="Content" Value="{Binding Content, RelativeSource={RelativeSource TemplatedParent}}"/>
                        </Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Expander.Template>
                  <TextBox x:Name="Amount"/>
                </Expander>
              </Grid>
              <ItemsControl x:Name="Summary" ValidationSummary="Editor"/>
            </StackPanel>
            """, dataType: null, implicitProperties: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));

        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var details = (Expander)view.FindName("Details");
            var amount = (TextBox)view.FindName("Amount");
            var summary = (ItemsControl)view.FindName("Summary");
            var binding = amount.SetBinding(TextBox.TextProperty, new Binding("Tag") { Source = amount, Mode = BindingMode.OneWay });
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding, "Required", null));

            // The default template can already have the editor in its visual tree.
            Assert.True(details.ApplyTemplate());
            Assert.False(details.IsAncestorOf(amount));
            summary.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

            var link = Assert.IsType<Button>(Assert.Single(summary.Items));
            Assert.Equal("Amount: Required", link.Content);
            Assert.False(details.IsExpanded);
        });
    }
}
