using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeVisibilityExpressionTests
{
    [Fact]
    public void A_typed_Boolean_on_Visibility_uses_the_stock_converter()
    {
        var fixture = NativeTestSchema.Prepare("""<Border Visibility="{wx:Bind Flag, FallbackValue=Hidden}" />""");

        var (_, binding) = Factory<System.Windows.Data.Binding>(fixture);
        var converter = Assert.IsType<System.Windows.Controls.BooleanToVisibilityConverter>(binding.Converter);
        Assert.Equal("Hidden", binding.FallbackValue);
        Assert.Equal(System.Windows.Visibility.Visible,
            converter.Convert(true, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture));
        Assert.Equal(System.Windows.Visibility.Collapsed,
            converter.Convert(false, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("""<Border Visibility="{wx:Bind Flag, Converter={x:Null}}" />""")]
    [InlineData("""<Border IsEnabled="{wx:Bind Flag}" />""")]
    [InlineData("""<Border Visibility="{wx:Bind Count}" />""")]
    public void Auto_visibility_leaves_explicit_converters_and_other_types_alone(string body)
    {
        var (_, binding) = Factory<System.Windows.Data.Binding>(NativeTestSchema.Prepare(body));

        Assert.Null(binding.Converter);
    }

    [Theory]
    [InlineData("Expression")]
    [InlineData("Not")]
    public void Ancestor_context_data_type_requires_visible(string extension)
    {
        var fixture = Prepare(false, "Visibility", "{wx:" + extension + " Flag, DataType=local:Model}");
        fixture.AssertFailure("TX0201");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.IsError));
        Assert.Contains("Only canonical", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Flag, AncestorType=DataGrid", "requires both")]
    [InlineData("Flag, x:DataType=local:Model", "requires both")]
    [InlineData("Flag, DataType=local:Model", "requires both")]
    [InlineData("Flag, AncestorType=DataGrid, DataType=local:Model, x:DataType=local:Model", "Specify the ancestor context type once")]
    [InlineData("Flag, AncestorType=DataGrid, x:DataType=local:Model, DataType=local:Model", "Specify the ancestor context type once")]
    [InlineData("Flag, AncestorType=local:Model, x:DataType=local:Model", "FrameworkElement")]
    [InlineData("Flag, AncestorType=DataGrid, x:DataType=local:Invalid", "Cannot resolve")]
    [InlineData("Flag, AncestorType=DataGrid, x:DataType=local:Model, ElementName=Other", "cannot use ElementName")]
    [InlineData("Flag, AncestorType=DataGrid, x:DataType=local:Model, StringFormat='{}{0}'", "StringFormat")]
    [InlineData("!Flag, AncestorType=DataGrid, x:DataType=local:Model", "simple Boolean property path")]
    [InlineData("Name, AncestorType=DataGrid, x:DataType=local:Model", "non-nullable Boolean")]
    [InlineData("Missing, AncestorType=DataGrid, x:DataType=local:Model", "not a public readable")]
    public void Invalid_ancestor_visibility_reports_the_owned_attribute(string options, string reason)
    {
        var fixture = NativeTestSchema.Prepare("<Border Visibility=\"{wx:Visible " + options + "}\" />");
        fixture.AssertFailure("TX0201");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.IsError));
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(9, diagnostic.Column);
    }

    [Theory]
    [InlineData("Flag", "", true)]
    [InlineData("!Flag", "", false)]
    [InlineData("Flag", ", Hidden=True", false)]
    [InlineData("Flag", ", StringFormat=plain", false)]
    public void A_direct_Boolean_on_a_sealed_notifying_model_uses_one_observer(string code, string options, bool single)
    {
        var fixture = Prepare(false, "Visibility", "{wx:Visible " + code + options + ", FallbackValue=Hidden}",
            "SealedBoolModel", extraSource: """
                namespace NativePrepareFixture {
                  public sealed class SealedBoolModel : System.ComponentModel.INotifyPropertyChanged {
                    public bool Flag { get; set; }
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
                  }
                }
                """);

        if (!single)
        {
            _ = Factory(fixture);
            return;
        }

        var (assembly, binding) = Factory<System.Windows.Data.Binding>(fixture);
        Assert.Equal(System.Windows.Data.BindingMode.OneWay, binding.Mode);
        Assert.Equal("Hidden", binding.FallbackValue);
        var property = Assert.IsAssignableFrom<System.ComponentModel.PropertyDescriptor>(Assert.Single(binding.Path.PathParameters));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.SealedBoolModel", true)!)!;
        Assert.Equal(false, property.GetValue(model));
        model.GetType().GetProperty("Flag")!.SetValue(model, true);
        Assert.Equal(true, property.GetValue(model));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, property.GetValue(new { Flag = true }));
    }

    [Theory]
    [InlineData("DataType", false, System.Windows.Visibility.Collapsed)]
    [InlineData("DataType", true, System.Windows.Visibility.Hidden)]
    [InlineData("t:DataType", false, System.Windows.Visibility.Collapsed)]
    [InlineData("t:DataType", true, System.Windows.Visibility.Hidden)]
    public void Ancestor_visibility_resolves_the_ancestor_contract_and_uses_Wpf_source_lookup(
        string dataTypeOption, bool hidden, System.Windows.Visibility falseState)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <UserControl.Resources>
              <Style x:Key="Marker" TargetType="Border" x:DataType="local:CurrentRow">
                <Setter Property="Visibility"
                        Value="{wx:Visible Flag, AncestorType=DataGrid, {{dataTypeOption}}=local:Model, Hidden={{hidden}}, FallbackValue=Hidden}" />
              </Style>
            </UserControl.Resources>
            <Border />
            """, declarations: "xmlns:t=\"" + NativeTestSchema.Xaml + "\"", extraSource: "namespace NativePrepareFixture { public class CurrentRow {} }");
        var (_, binding) = Factory<System.Windows.Data.BindingBase>(fixture);
        var source = binding is System.Windows.Data.MultiBinding multi
            ? Assert.IsType<System.Windows.Data.Binding>(Assert.Single(multi.Bindings))
            : Assert.IsType<System.Windows.Data.Binding>(binding);
        Assert.Equal(System.Windows.Data.BindingMode.OneWay, source.Mode);
        Assert.Equal("DataContext.Flag", source.Path.Path);
        Assert.Equal(System.Windows.Data.RelativeSourceMode.FindAncestor, source.RelativeSource.Mode);
        Assert.Equal(typeof(System.Windows.Controls.DataGrid), source.RelativeSource.AncestorType);
        Assert.Equal(1, source.RelativeSource.AncestorLevel);
        Assert.Equal("Hidden", binding.FallbackValue);
        Assert.Equal(hidden, binding is System.Windows.Data.MultiBinding);
        object Evaluate(bool flag) => binding is System.Windows.Data.MultiBinding converted
            ? converted.Converter.Convert(new object[] { flag }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture)
            : source.Converter.Convert(flag, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture);
        Assert.Equal(falseState, Assert.IsType<System.Windows.Visibility>(Evaluate(false)));
        Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Visibility>(Evaluate(true)));
    }

    private const string RuntimeModel = """
        namespace NativePrepareFixture {
          public class StringOperand : System.ComponentModel.INotifyPropertyChanged {
            public string Empty { get; set; } = "instance";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class VisibleModel : System.ComponentModel.INotifyPropertyChanged {
            public bool Flag { get; set; }
            public string? Name { get; set; }
            public StringOperand @string { get; set; } = new();
            public bool? Maybe { get; set; }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;

    [Theory]
    [InlineData(false, "{wx:Visible Flag}", "Model")]
    [InlineData(true, "{wx:Visible Flag}", "Model")]
    [InlineData(false, "{v:Visible Code='!Flag &amp;&amp; Count > 0', FallbackValue=Collapsed}", "Model")]
    [InlineData(true, "{v:Visible Code='!Flag &amp;&amp; Count > 0', FallbackValue=Collapsed}", "Model")]
    [InlineData(false, "{wx:Visible 'Maybe ?? false'}", "VisibleModel")]
    [InlineData(true, "{wx:Visible 'Maybe ?? false'}", "VisibleModel")]
    public void Typed_conditions_and_aliases_prepare_one_compilable_factory(bool classless, string value, string model)
    {
        var fixture = Prepare(classless, "Visibility", value, model);
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Real_factory_adapts_bool_and_preserves_typed_root_unset_semantics(bool classless)
    {
        var fixture = Prepare(classless, "Visibility", "{wx:Visible Flag, FallbackValue=Collapsed}", "VisibleModel");
        var (assembly, binding) = Factory(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        object? Evaluate(object? root) => binding.Converter.Convert(new[] { root! }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture);
        Assert.Equal(System.Windows.Visibility.Collapsed, Assert.IsType<System.Windows.Visibility>(Evaluate(model)));
        model.GetType().GetProperty("Flag")!.SetValue(model, true);
        Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Visibility>(Evaluate(model)));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, Evaluate(null));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, Evaluate(new { Flag = true }));
        Assert.Equal("Collapsed", binding.FallbackValue);
        Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Visibility>(Evaluate(model)));
        Assert.Null(System.Windows.Application.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Not_negates_the_entire_observed_Boolean_expression(bool classless)
    {
        var fixture = Prepare(classless, "IsEnabled", "{v:Not 'Flag &amp;&amp; Name is not null'}", "VisibleModel");
        var (assembly, binding) = Factory(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        object? Evaluate(object? root) => binding.Converter.Convert(new[] { root! }, typeof(bool), null!, CultureInfo.InvariantCulture);

        Assert.True(Assert.IsType<bool>(Evaluate(model)));
        model.GetType().GetProperty("Flag")!.SetValue(model, true);
        Assert.True(Assert.IsType<bool>(Evaluate(model)));
        model.GetType().GetProperty("Name")!.SetValue(model, "ready");
        Assert.False(Assert.IsType<bool>(Evaluate(model)));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, Evaluate(null));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, Evaluate(new { Flag = true, Name = "different type" }));
    }

    [Theory]
    [InlineData(false, "True", System.Windows.Visibility.Hidden)]
    [InlineData(true, "True", System.Windows.Visibility.Hidden)]
    [InlineData(false, "False", System.Windows.Visibility.Collapsed)]
    [InlineData(true, "False", System.Windows.Visibility.Collapsed)]
    public void Visible_controls_the_false_state_without_changing_null_patterns_or_fallback(
        bool classless, string hidden, System.Windows.Visibility falseState)
    {
        var value = "{wx:Visible 'Name is not null', Hidden=" + hidden + ", FallbackValue=Collapsed}";
        var (assembly, binding) = Factory(Prepare(classless, "Visibility", value, "VisibleModel"));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        object? Evaluate(object? root) => binding.Converter.Convert(new[] { root! }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture);

        Assert.Equal(falseState, Assert.IsType<System.Windows.Visibility>(Evaluate(model)));
        model.GetType().GetProperty("Name")!.SetValue(model, string.Empty);
        Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Visibility>(Evaluate(model)));
        Assert.Same(System.Windows.DependencyProperty.UnsetValue, Evaluate(null));
        Assert.Equal("Collapsed", binding.FallbackValue);
    }

    [Theory]
    [InlineData("Visibility", "{wx:Visible Flag, Hidden=Maybe}")]
    [InlineData("Visibility", "{wx:Visible Flag, Hidden={Binding Flag}}")]
    [InlineData("Visibility", "{wx:Visible Flag, Hidden=True, Hidden=False}")]
    [InlineData("Visibility", "{wx:Expression Flag, Hidden=True}")]
    [InlineData("IsEnabled", "{wx:Not Flag, Hidden=True}")]
    [InlineData("IsEnabled", "{wx:Not Maybe}")]
    public void Micro_helpers_reject_unsupported_options_and_nullable_Boolean_operands(string property, string value)
        => AssertOwnedFailure(Prepare(false, property, value, "VisibleModel"), property);

    [Theory]
    [InlineData(false, "IsEnabled", "{wx:Visible Flag}", "Model")]
    [InlineData(true, "Tag", "{wx:Visible Flag}", "Model")]
    [InlineData(false, "Visibility", "{wx:Visible Count}", "Model")]
    [InlineData(true, "Visibility", "{wx:Visible Maybe}", "VisibleModel")]
    [InlineData(false, "Visibility", "{wx:Visible Missing}", "Model")]
    [InlineData(true, "Visibility", "{wx:Visible 'Name.StartsWith(&quot;x&quot;)'}", "Model")]
    [InlineData(false, "Visibility", "{wx:Visible Flag, FallbackValue=Collapsed, FallbackValue=Visible}", "Model")]
    [InlineData(true, "Visibility", "{wx:Visible Flag, TargetNullValue=Collapsed}", "Model")]
    [InlineData(false, "Visibility", "{wx:Visible}", "Model")]
    [InlineData(true, "Visibility", "{wx:Visible 'Flag', =Collapsed}", "Model")]
    public void Invalid_owned_values_fail_at_the_original_attribute_without_outputs(bool classless, string property, string value, string model)
    {
        var fixture = Prepare(classless, property, value, model);
        AssertOwnedFailure(fixture, property);
    }

    [Fact]
    public void Ordinary_bool_expression_is_not_implicitly_adapted_to_visibility()
    {
        AssertOwnedFailure(Prepare(false, "Visibility", "{!Flag}"), "Visibility");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Foreign_prefix_and_unqualified_custom_visible_are_not_reserved(bool custom)
    {
        const string customSource = """
            [assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "NativeVisibleCustom")]
            namespace NativeVisibleCustom {
              public class VisibleExtension : System.Windows.Markup.MarkupExtension {
                public override object ProvideValue(System.IServiceProvider provider) => "custom";
              }
            }
            """;
        string value = custom ? "{Visible}" : "{foreign:Visible Flag}";
        var fixture = Prepare(false, "Tag", value, extraSource: custom ? customSource : "",
            declarations: "xmlns:foreign=\"urn:foreign-visible\"");
        fixture.AssertSuccess(0);
        if (!custom)
        {
            var xml = XDocument.Parse(fixture.Result.PreparedXaml);
            var target = xml.Descendants(XName.Get("Button", NativeTestSchema.Presentation)).Single();
            Assert.Equal(value, target.Attribute("Tag")!.Value);
            Assert.Equal("urn:foreign-visible", target.GetNamespaceOfPrefix("foreign")!.NamespaceName);
        }
    }

    [Theory]
    [InlineData("<DataTemplate x:Key=\"T\"><Button Visibility=\"{wx:Visible Flag}\" /></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Button DataContext=\"{Binding Child}\" Visibility=\"{wx:Visible Flag}\" /></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><ContentControl><ContentControl.ContentTemplate><DataTemplate><Button Visibility=\"{wx:Visible Flag}\" /></DataTemplate></ContentControl.ContentTemplate></ContentControl></DataTemplate>")]
    public void Untyped_and_changed_context_scopes_do_not_reuse_an_outer_model(string body)
    {
        var schema = NativeTestSchema.Prepare("<Button />");
        var fixture = Dictionary(schema, body);
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml); Assert.Empty(fixture.Result.GeneratedSource);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.All(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError), diagnostic => {
            Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
            Assert.True(diagnostic.Line > 0); Assert.True(diagnostic.Column > 0);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void User_defined_implicit_bool_does_not_bypass_the_boolean_contract(bool classless)
    {
        const string source = """
            namespace NativePrepareFixture {
              public struct Truth { public static implicit operator bool(Truth value) => true; }
              public class TruthModel : System.ComponentModel.INotifyPropertyChanged {
                public Truth Ready => default;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
            }
            """;
        AssertOwnedFailure(Prepare(classless, "Visibility", "{wx:Visible Ready}", "TruthModel", source), "Visibility");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_same_name_source_enum_cannot_replace_the_canonical_wpf_values(bool classless)
    {
        const string shadow = "namespace System.Windows { public enum Visibility { Visible, Collapsed } }";
        AssertOwnedFailure(Prepare(classless, "Visibility", "{wx:Visible Flag}", extraSource: shadow), "Visibility");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_owned_markers_are_not_runtime_converter_extensions(bool classless)
    {
        AssertOwnedFailure(Prepare(classless, "Visibility", "{Binding Flag, Converter={wx:Visible Flag}}"), "Visibility");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Escaped_owned_text_remains_a_literal(bool classless)
    {
        Prepare(classless, "Tag", "{}{wx:Visible Flag}").AssertSuccess(0);
    }

    [Theory]
    [InlineData("{wx:Visible 'Name != string.Empty'}")]
    [InlineData("{wx:Visible 'Name != string.@Empty'}")]
    [InlineData("{wx:Expression 'Name == string.Empty ? Visibility.Collapsed : Visibility.Visible'}")]
    public void Keyword_string_empty_preserves_real_factory_empty_null_and_whitespace_results(string value)
    {
        var (assembly, binding) = Factory(Prepare(false, "Visibility", value, "VisibleModel"));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        foreach (var name in new string?[] { "", "selected range", null, " " })
        {
            model.GetType().GetProperty("Name")!.SetValue(model, name);
            var result = binding.Converter.Convert(new[] { model }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture);
            Assert.Equal(name == "" ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible,
                Assert.IsType<System.Windows.Visibility>(result));
        }
        Assert.Same(System.Windows.DependencyProperty.UnsetValue,
            binding.Converter.Convert(new object[] { null! }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Classless_own_typed_style_admits_keyword_empty_with_the_actual_setter_target_type()
    {
        var schema = Prepare(false, "Visibility", "{wx:Visible Flag}", "VisibleModel");
        var fixture = Dictionary(schema, """
            <Style x:Key="Range" TargetType="StackPanel" x:DataType="local:VisibleModel">
              <Setter Property="Visibility" Value="{wx:Visible 'Name != string.Empty', FallbackValue=Visible}" />
            </Style>
            """);
        var (assembly, binding) = Factory(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        Assert.Equal("Visible", binding.FallbackValue);
        foreach (var name in new string?[] { "", "range", null, " " })
        {
            model.GetType().GetProperty("Name")!.SetValue(model, name);
            Assert.Equal(name == "" ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible,
                Assert.IsType<System.Windows.Visibility>(binding.Converter.Convert(new[] { model },
                    typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture)));
        }
    }

    [Fact]
    public void Escaped_string_model_property_remains_an_observed_instance_chain()
    {
        var (assembly, binding) = Factory(Prepare(false, "Visibility", "{wx:Visible 'Name == @string.Empty'}", "VisibleModel"));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        model.GetType().GetProperty("Name")!.SetValue(model, "instance");
        object? Evaluate() => binding.Converter.Convert(new[] { model }, typeof(System.Windows.Visibility), null!, CultureInfo.InvariantCulture);
        Assert.Equal(System.Windows.Visibility.Visible, Assert.IsType<System.Windows.Visibility>(Evaluate()));
        var operand = model.GetType().GetProperty("string")!.GetValue(model)!;
        operand.GetType().GetProperty("Empty")!.SetValue(operand, "");
        Assert.Equal(System.Windows.Visibility.Collapsed, Assert.IsType<System.Windows.Visibility>(Evaluate()));
    }

    [Theory]
    [InlineData("{wx:Expression string.Empty}")]
    [InlineData("{wx:Visible 'Name == string.Missing'}")]
    [InlineData("{wx:Visible 'string.IsNullOrEmpty(Name)'}")]
    [InlineData("{wx:Visible 'Name == string.Empty&lt;int&gt;'}")]
    [InlineData("{wx:Visible 'Name == System.String.Empty'}")]
    public void Empty_keyword_does_not_admit_constant_only_wrong_member_calls_or_other_static_shapes(string value)
    {
        AssertOwnedFailure(Prepare(false, "Visibility", value, "VisibleModel"), "Visibility");
    }

    [Theory]
    [InlineData("string.Empty")]
    [InlineData("string.Empty&lt;int&gt;")]
    public void Keyword_empty_is_not_an_enum_constant_when_the_target_enum_is_named_string(string member)
    {
        const string source = """
            namespace NativePrepareFixture {
              public enum @string { Empty, Other }
              public class KeywordEnumControl : System.Windows.FrameworkElement {
                public static readonly System.Windows.DependencyProperty ValueProperty =
                  System.Windows.DependencyProperty.Register("Value", typeof(@string), typeof(KeywordEnumControl));
                public @string Value { get => (@string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
              }
            }
            """;
        var fixture = NativeTestSchema.Prepare("<local:KeywordEnumControl Value=\"{wx:Expression 'Flag ? "
            + member + " : global::NativePrepareFixture.@string.Other'}\" />", extraSource: source);
        AssertOwnedFailure(fixture, "Value");
    }

    [Fact]
    public void A_heterogeneous_conditional_cannot_bypass_the_actual_visibility_result_type()
    {
        AssertOwnedFailure(Prepare(false, "Visibility",
            "{wx:Expression 'Flag ? &quot;&quot; : Visibility.Visible'}"), "Visibility");
    }

    [Fact]
    public void An_interface_target_accepts_unrelated_conditional_branches_with_real_identity()
    {
        const string source = """
            namespace NativePrepareFixture {
              public interface IChoice { string Name { get; } }
              public sealed class LeftChoice : IChoice { public string Name => "left"; }
              public sealed class RightChoice : IChoice { public string Name => "right"; }
              public class InterfaceModel : System.ComponentModel.INotifyPropertyChanged {
                public bool Flag { get; set; }
                public LeftChoice Left { get; } = new();
                public RightChoice Right { get; } = new();
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
              public class InterfaceControl : System.Windows.FrameworkElement {
                public static readonly System.Windows.DependencyProperty ValueProperty =
                  System.Windows.DependencyProperty.Register("Value", typeof(IChoice), typeof(InterfaceControl));
                public IChoice Value { get => (IChoice)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
              }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <local:InterfaceControl Value="{wx:Expression 'Flag ? Left : Right'}" />
            """, dataType: "local:InterfaceModel", extraSource: source);
        var (assembly, binding) = Factory(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.InterfaceModel", true)!)!;
        var target = assembly.GetType("NativePrepareFixture.IChoice", true)!;
        object? Evaluate() => binding.Converter.Convert(new[] { model }, target, null!, CultureInfo.InvariantCulture);
        Assert.Same(model.GetType().GetProperty("Right")!.GetValue(model), Evaluate());
        model.GetType().GetProperty("Flag")!.SetValue(model, true);
        Assert.Same(model.GetType().GetProperty("Left")!.GetValue(model), Evaluate());
    }

    [Fact]
    public void String_targets_keep_existing_mixed_conditional_rendering()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Expression 'Flag ? Name : Flag'}" />
            """, dataType: "local:VisibleModel", extraSource: RuntimeModel);
        var (assembly, binding) = Factory(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.VisibleModel", true)!)!;
        model.GetType().GetProperty("Name")!.SetValue(model, "ready");
        object? Evaluate() => binding.Converter.Convert(new[] { model }, typeof(string), null!, CultureInfo.InvariantCulture);
        Assert.Equal("False", Assert.IsType<string>(Evaluate()));
        model.GetType().GetProperty("Flag")!.SetValue(model, true);
        Assert.Equal("ready", Assert.IsType<string>(Evaluate()));
    }

    private static NativeFixture Prepare(bool classless, string property, string value, string model = "Model", string extraSource = "", string declarations = "")
    {
        string body = "<Button " + property + "=\"" + value + "\" />";
        var schema = NativeTestSchema.Prepare(body, dataType: "local:" + model,
            declarations: "xmlns:v=\"urn:typed-xaml\" " + declarations, extraSource: extraSource + RuntimeModel);
        return classless ? Dictionary(schema, "<DataTemplate x:Key=\"T\" x:DataType=\"local:" + model + "\">\n" + body + "\n</DataTemplate>") : schema;
    }

    private static NativeFixture Dictionary(NativeFixture schema, string body)
    {
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\" xmlns:v=\"urn:typed-xaml\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/visibility/Rows.xaml", "Resources/Rows.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static void AssertOwnedFailure(NativeFixture fixture, string property)
    {
        fixture.AssertFailure("TX0201");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal("TX0201", error.Id); Assert.Equal(fixture.Input.FilePath, error.FilePath);
        var lines = fixture.Input.Text.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains(property + "=", StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Line);
        Assert.Equal(lines[line].IndexOf(property + "=", StringComparison.Ordinal) + 1, error.Column);
    }

    private static (Assembly Assembly, System.Windows.Data.MultiBinding Binding) Factory(NativeFixture fixture) =>
        Factory<System.Windows.Data.MultiBinding>(fixture);

    private static (Assembly Assembly, T Binding) Factory<T>(NativeFixture fixture) where T : System.Windows.Data.BindingBase
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(", ", emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Assert.IsAssignableFrom<T>(method.Invoke(null, new object[] { 0 })));
    }
}
