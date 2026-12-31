using System;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExplicitSourceTests
{
    [Theory]
    [InlineData("Text, ElementName=Editor, Mode=TwoWay", ".ElementName = \"Editor\";", "Text")]
    [InlineData("Text.Length, ElementName=Editor, Mode=OneWay", ".ElementName = \"Editor\";", "Text.Length")]
    [InlineData("#Editor.Text, Mode=TwoWay", ".ElementName = \"Editor\";", "Text")]
    [InlineData("Path='#Editor.Text.Length', Mode=OneWay", ".ElementName = \"Editor\";", "Text.Length")]
    [InlineData("Margin.Left, RelativeSource={RelativeSource Self}", ".RelativeSource = global::System.Windows.Data.RelativeSource.Self;", "Margin.Left")]
    [InlineData("Tag, RelativeSource={RelativeSource Self}", ".RelativeSource = global::System.Windows.Data.RelativeSource.Self;", "Tag")]
    [InlineData("Tag, RelativeSource={RelativeSource Mode=Self}", ".RelativeSource = global::System.Windows.Data.RelativeSource.Self;", "Tag")]
    [InlineData("Tag, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type StackPanel}, AncestorLevel=2}", "typeof(global::System.Windows.Controls.StackPanel), 2)", "Tag")]
    [InlineData("Tag, RelativeSource={RelativeSource AncestorType=StackPanel}", "typeof(global::System.Windows.Controls.StackPanel), 1)", "Tag")]
    [InlineData("Children.Count, RelativeSource={RelativeSource AncestorType=StackPanel}, Mode=OneWay", "typeof(global::System.Windows.Controls.StackPanel), 1)", "Children.Count")]
    public void Explicit_source_preserves_native_lookup_and_checks_the_path_without_a_data_type(
        string binding, string sourceSetup, string path)
    {
        var fixture = Prepare(binding);
        fixture.AssertSuccess(1);
        Assert.Contains(sourceSetup, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("PropertyPath(\"" + path + "\", (object[])null)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Missing, ElementName=Editor", "Missing")]
    [InlineData("Text, ElementName=Unknown", "ElementName 'Unknown'")]
    [InlineData("#Unknown.Text", "ElementName 'Unknown'")]
    [InlineData("#Editor.Missing", "Missing")]
    [InlineData("#Editor", "#Name.Path")]
    [InlineData("#Editor.", "#Name.Path")]
    [InlineData("#.Text", "#Name.Path")]
    [InlineData("#Editor.Text, ElementName=Editor", "already selects")]
    [InlineData("#Editor.Text, RelativeSource={RelativeSource Self}", "already selects")]
    [InlineData("#Editor.Text, Source=Editor", "already selects")]
    [InlineData("Text, ElementName=Editor, RelativeSource={RelativeSource Self}", "Specify only one")]
    [InlineData("Missing, RelativeSource={RelativeSource Self}", "Missing")]
    [InlineData("Missing, RelativeSource={RelativeSource FindAncestor, AncestorType=StackPanel}", "Missing")]
    [InlineData("Tag, RelativeSource={RelativeSource FindAncestor, AncestorType=StackPanel, AncestorLevel=0}", "positive integer")]
    [InlineData("Tag, RelativeSource={RelativeSource TemplatedParent}", "Use Binding for other modes")]
    [InlineData("Name, RelativeSource={RelativeSource FindAncestor, AncestorType=local:Model}", "DependencyObject class")]
    public void Invalid_source_or_path_is_reported_at_the_original_xaml(string binding, string message)
    {
        var fixture = Prepare(binding);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215" &&
            diagnostic.FilePath == fixture.Input.FilePath && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("x:Name=\"Root\"", "<TextBlock Text=\"{wx:Bind Caption, ElementName=Root}\" />")]
    [InlineData("Tag=\"{wx:Bind Caption, RelativeSource={RelativeSource Self}}\"", "<Grid />")]
    public void Root_explicit_source_checks_its_code_behind_type(string declaration, string body)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: null, declarations: declaration,
            extraSource: "namespace NativePrepareFixture { public partial class View { public string Caption => \"Root\"; } }");
        fixture.AssertSuccess(1);
        Assert.Contains("PropertyPath(\"Caption\", (object[])null)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void A_hidden_clr_property_cannot_validate_as_the_native_dependency_property()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><local:TagHidingButton x:Name=\"Editor\" /><TextBlock Text=\"{wx:Bind Tag.Length, ElementName=Editor}\" /></StackPanel>",
            dataType: null, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class TagHidingButton : System.Windows.Controls.Button
                    {
                        public new string Tag => "hidden";
                    }
                }
                """);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("different WPF dependency property", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stock_two_way_default_requires_a_writable_explicit_source_leaf()
    {
        var fixture = Prepare("Text.Length, ElementName=Editor");

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains(
            "Use Mode=OneWay to display the value", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CaptionProperty")]
    [InlineData("RegisteredProperty")]
    public void Default_keeps_the_stock_explicit_path_for_a_writable_dp_with_a_get_only_wrapper(string field)
    {
        var fixture = NativeTestSchema.Prepare(
            """<StackPanel><local:CaptionSource x:Name="Editor" /><TextBox Text="{wx:Bind Caption, ElementName=Editor}" /></StackPanel>""",
            dataType: null, extraSource: $$"""
                namespace NativePrepareFixture
                {
                    public sealed class CaptionSource : System.Windows.FrameworkElement
                    {
                        public static readonly System.Windows.DependencyProperty {{field}} =
                            System.Windows.DependencyProperty.Register(nameof(Caption), typeof(string), typeof(CaptionSource),
                                new System.Windows.PropertyMetadata(""));
                        public string Caption => (string)GetValue({{field}});
                    }
                }
                """);
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("PropertyPath(\"Caption\", (object[])null)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(", Mode=TwoWay")]
    public void A_public_wrapper_setter_does_not_make_a_read_only_source_dependency_property_writable(string mode)
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><local:KeyedEditor x:Name=\"Editor\" /><TextBox Text=\"{wx:Bind Caption, ElementName=Editor" + mode + "}\" /></StackPanel>",
            dataType: null, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class KeyedEditor : System.Windows.Controls.Control
                    {
                        private static readonly System.Windows.DependencyPropertyKey CaptionPropertyKey =
                            System.Windows.DependencyProperty.RegisterReadOnly(nameof(Caption), typeof(string), typeof(KeyedEditor),
                                new System.Windows.PropertyMetadata(""));
                        public static readonly System.Windows.DependencyProperty CaptionProperty = CaptionPropertyKey.DependencyProperty;
                        public string Caption
                        {
                            get => (string)GetValue(CaptionProperty);
                            set => SetValue(CaptionPropertyKey, value);
                        }
                    }
                }
                """);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("read-only WPF dependency property", StringComparison.Ordinal));
    }

    [Fact]
    public void A_matching_field_name_does_not_hide_a_clr_property_when_the_registration_has_a_different_name()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><local:AliasEditor x:Name=\"Editor\" /><TextBox Text=\"{wx:Bind Caption, ElementName=Editor, Mode=TwoWay}\" /></StackPanel>",
            dataType: null, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class AliasEditor : System.Windows.Controls.Control
                    {
                        public static readonly System.Windows.DependencyProperty CaptionProperty =
                            System.Windows.DependencyProperty.RegisterReadOnly("Other", typeof(string), typeof(AliasEditor),
                                new System.Windows.PropertyMetadata("")).DependencyProperty;
                        public string Caption { get; set; } = "";
                    }
                }
                """);
        fixture.AssertSuccess(1);
    }

    [Fact]
    public void A_dependency_property_type_must_match_the_clr_path()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><local:BoxedEditor x:Name=\"Editor\" /><TextBlock Text=\"{wx:Bind Caption.Length, ElementName=Editor}\" /></StackPanel>",
            dataType: null, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class BoxedEditor : System.Windows.Controls.Control
                    {
                        public static readonly System.Windows.DependencyProperty CaptionProperty =
                            System.Windows.DependencyProperty.Register(nameof(Caption), typeof(object), typeof(BoxedEditor),
                                new System.Windows.PropertyMetadata(1));
                        public string Caption => GetValue(CaptionProperty)?.ToString() ?? "";
                    }
                }
                """);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("different WPF dependency property", StringComparison.Ordinal));
    }

    [Fact]
    public void A_nullable_value_does_not_expose_its_clr_wrapper_members_to_wpf()
    {
        var fixture = NativeTestSchema.Prepare(
            "<local:OptionalEditor Tag=\"{wx:Bind Quantity.HasValue, RelativeSource={RelativeSource Self}}\" />",
            dataType: null, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class OptionalEditor : System.Windows.Controls.Control
                    {
                        public int? Quantity => 2;
                    }
                }
                """);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("cannot be resolved by a statically checked WPF path", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" x:DataType=\"local:Model\"")]
    public void Style_setter_has_the_same_explicit_source_diagnostic_with_or_without_a_data_type(string styleType)
    {
        var fixture = NativeTestSchema.Prepare("<TextBox><TextBox.Style><Style TargetType=\"TextBox\"" + styleType +
            "><Setter Property=\"Text\" Value=\"{wx:Bind Name, RelativeSource={RelativeSource Self}}\" />" +
            "</Style></TextBox.Style></TextBox>", dataType: null);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Message.Contains("Use Binding for explicit sources in Style Setter.Value", StringComparison.Ordinal));
    }

    private static NativeFixture Prepare(string binding) => NativeTestSchema.Prepare(
        "<StackPanel><TextBox x:Name=\"Editor\" /><TextBox Text=\"{wx:Bind " + binding + "}\" /></StackPanel>",
        dataType: null);
}
