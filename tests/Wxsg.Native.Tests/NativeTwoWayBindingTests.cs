using System;
using System.Linq;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTwoWayBindingTests
{
    private const string Models = """
        namespace NativePrepareFixture
        {
            public class GridAlias : System.Windows.Controls.Grid { }
            public class LayoutAlias : GridAlias { }
            public class GetterShadow : GridAlias
            {
                public static new int GetColumn(System.Windows.UIElement element) => 1;
            }
            public class GetterShadowAlias : GetterShadow { }
            public class FieldShadow : GridAlias
            {
                private static new readonly System.Windows.DependencyProperty ColumnProperty =
                    System.Windows.Controls.Grid.ColumnProperty;
            }
            public class FieldShadowAlias : FieldShadow { }
            public class GetterOnly
            {
                public static readonly System.Windows.DependencyProperty LockedProperty =
                    System.Windows.DependencyProperty.RegisterAttached("Locked", typeof(int), typeof(GetterOnly));

                public static int GetLocked(System.Windows.DependencyObject target) => (int)target.GetValue(LockedProperty);
            }
            public class GetterOnlyAlias : GetterOnly { }

            public sealed class KeyedIndicator : System.Windows.FrameworkElement
            {
                private static readonly System.Windows.DependencyPropertyKey CountKey =
                    System.Windows.DependencyProperty.RegisterReadOnly(nameof(Count), typeof(int), typeof(KeyedIndicator),
                        new System.Windows.PropertyMetadata(0));

                public static readonly System.Windows.DependencyProperty CountProperty = CountKey.DependencyProperty;

                public int Count
                {
                    get => (int)GetValue(CountProperty);
                    set => SetValue(CountKey, value);
                }
            }

            public static class KeyedIndicators
            {
                private static readonly System.Windows.DependencyPropertyKey CountKey =
                    System.Windows.DependencyProperty.RegisterAttachedReadOnly("Count", typeof(int), typeof(KeyedIndicators),
                        new System.Windows.PropertyMetadata(0));

                public static readonly System.Windows.DependencyProperty CountProperty = CountKey.DependencyProperty;

                public static int GetCount(System.Windows.DependencyObject target) => (int)target.GetValue(CountProperty);
                public static void SetCount(System.Windows.DependencyObject target, int value) => target.SetValue(CountKey, value);
            }

            public sealed class PlainRoot
            {
                public PlainLeaf Child { get; } = new();
                public int Count { get; set; }
            }

            public sealed class PlainLeaf
            {
                public int Count { get; set; }
                public int Capture { set => Count = value; }
            }

            public class WriteRoot : System.ComponentModel.INotifyPropertyChanged
            {
                public WriteLeaf Child { get; } = new();
                public WriteLeaf SetterOnlyChild { set { } }
                public int SetterOnly { set => Child.Count = value; }
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
            }

            [System.Obsolete("The capture value type was retired.", error: true)]
            public sealed class RetiredCaptureValue { }

            public class WriteLeaf : System.ComponentModel.INotifyPropertyChanged
            {
                public int Count { get; set; }
                public int SetterOnly { set => Count = value; }
                public int RejectedSetterOnly
                {
                    [System.Obsolete("Use the public capture API.", error: true)]
                    set => Count = value;
                }
                [System.Obsolete("Do not bind this retired value.", error: false)]
                public RetiredCaptureValue RetiredSetterOnly { set { } }
                public int ReadOnly => Count;
                public int PrivateSet { get; private set; }
                public int ImportedCount
                {
                    get => Count;
                    [System.Obsolete("Apply an adjustment instead.", error: true)]
                    set => Count = value;
                }
                public int InitOnly { get; init; }
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
            }
        }
        """;

    [Fact]
    public void TwoWay_uses_a_writable_leaf_and_preserves_native_transfer_options()
    {
        var fixture = Prepare("""
            <TextBox Text="{wx:Bind Child.Count, Mode=TwoWay, UpdateSourceTrigger=Explicit,
                            ValidatesOnExceptions=True, ValidatesOnDataErrors=True,
                            ValidatesOnNotifyDataErrors=False, NotifyOnValidationError=True}" />
            """);

        fixture.AssertSuccess(1);
        var generated = fixture.Result.GeneratedSource;
        Assert.Contains("BindingMode.TwoWay", generated, StringComparison.Ordinal);
        Assert.Contains("UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.Explicit", generated, StringComparison.Ordinal);
        Assert.Contains("ValidatesOnExceptions = true", generated, StringComparison.Ordinal);
        Assert.Contains("ValidatesOnDataErrors = true", generated, StringComparison.Ordinal);
        Assert.Contains("ValidatesOnNotifyDataErrors = false", generated, StringComparison.Ordinal);
        Assert.Contains("NotifyOnValidationError = true", generated, StringComparison.Ordinal);
        Assert.Contains("new __WXSG_ObservedProperty<global::NativePrepareFixture.WriteRoot", generated, StringComparison.Ordinal);
        Assert.Contains("new __WXSG_WritableProperty<global::NativePrepareFixture.WriteLeaf", generated, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Count = __value", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void OneWayToSource_uses_native_direction_and_a_writable_leaf()
    {
        var fixture = Prepare("""
            <TextBox Text="{wx:Bind Child.Count, Mode=OneWayToSource, UpdateSourceTrigger=Explicit,
                            ValidatesOnExceptions=True}" />
            """);

        fixture.AssertSuccess(1);
        var generated = fixture.Result.GeneratedSource;
        Assert.Contains("BindingMode.OneWayToSource", generated, StringComparison.Ordinal);
        Assert.Contains("UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.Explicit", generated, StringComparison.Ordinal);
        Assert.Contains("ValidatesOnExceptions = true", generated, StringComparison.Ordinal);
        Assert.Contains("new __WXSG_ObservedProperty<global::NativePrepareFixture.WriteRoot", generated, StringComparison.Ordinal);
        Assert.Contains("new __WXSG_WritableProperty<global::NativePrepareFixture.WriteLeaf", generated, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Count = __value", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Child.ReadOnly")]
    [InlineData("Child.InitOnly")]
    public void OneWayToSource_requires_a_public_non_init_leaf_setter(string path)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=OneWayToSource}\" />");
        var error = AssertBindingFailure(fixture);
        Assert.Contains("public, non-init setter for Mode=OneWayToSource", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SetterOnly")]
    [InlineData("Child.SetterOnly")]
    public void OneWayToSource_supports_setter_only_endpoints(string path)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=OneWayToSource}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.OneWayToSource", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("throw new global::System.ArgumentException", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@SetterOnly = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__source => __source.@SetterOnly", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var serial = new WpfNativeBindingCompiler(useBatchedValidation: false)
            .Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(fixture.Result.PreparedXaml, serial.PreparedXaml);
        Assert.Equal(fixture.Result.GeneratedSource, serial.GeneratedSource);
    }

    [Fact]
    public void Setter_only_endpoint_still_has_its_assignment_validated()
    {
        var fixture = Prepare("""<TextBox Text="{wx:Bind Child.RejectedSetterOnly, Mode=OneWayToSource}" />""");
        var error = AssertBindingFailure(fixture);
        Assert.Contains("Use the public capture API.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Setter_only_endpoint_checks_the_value_type_used_by_the_generated_setter()
    {
        var fixture = Prepare("""<TextBox Text="{wx:Bind Child.RetiredSetterOnly, Mode=OneWayToSource}" />""");
        var error = AssertBindingFailure(fixture);
        Assert.Contains("Path 'Child.RetiredSetterOnly' cannot be written", error.Message, StringComparison.Ordinal);
        Assert.Contains("The capture value type was retired.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Child.SetterOnly", "OneWay")]
    [InlineData("Child.SetterOnly", "TwoWay")]
    [InlineData("SetterOnlyChild.Count", "OneWayToSource")]
    public void Setter_only_properties_still_require_a_getter_when_the_path_reads_them(string path, string mode)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=" + mode + "}\" />");
        fixture.AssertFailure("WXSG0215");
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("Child.Count")]
    [InlineData("Child.Capture")]
    public void OneWayToSource_accepts_plain_clr_path_receivers(string path)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=OneWayToSource}\" />", "PlainRoot");
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.OneWayToSource", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("new __WXSG_WritableProperty<", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OneWay")]
    [InlineData("TwoWay")]
    public void Source_read_modes_still_require_notifications_on_plain_receivers(string mode)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind Child.Count, Mode=" + mode + "}\" />", "PlainRoot");
        var error = AssertBindingFailure(fixture);
        Assert.Contains("INotifyPropertyChanged", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OneWayToSource_does_not_enable_source_writes_in_style_setters()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <Style TargetType="TextBox" x:DataType="local:WriteRoot">
                    <Setter Property="Text" Value="{wx:Bind Child.Count, Mode=OneWayToSource}" />
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=OneWayToSource requires a direct dependency-property binding", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Child.ReadOnly")]
    [InlineData("Child.PrivateSet")]
    [InlineData("Child.InitOnly")]
    public void TwoWay_requires_a_public_non_init_leaf_setter(string path)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=TwoWay}\" />");

        var error = AssertBindingFailure(fixture);
        Assert.Contains("public, non-init setter", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Mode=TwoWay, UpdateSourceTrigger=Immediately", "UpdateSourceTrigger")]
    [InlineData("Mode=TwoWay, ValidatesOnExceptions=1", "Boolean literal")]
    [InlineData("Mode=TwoWay, NotifyOnSourceUpdated=1", "Boolean literal")]
    [InlineData("Mode=OneWay, NotifyOnTargetUpdated=enabled", "Boolean literal")]
    [InlineData("Mode=TwoWay, Delay=-1", "nonnegative 32-bit integer")]
    [InlineData("Mode=TwoWay, Delay=2147483648", "nonnegative 32-bit integer")]
    [InlineData("Mode=TwoWay, Delay=1.5", "nonnegative 32-bit integer")]
    [InlineData("Mode=OneWay, Delay=100", "Option 'Delay'")]
    [InlineData("Mode=OneWay, UpdateSourceTrigger=Explicit", "UpdateSourceTrigger")]
    [InlineData("Mode=OneTime, ValidatesOnDataErrors=invalid", "requires a Boolean literal")]
    public void Write_options_are_checked_at_the_authored_attribute(string options, string message)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind Child.Count, " + options + "}\" />");

        var error = AssertBindingFailure(fixture);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_preserves_target_metadata_selection_and_a_valid_writer()
    {
        var fixture = Prepare("""
            <TextBox Text="{wx:Bind Child.Count, Mode=Default, UpdateSourceTrigger=PropertyChanged,
                            ValidatesOnExceptions=True}" />
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.PropertyChanged", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("ValidatesOnExceptions = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Count = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Child.ReadOnly")]
    [InlineData("Child.InitOnly")]
    [InlineData("Child.ImportedCount")]
    public void Default_can_expose_a_read_only_descriptor_to_one_way_metadata(string path)
    {
        var fixture = Prepare("<TextBlock Text=\"{wx:Bind " + path + ", Mode=Default}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MultiBinding", "Child.Count", true)]
    [InlineData("PriorityBinding", "Child.Count", true)]
    [InlineData("MultiBinding", "Child.ReadOnly", false)]
    [InlineData("PriorityBinding", "Child.ReadOnly", false)]
    public void Default_on_binding_collection_children_preserves_mode_and_optional_writer(
        string collection, string path, bool writable)
    {
        var fixture = Prepare($"""
            <TextBlock>
                <TextBlock.Text>
                    <{collection}>
                        <wx:Bind Path="{path}" Mode="Default" />
                    </{collection}>
                </TextBlock.Text>
            </TextBlock>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        if (writable)
            Assert.Contains("(__source, __value) => __source.@Count = __value", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PriorityBinding", "LostFocus")]
    [InlineData("PriorityBinding", "Explicit")]
    [InlineData("MultiBinding", "Default")]
    [InlineData("MultiBinding", "PropertyChanged")]
    public void Binding_collection_children_preserve_supported_update_triggers(string collection, string trigger)
    {
        var fixture = Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <{collection}>
                        <{collection}.Bindings>
                            <wx:Bind Path="Child.Count" Mode="Default" UpdateSourceTrigger="{trigger}" />
                        </{collection}.Bindings>
                    </{collection}>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains(
            "UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger." + trigger,
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OneWay", "False", "false")]
    [InlineData("TwoWay", "True", "true")]
    public void MultiBinding_children_preserve_notify_data_error_options(string mode, string setting, string expected)
    {
        var fixture = Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <MultiBinding ValidatesOnNotifyDataErrors="True">
                        <wx:Bind Path="Child.Count" Mode="{mode}" ValidatesOnNotifyDataErrors="{setting}" />
                    </MultiBinding>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("ValidatesOnNotifyDataErrors = " + expected, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OneWay", "True", "true")]
    [InlineData("OneTime", "False", "false")]
    public void Direct_read_bindings_preserve_notify_data_error_options(string mode, string setting, string expected)
    {
        var fixture = Prepare("<TextBlock Text='{wx:Bind Child.Count, Mode=" + mode +
            ", ValidatesOnNotifyDataErrors=" + setting + "}' />");

        fixture.AssertSuccess(1);
        Assert.Contains("ValidatesOnNotifyDataErrors = " + expected, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void OneWay_MultiBinding_child_can_route_validation_errors()
    {
        var fixture = Prepare("""
            <TextBlock>
                <TextBlock.Text>
                    <MultiBinding ValidatesOnNotifyDataErrors="True">
                        <wx:Bind Path="Child.Count" Mode="OneWay" NotifyOnValidationError="True" />
                    </MultiBinding>
                </TextBlock.Text>
            </TextBlock>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("NotifyOnValidationError = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Direct_OneWay_binding_can_route_validation_errors()
    {
        var fixture = Prepare("<TextBlock Text='{wx:Bind Child.Count, Mode=OneWay, NotifyOnValidationError=True}' />");

        fixture.AssertSuccess(1);
        Assert.Contains("NotifyOnValidationError = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PriorityBinding", "Default", "True", "true")]
    [InlineData("MultiBinding", "TwoWay", "False", "false")]
    public void Binding_collection_children_preserve_exception_validation(
        string collection, string mode, string setting, string expected)
    {
        var fixture = Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <{collection}>
                        <wx:Bind Path="Child.Count" Mode="{mode}" ValidatesOnExceptions="{setting}" />
                    </{collection}>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("ValidatesOnExceptions = " + expected, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Default", "invalid", "requires a Boolean literal")]
    [InlineData("OneWay", "True", "is not supported")]
    public void Collection_exception_validation_respects_option_and_mode_rules(string mode, string setting, string message)
    {
        var fixture = Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <PriorityBinding>
                        <wx:Bind Path="Child.Count" Mode="{mode}" ValidatesOnExceptions="{setting}" />
                    </PriorityBinding>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void PriorityBinding_children_preserve_delay_for_updating_modes()
    {
        var fixture = Prepare("""
            <TextBox>
                <TextBox.Text>
                    <PriorityBinding>
                        <PriorityBinding.Bindings>
                            <wx:Bind Path="Child.Count" Mode="TwoWay" UpdateSourceTrigger="PropertyChanged" Delay="300" />
                        </PriorityBinding.Bindings>
                    </PriorityBinding>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("Delay = 300", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void PriorityBinding_children_validate_delay()
    {
        var fixture = Prepare("""
            <TextBox>
                <TextBox.Text>
                    <PriorityBinding>
                        <wx:Bind Path="Child.Count" Mode="Default" Delay="-1" />
                    </PriorityBinding>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Delay requires a nonnegative 32-bit integer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("UpdateSourceTrigger='Explicit'", "Set LostFocus or Explicit")]
    [InlineData("UpdateSourceTrigger='LostFocus'", "Set LostFocus or Explicit")]
    [InlineData("Delay='300'", "Set Delay")]
    public void MultiBinding_children_require_parent_for_explicit_lost_focus_or_delay(string option, string message)
    {
        var fixture = Prepare($"""
            <TextBox>
                <TextBox.Text>
                    <MultiBinding>
                        <wx:Bind Path="Child.Count" Mode="TwoWay" {option} />
                    </MultiBinding>
                </TextBox.Text>
            </TextBox>
            """);

        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            message + " on the parent MultiBinding", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_does_not_change_the_scope_of_style_setter_bindings()
    {
        var fixture = Prepare("""
            <UserControl.Resources>
                <Style TargetType="TextBox" x:DataType="local:WriteRoot">
                    <Setter Property="Text" Value="{wx:Bind Child.Count, Mode=Default}" />
                </Style>
            </UserControl.Resources>
            """);
        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=Default requires a direct dependency-property binding", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_only_factories_do_not_emit_a_write_helper()
    {
        var fixture = Prepare("<TextBlock Text=\"{wx:Bind Child.Count}\" />");

        fixture.AssertSuccess(1);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OneTime")]
    [InlineData("OneWay")]
    [InlineData("TwoWay")]
    public void Transfer_notification_flags_are_preserved_on_the_native_binding(string mode)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind Child.Count, Mode=" + mode +
            ", NotifyOnSourceUpdated=False, NotifyOnTargetUpdated=True}\" />");

        fixture.AssertSuccess(1);
        Assert.Contains("NotifyOnSourceUpdated = false", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("NotifyOnTargetUpdated = true", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void TwoWay_passes_milliseconds_to_native_binding(int milliseconds)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind Child.Count, Mode=TwoWay, Delay=" + milliseconds + "}\" />");

        fixture.AssertSuccess(1);
        Assert.Contains($"Delay = {milliseconds}", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""TargetNullValue=\{x:Null\}""", "TargetNullValue = \"{x:Null}\"")]
    [InlineData("""TargetNullValue='{x:Null}'""", "TargetNullValue = null")]
    [InlineData("TargetNullValue={x:Null}", "TargetNullValue = null")]
    [InlineData("""TargetNullValue='{}{x:Null}'""", "TargetNullValue = \"{x:Null}\"")]
    [InlineData("""TargetNullValue=\{\}pending""", "TargetNullValue = \"{}pending\"")]
    [InlineData("""FallbackValue=\{waiting\}""", "FallbackValue = \"{waiting}\"")]
    [InlineData("""StringFormat=\{0:D3\}""", "StringFormat = \"{0:D3}\"")]
    public void TwoWay_uses_lexical_braces_to_classify_literals(string option, string expected)
    {
        var fixture = Prepare("<TextBox Text=\"{wx:Bind Child.Count, Mode=TwoWay, " + option + "}\" />");

        fixture.AssertSuccess(1);
        Assert.Contains(expected, fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void An_escaped_compiler_marker_inside_stock_binding_is_left_to_Wpf()
    {
        var fixture = Prepare("""
            <TextBlock Text="{Binding Child.Count, FallbackValue=\{wx:Bind Display text\}}" />
            """);

        fixture.AssertSuccess(0);
        Assert.Contains("""FallbackValue=\{wx:Bind Display text\}""", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Attached_two_way_binding_emits_the_writable_descriptor()
    {
        var fixture = Prepare("""
            <TextBlock Grid.Column="{wx:Bind Child.Count, Mode=TwoWay}" Grid.Row="{wx:Bind Child.Count}" />
            """);

        fixture.AssertSuccess(2);
        Assert.Contains("private sealed class __WXSG_WritableProperty<", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void An_obsolete_setter_is_reported_on_two_way_xaml_but_does_not_prevent_reading()
    {
        var read = Prepare("""<TextBox Text="{wx:Bind Child.ImportedCount, Mode=OneWay}" />""");
        read.AssertSuccess(1);

        var write = Prepare("""<TextBox Text="{wx:Bind Child.ImportedCount, Mode=TwoWay}" />""");
        var error = AssertBindingFailure(write);
        Assert.Contains("Path 'Child.ImportedCount' cannot be written", error.Message, StringComparison.Ordinal);
        Assert.Contains("Apply an adjustment instead.", error.Message, StringComparison.Ordinal);

        var serial = new WpfNativeBindingCompiler(useBatchedValidation: false)
            .Prepare(write.Input, write.Compilation, write.Options, TestContext.Current.CancellationToken);
        Assert.Equal(error, AssertBindingFailure(write with { Result = serial }));
    }

    [Fact]
    public void Plain_inherited_attached_owner_alias_keeps_the_original_setter()
    {
        var fixture = Prepare("""<TextBlock local:LayoutAlias.Column="{wx:Bind Child.Count, Mode=TwoWay}" />""");

        fixture.AssertSuccess(1);
        Assert.Contains("private sealed class __WXSG_WritableProperty<", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GetterShadowAlias.Column")]
    [InlineData("FieldShadowAlias.Column")]
    [InlineData("GetterOnlyAlias.Locked")]
    public void Inherited_owner_alias_cannot_bypass_attached_member_boundaries(string member)
    {
        var fixture = Prepare("<TextBlock local:" + member + "=\"{wx:Bind Child.Count, Mode=TwoWay}\" />");

        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError &&
            diagnostic.Message.Contains("writable dependency property", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""<local:KeyedIndicator Count="{wx:Bind Child.Count, Mode=OneWay}" />""")]
    [InlineData("""<local:KeyedIndicator Count="{wx:Bind Child.Count, Mode=TwoWay}" />""")]
    [InlineData("""<TextBlock local:KeyedIndicators.Count="{wx:Bind Child.Count, Mode=TwoWay}" />""")]
    public void A_public_setter_using_a_private_key_does_not_make_the_target_bindable(string markup)
    {
        var fixture = Prepare(markup);

        fixture.AssertFailure("WXSG0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Contains("writable dependency property", error.Message, StringComparison.Ordinal);
    }

    private static NativeFixture Prepare(string markup, string sourceType = "WriteRoot")
        => NativeTestSchema.Prepare(markup, dataType: "local:" + sourceType, extraSource: Models);

    private static XamlToCSharpGenerator.Core.Models.DiagnosticInfo AssertBindingFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("WXSG0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Equal(fixture.Input.Text.Split('\n')[1].IndexOf("Text=", StringComparison.Ordinal) + 1, error.Column);
        return error;
    }
}
