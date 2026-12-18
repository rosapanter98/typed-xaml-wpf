using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeColumnCompiledBindingTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public class PlainColumnRow {
            public virtual PlainColumnChild Child => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class PlainColumnChild {
            public virtual string? Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class RuntimeColumnRow : PlainColumnRow {
            public override PlainColumnChild Child => new RuntimeColumnChild();
          }
          public class RuntimeColumnChild : PlainColumnChild { public override string? Name => "leaf"; }
          public class EditableColumnRow : System.ComponentModel.INotifyPropertyChanged {
            public int Quantity { get; set; }
            public int ReadOnlyQuantity => Quantity;
            public bool? Inspected { get; set; }
            public System.Uri? ManifestUri { get; set; }
            public string ManifestLabel { get; set; } = "";
            public string ReceiptCapture { set => CapturedReceipt = value; }
            public string CapturedReceipt { get; private set; } = "";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
          }
          public static class ConverterParameters { public static object Marker { get; } = new object(); }
          public class DerivedTextColumn : System.Windows.Controls.DataGridTextColumn { }
          public class DerivedCheckBoxColumn : System.Windows.Controls.DataGridCheckBoxColumn { }
          public class HiddenHyperlinkContentColumn : System.Windows.Controls.DataGridHyperlinkColumn {
            public new System.Windows.Data.BindingBase? ContentBinding { get; set; }
          }
          public class HiddenClipboardColumn : System.Windows.Controls.DataGridTemplateColumn {
            public new System.Windows.Data.BindingBase? ClipboardContentBinding { get; set; }
          }
          public class HiddenComboBoxBindingColumn : System.Windows.Controls.DataGridComboBoxColumn {
            public new System.Windows.Data.BindingBase? SelectedValueBinding { get; set; }
          }
          public class HiddenCheckBoxBindingColumn : System.Windows.Controls.DataGridCheckBoxColumn {
            public new System.Windows.Data.BindingBase? Binding { get; set; }
          }
          public class HiddenBindingColumn : System.Windows.Controls.DataGridTextColumn {
            public new System.Windows.Data.BindingBase? Binding { get; set; }
          }
          public class HiddenSortColumn : System.Windows.Controls.DataGridTextColumn {
            public new string SortMemberPath { get; set; } = "";
          }
          public class NewSortRegistrationColumn : System.Windows.Controls.DataGridTextColumn {
            public new static readonly System.Windows.DependencyProperty SortMemberPathProperty =
              System.Windows.DependencyProperty.Register("SortMemberPath", typeof(string), typeof(NewSortRegistrationColumn));
          }
          public class SortAliasColumn : System.Windows.Controls.DataGridTextColumn {
            public new static readonly System.Windows.DependencyProperty SortMemberPathProperty =
              System.Windows.Controls.DataGridColumn.SortMemberPathProperty;
          }
          public class SortAddOwnerColumn : System.Windows.Controls.DataGridTextColumn {
            public new static readonly System.Windows.DependencyProperty SortMemberPathProperty =
              System.Windows.Controls.DataGridColumn.SortMemberPathProperty.AddOwner(typeof(SortAddOwnerColumn));
          }
        }
        """;

    [Fact]
    public void Direct_one_way_text_column_binding_uses_the_grid_row_contract_and_preserves_plain_sort_path()
    {
        var fixture = Prepare(Column("{wx:Bind Name, Mode=OneWay}"));
        var (_, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneWay, binding.Mode);
        var step = Assert.Single(Steps(binding));
        Assert.Equal("NativePrepareFixture.ChildModel", step.ComponentType.FullName);
        Assert.Equal("Name", step.Name);
        Assert.True(step.IsReadOnly);
        Assert.True(typeof(INotifyPropertyChanged).IsAssignableFrom(step.ComponentType));
        var prepared = PreparedColumn(fixture);
        Assert.Equal("Name", (string?)prepared.Attribute("SortMemberPath"));
        // A real WPF column must sort by the CLR path, not the descriptor placeholder '(0)'.
        var column = new DataGridTextColumn { Binding = binding, SortMemberPath = (string)prepared.Attribute("SortMemberPath")! };
        Assert.Same(binding, column.Binding);
        Assert.Equal("Name", column.SortMemberPath);
        Assert.Same(binding, column.ClipboardContentBinding);
        Assert.True(column.IsReadOnly);
        var clipboard = new Binding("Other"); column.ClipboardContentBinding = clipboard;
        Assert.Same(clipboard, column.ClipboardContentBinding);
        Assert.Same(binding, column.Binding);
        Assert.Null(Application.Current);
    }

    [Fact]
    public void OneTime_poco_path_keeps_native_format_null_options_and_normalized_nested_sort_path()
    {
        var fixture = Prepare(Column("{wx:Bind @Child.@Name, Mode=OneTime, FallbackValue=missing, TargetNullValue={x:Null}, StringFormat='{}{0}'}"), "local:PlainColumnRow");
        var (assembly, binding) = Factory(fixture);
        // Literal option order is a publication identity contract across separate compiler processes.
        var fallback = fixture.Result.GeneratedSource.IndexOf("FallbackValue = \"missing\"", StringComparison.Ordinal);
        var format = fixture.Result.GeneratedSource.IndexOf("StringFormat = \"{0}\"", StringComparison.Ordinal);
        var targetNull = fixture.Result.GeneratedSource.IndexOf("TargetNullValue = null", StringComparison.Ordinal);
        Assert.True(fallback >= 0 && fallback < format && format < targetNull, "Emit literal options in canonical ordinal key order.");
        var permuted = Prepare(Column("{wx:Bind @Child.@Name, StringFormat='{}{0}', TargetNullValue={x:Null}, FallbackValue=missing, Mode=OneTime}"), "local:PlainColumnRow");
        var (_, reorderedBinding) = Factory(permuted);
        Assert.Equal(fixture.Result.GeneratedSource, permuted.Result.GeneratedSource);
        Assert.Equal(binding.Mode, reorderedBinding.Mode);
        Assert.Equal(binding.FallbackValue, reorderedBinding.FallbackValue);
        Assert.Equal(binding.TargetNullValue, reorderedBinding.TargetNullValue);
        Assert.Equal(binding.StringFormat, reorderedBinding.StringFormat);
        Assert.Equal(BindingMode.OneTime, binding.Mode);
        Assert.Equal("missing", binding.FallbackValue);
        Assert.Null(binding.TargetNullValue);
        Assert.Equal("{0}", binding.StringFormat);
        Assert.Equal("(0).(1)", binding.Path.Path);
        Assert.Equal("Child.Name", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
        var steps = Steps(binding);
        Assert.Equal(new[] { "Child", "Name" }, steps.Select(step => step.Name));
        Assert.All(steps, step => { Assert.True(step.IsReadOnly); Assert.False(step.SupportsChangeEvents); });
        var plain = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.PlainColumnRow", true)!)!;
        Assert.Throws<InvalidOperationException>(() => steps[0].GetValue(plain));
        var runtime = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RuntimeColumnRow", true)!)!;
        Assert.Equal("leaf", steps[1].GetValue(steps[0].GetValue(runtime)!));
        Assert.Same(DependencyProperty.UnsetValue, steps[0].GetValue(new object()));
        Assert.Null(Application.Current);
    }

    [Fact]
    public void An_own_column_hint_overrides_the_shared_row_hint()
    {
        var fixture = Prepare(Column(extra: " x:DataType=\"local:ChildModel\""), "local:ParentModel");
        var (_, binding) = Factory(fixture);
        Assert.Equal("NativePrepareFixture.ChildModel", Assert.Single(Steps(binding)).ComponentType.FullName);
    }

    [Theory]
    [InlineData("", "TX0215")]
    [InlineData("local:MissingRow", "TX0200")]
    public void Empty_or_invalid_own_hints_never_fall_back_to_the_grid_hint(string hint, string id)
    {
        var fixture = Prepare(Column(extra: " x:DataType=\"" + hint + "\""));
        if (id == "TX0200")
        {
            fixture.AssertFailure(id);
            var errors = fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError).ToArray();
            Assert.Equal(new[] { "TX0200", "TX0215" }, errors.Select(error => error.Id));
            // Class-backed unresolved model diagnostics retain the existing owning-object location.
            var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
                .Where(node => (string?)node.Attribute(XName.Get("DataType", NativeTestSchema.Xaml)) == hint));
            var location = (IXmlLineInfo)owner;
            Assert.Equal(fixture.Input.FilePath, errors[0].FilePath);
            Assert.Equal(location.LineNumber, errors[0].Line);
            Assert.Equal(location.LinePosition, errors[0].Column);
            AssertLocation(fixture, errors[1], "Binding", "{wx:Bind Name}");
        }
        else AssertFailure(fixture, id, "Binding", "{wx:Bind Name}");
    }

    [Fact]
    public void A_root_model_with_the_same_property_does_not_supply_a_missing_column_row_contract()
    {
        var fixture = NativeTestSchema.Prepare("<DataGrid><DataGrid.Columns>" + Column()
            + "</DataGrid.Columns></DataGrid>", dataType: "local:Model", extraSource: Models);
        AssertFailure(fixture, "TX0215", "Binding", "{wx:Bind Name}");
    }
    [Fact]
    public void A_derived_text_column_with_the_inherited_binding_property_is_supported()
    {
        var fixture = Prepare(Column(type: "local:DerivedTextColumn"));
        var (_, binding) = Factory(fixture);
        Assert.Equal("Name", Assert.Single(Steps(binding)).Name);
        Assert.Equal("Name", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Fact]
    public void A_hidden_clr_binding_property_is_not_the_canonical_text_column_sink()
        => AssertFailure(Prepare(Column(type: "local:HiddenBindingColumn")), "TX0215", "Binding", "{wx:Bind Name}");

    [Theory]
    [InlineData("DataGridTextColumn", "Header")]
    [InlineData("local:HiddenClipboardColumn", "ClipboardContentBinding")]
    [InlineData("local:HiddenHyperlinkContentColumn", "ContentBinding")]
    [InlineData("local:HiddenCheckBoxBindingColumn", "Binding")]
    public void Other_column_sinks_keep_their_existing_compiled_binding_exclusion(string type, string property)
        => AssertFailure(Prepare("<" + type + " x:DataType=\"local:ChildModel\" " + property + "=\"{wx:Bind Name}\" />"),
            "TX0215", property, "{wx:Bind Name}");

    [Theory]
    [InlineData("DataGridTextColumn", "Binding", "Quantity", "PriorityBinding")]
    [InlineData("DataGridCheckBoxColumn", "Binding", "Inspected", "MultiBinding")]
    [InlineData("DataGridHyperlinkColumn", "Binding", "ManifestUri", "PriorityBinding")]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding", "ManifestLabel", "MultiBinding")]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding", "Quantity", "PriorityBinding")]
    [InlineData("DataGridComboBoxColumn", "TextBinding", "ManifestLabel", "PriorityBinding")]
    public void Primary_column_binding_collections_compile_writable_row_children(
        string type, string member, string path, string collection)
    {
        var fixture = Prepare($$"""
            <{{type}}>
              <{{type}}.{{member}}>
                <{{collection}}><wx:Bind Path="{{path}}" Mode="TwoWay" /></{{collection}}>
              </{{type}}.{{member}}>
            </{{type}}>
            """, "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);

        var step = Assert.Single(Steps(binding));
        Assert.Equal("NativePrepareFixture.EditableColumnRow", step.ComponentType.FullName);
        Assert.Equal(path, step.Name);
        Assert.False(step.IsReadOnly);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("MultiBinding", "Quantity", BindingMode.OneWay, false, false)]
    [InlineData("MultiBinding", "Quantity", BindingMode.OneTime, true, false)]
    [InlineData("MultiBinding", "ReadOnlyQuantity", BindingMode.OneWay, false, true)]
    [InlineData("PriorityBinding", "Quantity", BindingMode.OneWay, false, true)]
    public void Column_multibinding_reads_keep_an_optional_writer_for_the_clipboard_clone(
        string collection, string path, BindingMode mode, bool explicitChildren, bool isReadOnly)
    {
        var child = $"<wx:Bind Path='{path}' Mode='{mode}' />";
        var children = explicitChildren ? $"<{collection}.Bindings>{child}</{collection}.Bindings>" : child;
        var fixture = Prepare($$"""
            <DataGridCheckBoxColumn>
              <DataGridCheckBoxColumn.Binding>
                <{{collection}}>{{children}}</{{collection}}>
              </DataGridCheckBoxColumn.Binding>
            </DataGridCheckBoxColumn>
            """, "local:EditableColumnRow");

        var (_, binding) = Factory(fixture);
        Assert.Equal(mode, binding.Mode);
        Assert.Equal(isReadOnly, Assert.Single(Steps(binding)).IsReadOnly);
    }

    [Fact]
    public void Column_collection_child_retains_native_converter_attributes_in_its_own_xml_scope()
    {
        var fixture = Prepare("""
            <DataGridComboBoxColumn>
              <DataGridComboBoxColumn.SelectedItemBinding>
                <MultiBinding>
                  <wx:Bind xmlns:opt="http://schemas.microsoft.com/winfx/2006/xaml" Path="ManifestLabel"
                           Converter="{StaticResource SupplierAlias}"
                           ConverterParameter="{opt:Static local:ConverterParameters.Marker}" />
                </MultiBinding>
              </DataGridComboBoxColumn.SelectedItemBinding>
            </DataGridComboBoxColumn>
            """, "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);

        var prepared = Assert.Single(PreparedColumn(fixture).Descendants().Where(element => element.Attribute("Id") is not null));
        Assert.Equal("{StaticResource SupplierAlias}", (string?)prepared.Attribute("Converter"));
        Assert.Contains("ConverterParameters.Marker", (string?)prepared.Attribute("ConverterParameter"), StringComparison.Ordinal);
        Assert.Equal("http://schemas.microsoft.com/winfx/2006/xaml", prepared.GetNamespaceOfPrefix("opt")?.NamespaceName);
        Assert.Equal("ManifestLabel", Assert.Single(Steps(binding)).Name);
    }

    [Fact]
    public void Column_binding_preserves_escaped_quotes_in_format_and_converter_parameter()
    {
        var fixture = Prepare("""
            <DataGridTextColumn Binding="{wx:Bind Quantity, StringFormat=\'{0}\', ConverterParameter=\&quot;pending\&quot;}" />
            """, "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);

        Assert.Equal("'{0}'", binding.StringFormat);
        Assert.Equal("\"pending\"", binding.ConverterParameter);
    }

    [Theory]
    [InlineData("  &apos;dock&apos;  ", "  'dock'  ")]
    [InlineData("{}{StaticResource Literal}", "{StaticResource Literal}")]
    public void Collection_child_converter_parameter_literals_preserve_xml_values(string authored, string expected)
    {
        var fixture = Prepare($$"""
            <DataGridTextColumn>
              <DataGridTextColumn.Binding>
                <PriorityBinding><wx:Bind Path="Quantity" ConverterParameter="{{authored}}" /></PriorityBinding>
              </DataGridTextColumn.Binding>
            </DataGridTextColumn>
            """, "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        Assert.Equal(expected, binding.ConverterParameter);
    }

    [Theory]
    [InlineData("""
        BindingGroupName="  &apos;Allocation&apos;  " FallbackValue="&apos;{x:Null}&apos;"
        TargetNullValue="&quot;Missing&quot;" StringFormat="&apos;{0}&apos;" ConverterCulture="fr-FR"
        """)]
    [InlineData("""
        BindingGroupName="{}&apos;{x:Null}&apos;" FallbackValue="{x:Null}"
        TargetNullValue="{}{}placeholder" StringFormat="{}{0:D3}" ConverterCulture="{x:Null}"
        """)]
    [InlineData("""StringFormat="{x:Null}" FallbackValue=" {x:Null}" """)]
    public void Collection_child_string_options_preserve_stock_object_attribute_values(string options)
    {
        var fixture = Prepare($$"""
            <DataGridTextColumn>
              <DataGridTextColumn.Binding>
                <PriorityBinding><wx:Bind Path="Quantity" {{options}} /></PriorityBinding>
              </DataGridTextColumn.Binding>
            </DataGridTextColumn>
            """, "local:EditableColumnRow");
        var (_, actual) = Factory(fixture);
        var expected = Assert.IsType<Binding>(System.Windows.Markup.XamlReader.Parse($$"""
            <Binding xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                     Path="Quantity" {{options}} />
            """));

        Assert.Equal(expected.BindingGroupName, actual.BindingGroupName);
        Assert.Equal(expected.FallbackValue, actual.FallbackValue);
        Assert.Equal(expected.TargetNullValue, actual.TargetNullValue);
        Assert.Equal(expected.StringFormat, actual.StringFormat);
        Assert.Equal(expected.ConverterCulture, actual.ConverterCulture);
    }

    [Fact]
    public void Collection_child_rejects_a_dynamic_converter_resource()
        => Prepare("""
            <DataGridTextColumn>
              <DataGridTextColumn.Binding>
                <MultiBinding><wx:Bind Path="Quantity" Converter="{DynamicResource Alias}" /></MultiBinding>
              </DataGridTextColumn.Binding>
            </DataGridTextColumn>
            """, "local:EditableColumnRow").AssertFailure("TX0215");

    [Fact]
    public void Higher_priority_combo_collection_suppresses_lower_binding_sort_inference()
    {
        var fixture = Prepare("""
            <DataGridComboBoxColumn TextBinding="{wx:Bind ManifestLabel}">
              <DataGridComboBoxColumn.SelectedValueBinding>
                <PriorityBinding><wx:Bind Path="Quantity" /></PriorityBinding>
              </DataGridComboBoxColumn.SelectedValueBinding>
            </DataGridComboBoxColumn>
            """, "local:EditableColumnRow");
        fixture.AssertSuccess(2);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("local:HiddenComboBoxBindingColumn", "SelectedValueBinding")]
    [InlineData("DataGridHyperlinkColumn", "ContentBinding")]
    [InlineData("DataGridComboBoxColumn", "ClipboardContentBinding")]
    public void Column_binding_collections_require_a_canonical_primary_property(string type, string member)
        => Prepare($$"""
            <{{type}}>
              <{{type}}.{{member}}>
                <PriorityBinding><wx:Bind Path="Quantity" /></PriorityBinding>
              </{{type}}.{{member}}>
            </{{type}}>
            """, "local:EditableColumnRow").AssertFailure("TX0215");

    [Theory]
    [InlineData(false, "FallbackValue", "Maybe", false, null)]
    [InlineData(false, "TargetNullValue", "Maybe", false, null)]
    [InlineData(true, "FallbackValue", "Maybe", false, null)]
    [InlineData(true, "TargetNullValue", "Maybe", false, null)]
    [InlineData(false, "FallbackValue", "True", true, "True")]
    [InlineData(true, "TargetNullValue", "False", true, "False")]
    [InlineData(false, "TargetNullValue", "{x:Null}", true, null)]
    [InlineData(true, "FallbackValue", "{x:Null}", true, null)]
    public void Checkbox_cell_replacements_with_separate_clipboard_are_checked_as_nullable_booleans(
        bool priorityChild, string option, string value, bool valid, string? emitted)
    {
        var markup = priorityChild
            ? $$"""
                <DataGridCheckBoxColumn ClipboardContentBinding="{Binding ManifestLabel}">
                  <DataGridCheckBoxColumn.Binding>
                    <PriorityBinding><wx:Bind Path="Inspected" Mode="OneWay" {{option}}="{{value}}" /></PriorityBinding>
                  </DataGridCheckBoxColumn.Binding>
                </DataGridCheckBoxColumn>
                """
            : Column("{wx:Bind Inspected, Mode=OneWay, " + option + "=" + value + "}", "DataGridCheckBoxColumn", """ ClipboardContentBinding="{Binding ManifestLabel}" """);
        var fixture = Prepare(markup, "local:EditableColumnRow");
        if (!valid)
        {
            fixture.AssertFailure("TX0215");
            var error = Assert.Single(fixture.Result.Diagnostics);
            Assert.Contains(option + " cannot be converted to target property type 'bool'", error.Message, StringComparison.Ordinal);
            return;
        }

        var (_, binding) = Factory(fixture);
        Assert.Equal(emitted, option == "FallbackValue" ? binding.FallbackValue : binding.TargetNullValue);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("ClipboardContentBinding='{x:Null}'", "")]
    [InlineData("ClipboardContentBinding='{StaticResource ClipboardBinding}'", "")]
    [InlineData("", "<DataGridCheckBoxColumn.ClipboardContentBinding><x:Null /></DataGridCheckBoxColumn.ClipboardContentBinding>")]
    public void Checkbox_primary_replacements_stay_available_to_other_targets(
        string clipboardAttribute, string clipboardElement)
    {
        var fixture = Prepare($$"""
            <DataGridCheckBoxColumn {{clipboardAttribute}} Binding="{wx:Bind Inspected, Mode=OneWay, FallbackValue=Maybe}">
                {{clipboardElement}}
            </DataGridCheckBoxColumn>
            <DataGridCheckBoxColumn {{clipboardAttribute}}>
                {{clipboardElement}}
                <DataGridCheckBoxColumn.Binding>
                    <PriorityBinding><wx:Bind Path="Inspected" Mode="OneWay" TargetNullValue="Maybe" /></PriorityBinding>
                </DataGridCheckBoxColumn.Binding>
            </DataGridCheckBoxColumn>
            <DataGridCheckBoxColumn {{clipboardAttribute}}>
                {{clipboardElement}}
                <DataGridCheckBoxColumn.Binding>
                    <MultiBinding Converter="{StaticResource Aggregate}">
                        <wx:Bind Path="Inspected" Mode="OneWay" FallbackValue="Maybe" />
                    </MultiBinding>
                </DataGridCheckBoxColumn.Binding>
            </DataGridCheckBoxColumn>
            """, "local:EditableColumnRow");
        fixture.AssertSuccess(3);
        Assert.Contains("FallbackValue = \"Maybe\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("TargetNullValue = \"Maybe\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGridColumn.ClipboardContentBinding='{Binding ManifestLabel}'", "")]
    [InlineData("ClipboardContentBinding='{wx:Bind ManifestLabel, Mode=OneWay}'", "")]
    [InlineData("", "<DataGridCheckBoxColumn.ClipboardContentBinding><Binding Path='ManifestLabel' /></DataGridCheckBoxColumn.ClipboardContentBinding>")]
    public void A_separate_clipboard_binding_proves_the_checkbox_multi_binding_target(
        string clipboardAttribute, string clipboardElement)
    {
        var fixture = Prepare($$"""
            <DataGridCheckBoxColumn {{clipboardAttribute}}>
                {{clipboardElement}}
                <DataGridCheckBoxColumn.Binding>
                    <MultiBinding Converter="{StaticResource Aggregate}">
                        <wx:Bind Path="Inspected" Mode="OneWay" FallbackValue="Maybe" />
                    </MultiBinding>
                </DataGridCheckBoxColumn.Binding>
            </DataGridCheckBoxColumn>
            """, "local:EditableColumnRow");
        fixture.AssertFailure("TX0215");
        Assert.Contains("FallbackValue cannot be converted to target property type 'bool'",
            Assert.Single(fixture.Result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<DataGridCheckBoxColumn ClipboardContentBinding="{wx:Bind Inspected, Mode=OneWay, FallbackValue=Maybe}" />""")]
    [InlineData("""<local:DerivedCheckBoxColumn Binding="{wx:Bind Inspected, Mode=OneWay, FallbackValue=Maybe}" />""")]
    [InlineData("""
        <DataGridCheckBoxColumn>
          <DataGridCheckBoxColumn.Binding>
            <MultiBinding Converter="{StaticResource Aggregate}">
                <wx:Bind Path="Inspected" Mode="OneWay" FallbackValue="Maybe" />
            </MultiBinding>
          </DataGridCheckBoxColumn.Binding>
        </DataGridCheckBoxColumn>
        """)]
    public void Checkbox_clipboard_custom_and_multi_children_keep_their_own_replacements(string column)
    {
        var fixture = Prepare(column, "local:EditableColumnRow");
        fixture.AssertSuccess(1);
        Assert.Contains("FallbackValue = \"Maybe\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGridTextColumn", "Binding", "Quantity", BindingMode.OneTime)]
    [InlineData("DataGridCheckBoxColumn", "Binding", "Inspected", BindingMode.OneTime)]
    [InlineData("DataGridHyperlinkColumn", "Binding", "ManifestUri", BindingMode.OneTime)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding", "Quantity", BindingMode.OneTime)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding", "ManifestLabel", BindingMode.OneTime)]
    [InlineData("DataGridComboBoxColumn", "TextBinding", "ManifestLabel", BindingMode.OneTime)]
    [InlineData("DataGridTextColumn", "Binding", "Quantity", BindingMode.Default)]
    [InlineData("DataGridCheckBoxColumn", "Binding", "Inspected", BindingMode.Default)]
    [InlineData("DataGridHyperlinkColumn", "Binding", "ManifestUri", BindingMode.Default)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding", "Quantity", BindingMode.Default)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding", "ManifestLabel", BindingMode.Default)]
    [InlineData("DataGridComboBoxColumn", "TextBinding", "ManifestLabel", BindingMode.Default)]
    public void Primary_columns_retain_the_writer_for_a_native_clipboard_clone(
        string type, string member, string path, BindingMode mode)
    {
        var fixture = Prepare($"<{type} {member}='{{wx:Bind {path}, Mode={mode}}}' />", "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        Assert.Equal(mode, binding.Mode);
        Assert.False(Assert.Single(Steps(binding)).IsReadOnly);
    }

    [Theory]
    [InlineData("DataGridTextColumn", "Binding", "Quantity")]
    [InlineData("DataGridCheckBoxColumn", "Binding", "Inspected")]
    [InlineData("DataGridHyperlinkColumn", "Binding", "ManifestUri")]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding", "Quantity")]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding", "ManifestLabel")]
    [InlineData("DataGridComboBoxColumn", "TextBinding", "ManifestLabel")]
    public void Primary_column_bindings_can_capture_to_source(string type, string member, string path)
    {
        var fixture = Prepare($"<{type} {member}='{{wx:Bind {path}, Mode=OneWayToSource}}' />",
            "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneWayToSource, binding.Mode);
        Assert.False(Assert.Single(Steps(binding)).IsReadOnly);
    }

    [Theory]
    [InlineData("DataGridTextColumn", "Binding", "ManifestLabel")]
    [InlineData("DataGridTextColumn", "ClipboardContentBinding", null)]
    [InlineData("DataGridTemplateColumn", "DataGridColumn.ClipboardContentBinding", null)]
    public void Source_only_column_bindings_can_capture_through_a_setter_only_path(
        string type, string member, string? sortPath)
    {
        var sorting = sortPath is null ? "" : $" SortMemberPath='{sortPath}'";
        var fixture = Prepare($$"""
            <{{type}} CanUserSort="False"{{sorting}}
                      {{member}}="{wx:Bind ReceiptCapture, Mode=OneWayToSource, UpdateSourceTrigger=Explicit}" />
            """, "local:EditableColumnRow");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneWayToSource, binding.Mode);
        Assert.Equal(UpdateSourceTrigger.Explicit, binding.UpdateSourceTrigger);
        Assert.Equal(sortPath, (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));

        var rowType = assembly.GetType("NativePrepareFixture.EditableColumnRow", throwOnError: true)!;
        var row = Activator.CreateInstance(rowType);
        Assert.Single(Steps(binding)).SetValue(row, "receipt 73");
        Assert.Equal("receipt 73", rowType.GetProperty("CapturedReceipt")!.GetValue(row));
    }

    [Fact]
    public void Hyperlink_label_binding_keeps_its_existing_mode_scope()
    {
        const string binding = "{wx:Bind ManifestLabel, Mode=OneWayToSource}";
        AssertFailure(Prepare($"""<DataGridHyperlinkColumn ContentBinding="{binding}" />""", "local:EditableColumnRow"),
            "TX0215", "ContentBinding", binding);
    }

    [Fact]
    public void Default_text_column_can_display_a_read_only_property()
    {
        var fixture = Prepare("<DataGridTextColumn IsReadOnly='True' Binding='{wx:Bind ReadOnlyQuantity, Mode=Default}' />",
            "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        Assert.Equal(BindingMode.Default, binding.Mode);
        Assert.True(Assert.Single(Steps(binding)).IsReadOnly);
        Assert.Equal("ReadOnlyQuantity", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("ManifestLabel", false)]
    [InlineData("ReadOnlyQuantity", true)]
    public void Default_hyperlink_labels_use_their_own_descriptor_and_never_infer_a_sort_path(
        string path, bool readOnly)
    {
        var fixture = Prepare($"<DataGridHyperlinkColumn ContentBinding='{{wx:Bind {path}, Mode=Default}}' />",
            "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        var leaf = Assert.Single(Steps(binding));
        Assert.Equal(BindingMode.Default, binding.Mode);
        Assert.Equal(path, leaf.Name);
        Assert.Equal(readOnly, leaf.IsReadOnly);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("DataGridTextColumn Binding='{wx:Bind Quantity, Mode=OneWay}'", BindingMode.OneWay)]
    [InlineData("DataGridHyperlinkColumn ContentBinding='{wx:Bind ManifestLabel, Mode=OneTime}'", BindingMode.OneTime)]
    public void Column_read_bindings_outside_clipboard_fallback_keep_read_only_descriptors(string column, BindingMode mode)
    {
        var fixture = Prepare($"<{column} />", "local:EditableColumnRow");
        var (_, binding) = Factory(fixture);
        Assert.Equal(mode, binding.Mode);
        Assert.True(Assert.Single(Steps(binding)).IsReadOnly);
    }

    [Theory]
    [InlineData("DataGridTextColumn", "ClipboardContentBinding", BindingMode.TwoWay)]
    [InlineData("DataGridComboBoxColumn", "ClipboardContentBinding", BindingMode.OneWay)]
    [InlineData("DataGridTemplateColumn", "ClipboardContentBinding", BindingMode.OneTime)]
    [InlineData("DataGridTemplateColumn", "DataGridColumn.ClipboardContentBinding", BindingMode.OneWay)]
    [InlineData("DataGridTextColumn", "ClipboardContentBinding", BindingMode.Default)]
    [InlineData("DataGridTemplateColumn", "ClipboardContentBinding", BindingMode.Default)]
    public void Clipboard_column_binding_preserves_mode_and_provides_a_writer_for_native_paste(
        string type, string member, BindingMode mode)
    {
        var fixture = Prepare($"<{type} {member}='{{wx:Bind Quantity, Mode={mode}, ValidatesOnExceptions=True}}' />",
            "local:EditableColumnRow");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(mode, binding.Mode);
        Assert.True(binding.ValidatesOnExceptions);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));

        var row = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.EditableColumnRow", true)!)!;
        var step = Assert.Single(Steps(binding));
        Assert.False(step.IsReadOnly);
        step.SetValue(row, 23);
        Assert.Equal(23, step.GetValue(row));
    }

    [Fact]
    public void A_read_only_clipboard_path_allows_copy_and_rejects_explicit_TwoWay()
    {
        const string column = "<DataGridTemplateColumn ClipboardContentBinding='{wx:Bind Name";
        var (_, binding) = Factory(Prepare(column + "}' />"));
        Assert.Equal(BindingMode.Default, binding.Mode);
        Assert.True(Assert.Single(Steps(binding)).IsReadOnly);
        AssertFailure(Prepare(column + ", Mode=TwoWay}' />"), "TX0215",
            "ClipboardContentBinding", "{wx:Bind Name, Mode=TwoWay}");
    }

    [Theory]
    [InlineData("Binding='{wx:Bind Quantity}'", "ClipboardContentBinding='{wx:Bind Inspected}'")]
    [InlineData("ClipboardContentBinding='{wx:Bind Inspected}'", "Binding='{wx:Bind Quantity}'")]
    public void Clipboard_path_does_not_supply_the_display_column_sort(string first, string second)
    {
        var fixture = Prepare($"<DataGridTextColumn {first} {second} />", "local:EditableColumnRow");
        fixture.AssertSuccess(2);
        Assert.Equal("Quantity", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Fact]
    public void Hyperlink_uri_binding_uses_the_typed_writer_for_the_uri_editor()
    {
        var fixture = Prepare(Column("{wx:Bind ManifestUri, Mode=TwoWay}", "DataGridHyperlinkColumn"),
            "local:EditableColumnRow");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        Assert.Equal("ManifestUri", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
        var row = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.EditableColumnRow", true)!)!;
        var step = Assert.Single(Steps(binding));
        var uri = new Uri("https://checkout.invalid/manifest");
        step.SetValue(row, uri);
        Assert.Same(uri, step.GetValue(row));
    }

    [Fact]
    public void Hyperlink_content_uses_the_row_contract_without_supplying_a_sort_path()
    {
        var fixture = Prepare("<DataGridHyperlinkColumn ContentBinding='{wx:Bind Name}' />");
        var (_, binding) = Factory(fixture);
        Assert.Equal(BindingMode.Default, binding.Mode);
        var content = Assert.Single(Steps(binding));
        Assert.Equal("Name", content.Name);
        Assert.Equal("NativePrepareFixture.ChildModel", content.ComponentType.FullName);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Fact]
    public void Hyperlink_content_preserves_explicit_TwoWay_and_uses_the_row_writer()
    {
        var fixture = Prepare("<DataGridHyperlinkColumn ContentBinding='{wx:Bind ManifestLabel, Mode=TwoWay}' />",
            "local:EditableColumnRow");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        Assert.Null(PreparedColumn(fixture).Attribute("SortMemberPath"));
        var row = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.EditableColumnRow", true)!)!;
        var step = Assert.Single(Steps(binding));
        step.SetValue(row, "Manifest");
        Assert.Equal("Manifest", step.GetValue(row));
    }

    [Theory]
    [InlineData("Binding='{wx:Bind ManifestUri}'", "ContentBinding='{wx:Bind ManifestLabel}'", "", "ManifestUri")]
    [InlineData("ContentBinding='{wx:Bind ManifestLabel}'", "Binding='{wx:Bind ManifestUri}'", "", "ManifestUri")]
    [InlineData("Binding='{wx:Bind ManifestUri}'", "ContentBinding='{wx:Bind ManifestLabel}'",
        "SortMemberPath='ManifestUri.AbsolutePath'", "ManifestUri.AbsolutePath")]
    public void Hyperlink_content_does_not_change_sort_inference_or_the_authored_sort(
        string first, string second, string extra, string sortPath)
    {
        var fixture = Prepare($"<DataGridHyperlinkColumn {first} {second} {extra} />", "local:EditableColumnRow");
        fixture.AssertSuccess(2);
        Assert.Equal(sortPath, (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
    }

    [Theory]
    [InlineData("DataGridTextColumn", "Quantity", 12)]
    [InlineData("DataGridCheckBoxColumn", "Inspected", true)]
    public void Direct_editable_columns_use_the_typed_row_writer_and_plain_sort_path(string type, string path, object value)
    {
        var fixture = Prepare(Column("{wx:Bind " + path + ", Mode=TwoWay}", type), "local:EditableColumnRow");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        Assert.Equal(path, (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));

        var row = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.EditableColumnRow", true)!)!;
        var step = Assert.Single(Steps(binding));
        Assert.False(step.IsReadOnly);
        step.SetValue(row, value);
        Assert.Equal(value, row.GetType().GetProperty(path)!.GetValue(row));
    }

    [Theory]
    [InlineData("DataGridTextColumn", "{wx:Bind Name, Mode=TwoWay}")]
    [InlineData("DataGridCheckBoxColumn", "{wx:Bind Name, Mode=TwoWay}")]
    [InlineData("DataGridTextColumn", "{Binding Source={wx:Bind Name}}")]
    [InlineData("DataGridCheckBoxColumn", "{Binding Source={wx:Bind Name}}")]
    public void Direct_columns_reject_read_only_TwoWay_paths_and_nested_markers(string type, string value)
        => AssertFailure(Prepare(Column(value, type)), "TX0215", "Binding", value);

    [Theory]
    [InlineData("<DataGrid.RowDetailsTemplate><DataTemplate x:DataType=\"local:ChildModel\"><DataGrid><DataGrid.Columns><DataGridTextColumn Binding=\"{wx:Bind Name}\" /></DataGrid.Columns></DataGrid></DataTemplate></DataGrid.RowDetailsTemplate>")]
    [InlineData("<DataGrid.Resources><DataGridTextColumn x:Key=\"ResourceColumn\" Binding=\"{wx:Bind Name}\" /></DataGrid.Resources>")]
    public void A_grid_hint_does_not_flow_to_nested_grids_or_resource_columns(string content)
    {
        var fixture = NativeTestSchema.Prepare("<DataGrid wx:RowType=\"local:ChildModel\">" + content + "</DataGrid>",
            dataType: "local:ParentModel", extraSource: Models);
        AssertFailure(fixture, "TX0215", "Binding", "{wx:Bind Name}");
    }

    [Theory]
    [InlineData(" SortMemberPath=\"\"", "", "Name")]
    [InlineData(" SortMemberPath=\"{}\"", "", "Name")]
    [InlineData("", "<DataGridColumn.SortMemberPath></DataGridColumn.SortMemberPath>", "Name")]
    [InlineData(" SortMemberPath=\"Explicit.Order\"", "", "Explicit.Order")]
    [InlineData("", "<DataGridColumn.SortMemberPath>Explicit.Order</DataGridColumn.SortMemberPath>", "Explicit.Order")]
    public void Empty_sort_paths_are_filled_and_nonempty_authored_sort_paths_are_retained(string attribute, string content, string expected)
    {
        var fixture = Prepare(Column(extra: attribute, content: content));
        Factory(fixture);
        var prepared = PreparedColumn(fixture);
        var values = prepared.Attributes("SortMemberPath").Select(x => x.Value)
            .Concat(prepared.Elements().Where(x => x.Name.LocalName.EndsWith(".SortMemberPath", StringComparison.Ordinal)).Select(x => x.Value)).ToArray();
        Assert.Equal(new[] { expected }, values); // No duplicate attribute/property assignment is introduced.
        if (expected == "Explicit.Order")
        {
            var original = PreparedColumn(fixture, original: true);
            Assert.Equal(original.Attribute("SortMemberPath")?.Value, prepared.Attribute("SortMemberPath")?.Value);
            Assert.Equal(original.Elements().Select(x => x.ToString(SaveOptions.DisableFormatting)), prepared.Elements().Select(x => x.ToString(SaveOptions.DisableFormatting)));
        }
    }

    [Fact]
    public void A_dynamic_sort_path_is_rejected_instead_of_silently_changing_sort_semantics()
        => AssertFailure(Prepare(Column(extra: " SortMemberPath=\"{Binding Name}\"")), "TX0215", "Binding", "{wx:Bind Name}");

    [Fact]
    public void A_hidden_sort_property_cannot_prove_the_native_text_column_sort_contract()
        => AssertFailure(Prepare(Column(type: "local:HiddenSortColumn")), "TX0215", "Binding", "{wx:Bind Name}");

    [Fact]
    public void A_new_sort_dp_registration_without_a_hidden_wrapper_cannot_change_the_sort_contract()
        => AssertFailure(Prepare(Column(type: "local:NewSortRegistrationColumn")), "TX0215", "Binding", "{wx:Bind Name}");

    [Theory]
    [InlineData("local:SortAliasColumn")]
    [InlineData("local:SortAddOwnerColumn")]
    public void Canonical_sort_dp_aliases_and_AddOwner_retain_the_supported_sort_contract(string type)
    {
        var fixture = Prepare(Column(type: type));
        var (_, binding) = Factory(fixture);
        Assert.Equal("Name", Assert.Single(Steps(binding)).Name);
        Assert.Equal("Name", (string?)PreparedColumn(fixture).Attribute("SortMemberPath"));
    }
    private static string Column(string value = "{wx:Bind Name}", string type = "DataGridTextColumn", string extra = "", string content = "")
        => "<" + type + extra + " Binding=\"" + value + "\">" + content + "</" + type + ">";

    private static NativeFixture Prepare(string column, string rowType = "local:ChildModel")
        => NativeTestSchema.Prepare("<DataGrid wx:RowType=\"" + rowType + "\"><DataGrid.Columns>" + column
            + "</DataGrid.Columns></DataGrid>", dataType: "local:ParentModel", extraSource: Models);

    private static XElement PreparedColumn(NativeFixture fixture, bool original = false)
        => Assert.Single(XDocument.Parse(original ? fixture.Input.Text : fixture.Result.PreparedXaml).Descendants()
            .Where(node => node.Name.LocalName.EndsWith("Column", StringComparison.Ordinal)));

    private static PropertyDescriptor[] Steps(Binding binding) => binding.Path.PathParameters.Cast<PropertyDescriptor>().ToArray();

    private static (Assembly Assembly, Binding Binding) Factory(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        using var image = new MemoryStream();
        var result = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Assert.IsType<Binding>(method.Invoke(null, new object[] { 0 })));
    }

    private static void AssertFailure(NativeFixture fixture, string id, XName attribute, string value)
    {
        fixture.AssertFailure(id);
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(id, error.Id);
        AssertLocation(fixture, error, attribute, value);
    }

    private static void AssertLocation(NativeFixture fixture, DiagnosticInfo error, XName attribute, string value)
    {
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes(attribute).Where(candidate => candidate.Value == value));
        var location = (IXmlLineInfo)owner;
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(location.LineNumber, error.Line);
        Assert.Equal(location.LinePosition, error.Column);
    }
}
