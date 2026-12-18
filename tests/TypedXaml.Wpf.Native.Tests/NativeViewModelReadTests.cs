using System;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeViewModelReadTests
{
    [Fact]
    public void Page_reads_commands_and_live_values_through_its_get_only_model_by_native_name()
    {
        var schema = NativeTestSchema.Prepare("", extraSource: """
            using System.Windows;
            namespace NativePrepareFixture;
            public class PickerModel : Model
            {
                public System.Windows.Input.ICommand OpenFileCommand => throw new System.NotImplementedException();
                public string OpenedFilePath { get; set; } = "";
            }
            public partial class PickerPage : System.Windows.Controls.Page
            {
                public static readonly DependencyProperty HintProperty =
                    DependencyProperty.Register("Hint", typeof(string), typeof(PickerPage));
                public PickerModel ViewModel { get; }
                public PickerPage(PickerModel model)
                {
                    ViewModel = model;
                    DataContext = this;
                }
            }
            """);
        var input = schema.Input with { Text = $$"""
            <Page xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                  xmlns:local="clr-namespace:NativePrepareFixture" xmlns:tx="urn:typed-xaml"
                  x:Class="NativePrepareFixture.PickerPage" tx:Scope.DataType="local:PickerPage">
              <StackPanel>
                <Button Command="{tx:Bind ViewModel.OpenFileCommand, Mode=OneTime}"/>
                <TextBlock Text="{tx:Bind ViewModel.OpenedFilePath, Mode=OneWay}"/>
              </StackPanel>
            </Page>
            """ };
        var result = new WpfNativeBindingCompiler(useBatchedValidation: true)
            .Prepare(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        (schema with { Input = input, Result = result }).AssertSuccess(2);
        Assert.Contains("PropertyPath(\"ViewModel.OpenFileCommand\", (object[])null)", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("PropertyPath(\"ViewModel.OpenedFilePath\", (object[])null)", result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("RelativeSource =", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("TwoWay")]
    [InlineData("OneWayToSource")]
    public void A_writable_leaf_does_not_enable_writes_through_the_view(string mode)
    {
        NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind ViewModel.Path, Mode={{mode}}}"/>""",
            dataType: "local:View", extraSource: """
                namespace NativePrepareFixture;
                public class PickerModel : Model { public string Path { get; set; } = ""; }
                public partial class View { public PickerModel ViewModel { get; } = new(); }
                """).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("public Model ViewModel { get; private set; } = new();")]
    [InlineData("public Model ViewModel => new();")]
    [InlineData("public virtual Model ViewModel { get; } = new();")]
    [InlineData("public RowModel ViewModel { get; } = new();")]
    [InlineData("public HiddenModel ViewModel { get; } = new();")]
    [InlineData("public Model ViewModel { get; } = new(); private static readonly DependencyProperty Alias = DependencyProperty.Register(nameof(ViewModel), typeof(Model), typeof(View));")]
    [InlineData("public Model ViewModel { get; } = new(); private static readonly DependencyProperty Unknown = Create(); private static DependencyProperty Create() => throw new System.Exception();")]
    public void A_mutable_computed_non_notifying_or_ambiguous_path_stays_unsupported(string members)
    {
        NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind ViewModel.Name, Mode=OneWay}"/>""",
            dataType: "local:View", extraSource: $$"""
                using System.Windows;
                namespace NativePrepareFixture;
                public class HiddenModel : Model { public new string Name => ""; }
                public partial class View { {{members}} }
                """).AssertFailure("TX0215");
    }

    [Fact]
    public void An_unrelated_ambient_view_does_not_enable_the_exception()
    {
        NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind ViewModel.Name, Mode=OneTime}"/>""",
            dataType: "local:OtherView", extraSource: """
                namespace NativePrepareFixture;
                public class OtherView : System.Windows.Controls.UserControl { public Model ViewModel { get; } = new(); }
                """).AssertFailure("TX0215");
    }
}
