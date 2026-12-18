using System;
using System.Linq;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTwoWayBindingTests
{
    private const string DependencySources = """
        using System.Windows;
        namespace NativePrepareFixture;
        public class Picker : System.Windows.Controls.UserControl
        {
            public static readonly DependencyProperty SelectedFileProperty =
                DependencyProperty.Register(nameof(SelectedFile), typeof(string), typeof(Picker));
            public string SelectedFile => (string)GetValue(SelectedFileProperty);
            public static readonly DependencyProperty ChildProperty =
                DependencyProperty.Register(nameof(Child), typeof(Picker), typeof(Picker));
            public Picker Child => (Picker)GetValue(ChildProperty);
            private static readonly DependencyPropertyKey LockedKey =
                DependencyProperty.RegisterReadOnly(nameof(Locked), typeof(string), typeof(Picker), new PropertyMetadata(""));
            public static readonly DependencyProperty LockedProperty = LockedKey.DependencyProperty;
            public string Locked => (string)GetValue(LockedProperty);
            public string ClrOnly => "";
        }
        public sealed class FinalPicker : Picker
        {
            private static readonly DependencyPropertyKey FinalLockedKey =
                DependencyProperty.RegisterReadOnly(nameof(FinalLocked), typeof(string), typeof(FinalPicker), new PropertyMetadata(""));
            public static readonly DependencyProperty FinalLockedProperty = FinalLockedKey.DependencyProperty;
            public string FinalLocked => (string)GetValue(FinalLockedProperty);
            public static readonly DependencyProperty AlternateField =
                DependencyProperty.Register(nameof(Locked), typeof(string), typeof(FinalPicker));
        }
        public sealed class OpaquePicker : DependencyObject
        {
            public static readonly DependencyProperty ValueProperty = RegisterValue();
            private static DependencyProperty RegisterValue() => DependencyProperty.Register("Value", typeof(string), typeof(OpaquePicker));
            public string Value => (string)GetValue(ValueProperty);
        }
        """;

    [Theory]
    [InlineData("SelectedFile", "Default")]
    [InlineData("SelectedFile", "TwoWay")]
    [InlineData("SelectedFile", "OneWayToSource")]
    [InlineData("Child.SelectedFile", "OneWay")]
    [InlineData("Locked", "OneWay")]
    public void Ambient_dependency_properties_use_a_named_WPF_path(string path, string mode)
    {
        var fixture = NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind {{path}}, Mode={{mode}}, FallbackValue=initial}" />""",
            dataType: "local:Picker", extraSource: DependencySources);
        fixture.AssertSuccess(1);
        Assert.Contains("PropertyPath(\"" + path + "\", (object[])null)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("WritableProperty<", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("RelativeSource =", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local:Picker", "Locked", "TwoWay")]
    [InlineData("local:FinalPicker", "Locked", "Default")]
    [InlineData("local:FinalPicker", "Locked", "OneWayToSource")]
    [InlineData("TextBox", "Text", "TwoWay")]
    public void Ambient_dependency_property_writes_use_runtime_registration_when_writability_is_unknown(
        string type, string path, string mode)
    {
        var fixture = NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind {{path}}, Mode={{mode}}}" />""",
            dataType: type, extraSource: DependencySources);
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("Picker", "ClrOnly", "OneWay", "registered dependency property")]
    [InlineData("Picker", "Child.ClrOnly", "OneWay", "registered dependency property")]
    [InlineData("OpaquePicker", "Value", "OneWay", "registered dependency property")]
    [InlineData("Picker", "SelectedFiel", "OneWay", "SelectedFiel")]
    [InlineData("FinalPicker", "FinalLocked", "TwoWay", "read-only WPF dependency property")]
    [InlineData("FinalPicker", "FinalLocked", "Default", "read-only WPF dependency property")]
    public void Ambient_dependency_properties_require_a_checked_registration_and_writable_endpoint(
        string type, string path, string mode, string reason)
    {
        var fixture = NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind {{path}}, Mode={{mode}}}" />""",
            dataType: "local:" + type, extraSource: DependencySources);
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.Equal(2, error.Line);
        Assert.Equal(10, error.Column);
    }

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
                public bool Flag { get; set; }
                public bool ReadOnlyFlag => Flag;
                public System.DateTime DisplayDate { get; set; }
                public System.DateTime ReadOnlyDisplayDate => DisplayDate;
                public System.DateTime? DueDate { get; set; }
                public System.DateTime? ReadOnlyDueDate => DueDate;
                public double ReadOnlyRatio => 1;
                public string ReadOnlyText => "Caption";
                public System.Windows.Controls.CalendarMode ReadOnlyCalendarMode => System.Windows.Controls.CalendarMode.Month;
                public System.Windows.Controls.ExpandDirection ReadOnlyDirection => System.Windows.Controls.ExpandDirection.Down;
                public System.Windows.WindowState ReadOnlyWindowState => System.Windows.WindowState.Normal;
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
        fixture.AssertFailure("TX0215");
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
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=OneWayToSource requires a direct dependency-property binding", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("TextBox", "Text", "Child.ReadOnly")]
    [InlineData("TextBox", "Text", "Child.PrivateSet")]
    [InlineData("TextBox", "Text", "Child.InitOnly")]
    [InlineData("MenuItem", "IsChecked", "Child.ReadOnlyFlag")]
    public void TwoWay_requires_a_public_non_init_leaf_setter(string control, string property, string path)
    {
        var fixture = Prepare($"<{control} {property}=\"{{wx:Bind {path}, Mode=TwoWay}}\" />");

        var error = AssertBindingFailure(fixture, property);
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

    [Theory]
    [InlineData("TextBox", "Text", "Child.ReadOnly", "")]
    [InlineData("TextBox", "Text", "Child.PrivateSet", ", Mode=Default")]
    [InlineData("TextBox", "Text", "Child.InitOnly", ", Mode=Default")]
    [InlineData("Border", "Selector.IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("Border", "Selector.IsSelected", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("TabControl", "SelectedIndex", "Child.ReadOnly", "")]
    [InlineData("TabControl", "SelectedItem", "Child.ReadOnly", "")]
    [InlineData("TabControl", "SelectedValue", "Child.ReadOnly", "")]
    [InlineData("DataGrid", "SelectedIndex", "Child.ReadOnly", "")]
    [InlineData("DataGrid", "SelectedItem", "Child.ReadOnly", "")]
    [InlineData("DataGrid", "SelectedValue", "Child.ReadOnly", "")]
    [InlineData("Calendar", "SelectedDate", "Child.ReadOnlyDueDate", ", Mode=Default")]
    [InlineData("Expander", "IsExpanded", "Child.ReadOnlyFlag", "")]
    [InlineData("TreeViewItem", "IsSelected", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("ScrollBar", "Value", "Child.ReadOnly", "")]
    [InlineData("MenuItem", "IsChecked", "Child.ReadOnlyFlag", "")]
    [InlineData("MenuItem", "IsChecked", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("Popup", "IsOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("Popup", "IsOpen", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("ContextMenu", "IsOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("ContextMenu", "IsOpen", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("ToolTip", "IsOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("ToolTip", "IsOpen", "Child.ReadOnlyFlag", ", Mode=Default")]
    [InlineData("ListBoxItem", "IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("ListViewItem", "IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("ComboBoxItem", "IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("TabItem", "IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("DataGridRow", "IsSelected", "Child.ReadOnlyFlag", "")]
    [InlineData("Calendar", "DisplayDate", "Child.ReadOnlyDisplayDate", "")]
    [InlineData("DatePicker", "DisplayDate", "Child.ReadOnlyDisplayDate", "")]
    [InlineData("ProgressBar", "Value", "Child.ReadOnly", "")]
    [InlineData("ComboBox", "IsDropDownOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("DatePicker", "IsDropDownOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("Calendar", "DisplayDateStart", "Child.ReadOnlyDueDate", "")]
    [InlineData("DatePicker", "DisplayDateEnd", "Child.ReadOnlyDueDate", "")]
    [InlineData("Calendar", "DisplayMode", "Child.ReadOnlyCalendarMode", "")]
    [InlineData("Slider", "SelectionStart", "Child.ReadOnlyRatio", "")]
    [InlineData("MenuItem", "IsSubmenuOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("ToolBar", "IsOverflowOpen", "Child.ReadOnlyFlag", "")]
    [InlineData("Expander", "ExpandDirection", "Child.ReadOnlyDirection", "")]
    [InlineData("DocumentViewer", "Zoom", "Child.ReadOnlyRatio", "")]
    [InlineData("Run", "Text", "Child.ReadOnlyText", "")]
    [InlineData("DatePickerTextBox", "Text", "Child.ReadOnlyText", "")]
    [InlineData("Track", "Value", "Child.ReadOnlyRatio", "")]
    [InlineData("Window", "WindowState", "Child.ReadOnlyWindowState", "")]
    [InlineData("NavigationWindow", "WindowState", "Child.ReadOnlyWindowState", "")]
    public void A_stock_two_way_default_requires_a_writable_leaf(string control, string property, string path, string mode)
    {
        var fixture = Prepare($"<{control} {property}=\"{{wx:Bind {path}{mode}}}\" />");

        var error = AssertBindingFailure(fixture, property);
        Assert.Contains("public, non-init setter", error.Message, StringComparison.Ordinal);
        Assert.Contains("Use Mode=OneWay to display the value", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TextBox", "Text", "Child.ReadOnly")]
    [InlineData("TabControl", "SelectedIndex", "Child.ReadOnly")]
    [InlineData("DataGrid", "SelectedItem", "Child.ReadOnly")]
    [InlineData("Calendar", "SelectedDate", "Child.ReadOnlyDueDate")]
    [InlineData("Expander", "IsExpanded", "Child.ReadOnlyFlag")]
    [InlineData("TreeViewItem", "IsSelected", "Child.ReadOnlyFlag")]
    [InlineData("ScrollBar", "Value", "Child.ReadOnly")]
    [InlineData("MenuItem", "IsChecked", "Child.ReadOnlyFlag")]
    [InlineData("Popup", "IsOpen", "Child.ReadOnlyFlag")]
    [InlineData("ContextMenu", "IsOpen", "Child.ReadOnlyFlag")]
    [InlineData("ToolTip", "IsOpen", "Child.ReadOnlyFlag")]
    [InlineData("Calendar", "DisplayDate", "Child.ReadOnlyDisplayDate")]
    [InlineData("ProgressBar", "Value", "Child.ReadOnly")]
    [InlineData("Border", "Selector.IsSelected", "Child.ReadOnlyFlag")]
    [InlineData("ComboBox", "IsDropDownOpen", "Child.ReadOnlyFlag")]
    [InlineData("Calendar", "DisplayMode", "Child.ReadOnlyCalendarMode")]
    [InlineData("Slider", "SelectionStart", "Child.ReadOnlyRatio")]
    [InlineData("DocumentViewer", "Zoom", "Child.ReadOnlyRatio")]
    [InlineData("Run", "Text", "Child.ReadOnlyText")]
    [InlineData("Window", "WindowState", "Child.ReadOnlyWindowState")]
    public void OneWay_allows_a_read_only_leaf_on_a_stock_editable_target(string control, string property, string path)
    {
        var fixture = Prepare($"<{control} {property}=\"{{wx:Bind {path}, Mode=OneWay}}\" />");

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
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
    [InlineData("TextBlock", "MultiBinding", "Mode=\"TwoWay\"", "", "Child.ReadOnly", true, false)]
    [InlineData("TextBlock", "MultiBinding", "Mode=\"OneWayToSource\"", "", "Child.ReadOnly", true, false)]
    [InlineData("TextBox", "PriorityBinding", "", "", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "PriorityBinding", "", "Mode=\"Default\"", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "PriorityBinding", "", "Mode=\"OneWay\"", "Child.ReadOnly", true, false)]
    [InlineData("TextBox", "MultiBinding", "", "", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"OneWay\"", "", "Child.ReadOnly", true, false)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"twoWAY\"", "", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"TwoWay\"", "Mode=\"OneWay\"", "Child.ReadOnly", true, false)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"0\"", "", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"OneWayToSource\"", "", "Child.ReadOnly", false, false)]
    [InlineData("TextBox", "PriorityBinding", "", "", "Child.Count", true, true)]
    [InlineData("TextBox", "MultiBinding", "Mode=\"Default\"", "", "Child.Count", true, true)]
    public void Default_on_direct_aggregate_children_uses_the_proven_parent_write_mode(
        string target, string collection, string parentOptions, string childOptions, string path, bool success, bool writable)
    {
        var fixture = Prepare($"""
            <{target}>
                <{target}.Text>
                    <{collection} {parentOptions}>
                        <wx:Bind Path="{path}" {childOptions} />
                    </{collection}>
                </{target}.Text>
            </{target}>
            """);

        if (!success)
        {
            fixture.AssertFailure("TX0215");
            var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215");
            Assert.Contains("must end at a property with a public, non-init setter", error.Message, StringComparison.Ordinal);
            Assert.Contains("Mode=OneWay", error.Message, StringComparison.Ordinal);
            return;
        }

        fixture.AssertSuccess(1);
        Assert.Contains(childOptions.Contains("OneWay", StringComparison.Ordinal) ? "BindingMode.OneWay" : "BindingMode.Default",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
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

        fixture.AssertFailure("TX0215");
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

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Delay requires a nonnegative 32-bit integer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("UpdateSourceTrigger='Explicit'", "Set LostFocus or Explicit")]
    [InlineData("UpdateSourceTrigger='LostFocus'", "Set LostFocus or Explicit")]
    [InlineData("Delay='300'", "Set Delay")]
    [InlineData("Debounce='300'", "Set Delay")]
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

        fixture.AssertFailure("TX0215");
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
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=Default requires a direct dependency-property binding", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_one_way_factories_do_not_emit_a_write_helper()
    {
        var fixture = Prepare("<TextBlock Text=\"{wx:Bind Child.Count, Mode=OneWay}\" />");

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
    [InlineData("Mode=TwoWay, Debounce=0", 0)]
    [InlineData("Debounce=250", 250)]
    [InlineData("Mode=TwoWay, Debounce=125, UpdateSourceTrigger=PropertyChanged", 125)]
    [InlineData("Mode=TwoWay, UpdateSourceTrigger=PropertyChanged, Debounce=125", 125)]
    public void Debounce_emits_a_single_Wpf_delay_and_property_changed_trigger(string options, int milliseconds)
    {
        var fixture = Prepare($$"""
            <TextBox Text="{wx:Bind Child.Count, {{options}}}" />
            """);

        fixture.AssertSuccess(1);
        var source = fixture.Result.GeneratedSource;
        const string trigger = "UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.PropertyChanged";
        var index = source.IndexOf(trigger, StringComparison.Ordinal);
        Assert.True(index >= 0);
        Assert.Equal(index, source.LastIndexOf(trigger, StringComparison.Ordinal));
        Assert.Contains($"Delay = {milliseconds}", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Mode=TwoWay, Debounce=-1", "Debounce")]
    [InlineData("Mode=TwoWay, Debounce=2147483648", "Debounce")]
    [InlineData("Mode=TwoWay, Debounce=1.5", "Debounce")]
    [InlineData("Mode=TwoWay, Debounce=250, Delay=250", "Delay")]
    [InlineData("Mode=TwoWay, Delay=250, Debounce=250", "Delay")]
    [InlineData("Mode=TwoWay, Debounce=250, UpdateSourceTrigger=LostFocus", "UpdateSourceTrigger")]
    [InlineData("Mode=TwoWay, UpdateSourceTrigger=Explicit, Debounce=250", "UpdateSourceTrigger")]
    [InlineData("Mode=TwoWay, Debounce=250, Debounce=300", "Repeated options")]
    [InlineData("Mode=OneWay, Debounce=250", "Debounce")]
    public void Debounce_diagnoses_invalid_or_conflicting_options(string options, string message)
    {
        var fixture = Prepare($$"""
            <TextBox Text="{wx:Bind Child.Count, {{options}}}" />
            """);

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(message, StringComparison.Ordinal));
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

        fixture.AssertFailure("TX0215");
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

        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Contains("writable dependency property", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TextBox", "Text")]
    [InlineData("CheckBox", "IsChecked")]
    [InlineData("RadioButton", "IsChecked")]
    [InlineData("Primitives.ToggleButton", "IsChecked")]
    [InlineData("ComboBox", "SelectedItem")]
    [InlineData("ListView", "SelectedValue")]
    [InlineData("ListBox", "SelectedIndex")]
    [InlineData("TabControl", "SelectedIndex")]
    [InlineData("TabControl", "SelectedItem")]
    [InlineData("TabControl", "SelectedValue")]
    [InlineData("DataGrid", "SelectedIndex")]
    [InlineData("DataGrid", "SelectedItem")]
    [InlineData("DataGrid", "SelectedValue")]
    [InlineData("ComboBox", "Text")]
    [InlineData("Slider", "Value")]
    [InlineData("Primitives.ScrollBar", "Value")]
    [InlineData("Expander", "IsExpanded")]
    [InlineData("TreeViewItem", "IsSelected")]
    [InlineData("DatePicker", "SelectedDate")]
    [InlineData("Calendar", "SelectedDate")]
    [InlineData("MenuItem", "IsChecked")]
    [InlineData("ListBoxItem", "IsSelected")]
    [InlineData("ListViewItem", "IsSelected")]
    [InlineData("ComboBoxItem", "IsSelected")]
    [InlineData("TabItem", "IsSelected")]
    [InlineData("DataGridRow", "IsSelected")]
    [InlineData("Calendar", "DisplayDate")]
    [InlineData("DatePicker", "DisplayDate")]
    [InlineData("ProgressBar", "Value")]
    public void Omitted_mode_follows_native_metadata_on_stock_editable_targets(string control, string property)
    {
        var targetType = typeof(System.Windows.Controls.TextBox).Assembly.GetType(
            "System.Windows.Controls." + control, throwOnError: true)!;
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(targetType.TypeHandle);
        var field = targetType.GetField(property + "Property",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy);
        var dependencyProperty = Assert.IsType<System.Windows.DependencyProperty>(field?.GetValue(null));
        var metadata = Assert.IsType<System.Windows.FrameworkPropertyMetadata>(dependencyProperty.GetMetadata(targetType));
        Assert.True(metadata.BindsTwoWayByDefault);
        var controlName = control.Split('.')[^1];
        var path = property switch
        {
            "SelectedDate" => "Child.DueDate",
            "DisplayDate" => "Child.DisplayDate",
            "IsChecked" or "IsSelected" or "IsExpanded" => "Child.Flag",
            _ => "Child.Count"
        };
        var fixture = Prepare($"<{controlName} {property}=\"{{wx:Bind {path}}}\" />");

        fixture.AssertSuccess(1);
        Assert.Empty(fixture.Result.Diagnostics);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__WXSG_WritableProperty<global::NativePrepareFixture.WriteLeaf", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<TextBox Text="{wx:Bind Child.Count, Mode=OneWay}" />""")]
    [InlineData("""<TextBox Text="{wx:Bind Child.Count, Mode=Default}" />""")]
    [InlineData("""<TextBox Text="{wx:Bind Child.Count, Mode=TwoWay}" />""")]
    [InlineData("""<TextBlock Text="{wx:Bind Child.Count}" />""")]
    public void Explicit_modes_and_an_omitted_display_mode_compile_cleanly(string markup)
    {
        var fixture = Prepare(markup);

        fixture.AssertSuccess(1);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Fact]
    public void An_application_control_can_share_a_stock_control_name()
    {
        const string customControl = """
            namespace System.Windows.Controls
            {
                public sealed class DatePicker : TextBlock
                {
                    public static readonly DependencyProperty SelectedDateProperty =
                        DependencyProperty.Register(nameof(SelectedDate), typeof(int), typeof(DatePicker),
                            new FrameworkPropertyMetadata(0));

                    public int SelectedDate
                    {
                        get => (int)GetValue(SelectedDateProperty);
                        set => SetValue(SelectedDateProperty, value);
                    }
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare(
            """<app:DatePicker xmlns:app="clr-namespace:System.Windows.Controls" SelectedDate="{wx:Bind Child.ReadOnly}" />""",
            dataType: "local:WriteRoot", extraSource: Models + customControl);

        fixture.AssertSuccess(1);
        Assert.Empty(fixture.Result.Diagnostics);
    }

    [Theory]
    [InlineData("TextBox", "Text", "ReadOnly")]
    [InlineData("MenuItem", "IsChecked", "ReadOnlyFlag")]
    public void Default_leaves_custom_target_metadata_to_wpf(string stockControl, string property, string path)
    {
        var customControl = $$"""
            namespace NativePrepareFixture
            {
                public sealed class DisplayEditor : System.Windows.Controls.{{stockControl}}
                {
                    static DisplayEditor() => {{property}}Property.OverrideMetadata(typeof(DisplayEditor), new DisplayMetadata());

                    private sealed class DisplayMetadata : System.Windows.FrameworkPropertyMetadata
                    {
                        protected override void Merge(System.Windows.PropertyMetadata baseMetadata,
                            System.Windows.DependencyProperty property)
                        {
                            base.Merge(baseMetadata, property);
                            BindsTwoWayByDefault = false;
                        }
                    }
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare(
            $$"""<local:DisplayEditor {{property}}="{wx:Bind Child.{{path}}}" />""",
            dataType: "local:WriteRoot", extraSource: Models + customControl);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void A_custom_attached_text_property_does_not_use_the_stock_textbox_default()
    {
        const string attachedOwner = """
            namespace NativePrepareFixture
            {
                public static class DisplayText
                {
                    public static readonly System.Windows.DependencyProperty TextProperty =
                        System.Windows.DependencyProperty.RegisterAttached("Text", typeof(int), typeof(DisplayText),
                            new System.Windows.FrameworkPropertyMetadata(0));
                    public static int GetText(System.Windows.DependencyObject owner) => (int)owner.GetValue(TextProperty);
                    public static void SetText(System.Windows.DependencyObject owner, int value) => owner.SetValue(TextProperty, value);
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare(
            """<TextBox local:DisplayText.Text="{wx:Bind Child.ReadOnly}" />""",
            dataType: "local:WriteRoot", extraSource: Models + attachedOwner);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void A_qualified_stock_selector_alias_keeps_default_write_validation()
    {
        var fixture = Prepare("""
            <Border xmlns:wpf="clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework"
                    wpf:Selector.IsSelected="{wx:Bind Child.ReadOnlyFlag}" />
            """);

        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, issue => issue.IsError);
        Assert.Equal(3, diagnostic.Line);
        Assert.Equal(9, diagnostic.Column);
        Assert.Contains("Use Mode=OneWay", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "BindingMode.Default")]
    [InlineData(", Mode=TwoWay", "BindingMode.TwoWay")]
    public void Attached_selector_binding_keeps_stock_mode_and_writer(string mode, string emittedMode)
    {
        var metadata = Assert.IsType<System.Windows.FrameworkPropertyMetadata>(
            System.Windows.Controls.Primitives.Selector.IsSelectedProperty.GetMetadata(typeof(System.Windows.Controls.Border)));
        Assert.True(metadata.BindsTwoWayByDefault);
        Assert.Equal(System.Windows.Data.UpdateSourceTrigger.PropertyChanged, metadata.DefaultUpdateSourceTrigger);

        var fixture = Prepare("<Border Selector.IsSelected=\"{wx:Bind Child.Flag" + mode + "}\" />");

        fixture.AssertSuccess(1);
        Assert.Contains(emittedMode, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Flag = __value", fixture.Result.GeneratedSource,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Border", "Selector.IsSelected", "ElementName=SelectionHost")]
    [InlineData("CheckBox", "IsChecked", "ElementName=SelectionHost")]
    [InlineData("Border", "Selector.IsSelected",
        "RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type local:SelectionSource}}")]
    public void Default_allows_runtime_lookup_on_unsealed_explicit_source_paths(string target, string member, string source)
    {
        const string model = """
            namespace NativePrepareFixture
            {
                public sealed class SelectionSource : System.Windows.Controls.ContentControl
                {
                    public SelectionModel Polymorphic => new WritableSelectionModel();
                    public FixedSelectionModel Exact => new();
                }

                public class SelectionModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public bool Flag => false;
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }

                public sealed class WritableSelectionModel : SelectionModel
                {
                    public new bool Flag { get; set; }
                }

                public sealed class FixedSelectionModel : SelectionModel { }
            }
            """;
        NativeFixture Bind(string path, string mode = "") => NativeTestSchema.Prepare(
            "<local:SelectionSource x:Name=\"SelectionHost\"><" + target + " " + member + "=\"{wx:Bind " +
            path + ", " + source + mode + "}\" /></local:SelectionSource>",
            dataType: null, extraSource: model);

        var polymorphic = Bind("Polymorphic.Flag");
        polymorphic.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", polymorphic.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("PropertyPath(\"Polymorphic.Flag\", (object[])null)", polymorphic.Result.GeneratedSource,
            StringComparison.Ordinal);
        Bind("Exact.Flag").AssertFailure("TX0215");
        Bind("Polymorphic.Flag", ", Mode=TwoWay").AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("<local:CustomSelectionBorder Selector.IsSelected='{wx:Bind Child.ReadOnlyFlag}' />")]
    [InlineData("<Border local:Selector.IsSelected='{wx:Bind Child.ReadOnlyFlag}' />")]
    public void Custom_selection_metadata_keeps_WPF_default_resolution(string markup)
    {
        const string controls = """
            namespace NativePrepareFixture
            {
                public sealed class CustomSelectionBorder : System.Windows.Controls.Border { }

                public static class Selector
                {
                    public static readonly System.Windows.DependencyProperty IsSelectedProperty =
                        System.Windows.DependencyProperty.RegisterAttached("IsSelected", typeof(bool), typeof(Selector),
                            new System.Windows.FrameworkPropertyMetadata(false));

                    public static bool GetIsSelected(System.Windows.DependencyObject target) => (bool)target.GetValue(IsSelectedProperty);
                    public static void SetIsSelected(System.Windows.DependencyObject target, bool value) => target.SetValue(IsSelectedProperty, value);
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:WriteRoot", extraSource: Models + controls);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode.Default", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    private static NativeFixture Prepare(string markup, string sourceType = "WriteRoot")
        => NativeTestSchema.Prepare(markup, dataType: "local:" + sourceType, extraSource: Models);

    private static XamlToCSharpGenerator.Core.Models.DiagnosticInfo AssertBindingFailure(NativeFixture fixture, string property = "Text")
    {
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Equal(fixture.Input.Text.Split('\n')[1].IndexOf(property + "=", StringComparison.Ordinal) + 1, error.Column);
        return error;
    }
}
