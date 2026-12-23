using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData("http://schemas.microsoft.com/winfx/2006/xaml/presentation")]
    [InlineData("clr-namespace:System.Windows.Controls;assembly=PresentationFramework")]
    public void PresentationAlias_does_not_bypass_single_selection_requirement(string controls)
    {
        var fixture = PrepareSelection($$"""
            <ListBox x:Name="List" xmlns:p="{{controls}}" p:ListBox.SelectionMode="Multiple"
                     SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" />
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var list = (ListBox)view.FindName("List");
            Assert.Equal(SelectionMode.Multiple, list.SelectionMode);
            Assert.NotNull(list.GetBindingExpression(ItemsControl.ItemsSourceProperty));
            Assert.NotNull(list.GetBindingExpression(Selector.SelectedItemProperty));
        });
    }
}
