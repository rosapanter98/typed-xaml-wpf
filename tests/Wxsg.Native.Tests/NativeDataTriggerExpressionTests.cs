using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDataTriggerExpressionTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public class TriggerExpressionModel : System.ComponentModel.INotifyPropertyChanged {
            public bool A { get; set; } = true;
            public bool B { get; set; }
            public string Label => "ready";
            public string? Missing => null;
            public int Count => 2;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class TriggerOverrideModel : System.ComponentModel.INotifyPropertyChanged {
            public bool Different => true;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class CustomExpressionTrigger : System.Windows.DataTrigger { }
          public class NeverConverter : System.Windows.Data.IMultiValueConverter {
            public object Convert(object[] values, System.Type target, object parameter, System.Globalization.CultureInfo culture) => throw new System.InvalidOperationException("Native converter must not run during preparation.");
            public object[] ConvertBack(object value, System.Type[] targets, object parameter, System.Globalization.CultureInfo culture) => throw new System.InvalidOperationException();
          }
        }
        """;

    [Fact]
    public void Own_typed_style_compact_expression_prepares_a_trigger_multi_binding()
    {
        var fixture = Prepare(Style(Triggers(Trigger("{A &amp;&amp; B}"))));
        var (assembly, bindings) = Factories(fixture);
        var binding = Assert.Single(bindings); var model = Model(assembly);
        Assert.False(Assert.IsType<bool>(Evaluate(binding, model)));
        model.GetType().GetProperty("B")!.SetValue(model, true);
        Assert.True(Assert.IsType<bool>(Evaluate(binding, model)));
        var observations = binding.Bindings.OfType<Binding>().SelectMany(item => item.Path?.PathParameters.Cast<object>().OfType<PropertyDescriptor>() ?? [])
            .ToArray();
        Assert.Equal(new[] { "A", "B" }, observations.Select(item => item.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.All(observations, item => Assert.Equal(model.GetType(), item.ComponentType));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, null));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, new { A = true, B = true }));
        Assert.True(Assert.IsType<bool>(Evaluate(binding, model)));
        // UnsetValue is the converter contract; WPF still owns untargeted trigger default/null comparison.
        Assert.Null(Application.Current);
    }

    [Theory]
    [InlineData(false, "{= A &amp;&amp; B}")]
    [InlineData(true, "{A &amp;&amp; B}")]
    [InlineData(true, "{wx:Expression 'A &amp;&amp; B'}")]
    public void Explicit_and_compact_expression_forms_share_classed_and_classless_style_admission(bool classless, string value)
    {
        var (assembly, bindings) = Factories(Prepare(Style(Triggers(Trigger(value))), classless));
        Assert.False(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
    }

    [Fact]
    public void Object_target_converter_keeps_string_and_reached_null_results_for_native_comparison()
    {
        var fixture = Prepare(Style(Triggers(Trigger("{= Label}", "ready") + Trigger("{wx:Expression Missing}", "{x:Null}"))), true);
        var (assembly, bindings) = Factories(fixture, 2); var model = Model(assembly);
        Assert.Equal("ready", Assert.IsType<string>(Evaluate(bindings[0], model)));
        Assert.Null(Evaluate(bindings[1], model));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(bindings[1], new object()));
        var preparedValues = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Where(node => node.Name.LocalName == "DataTrigger")
            .Select(node => (string?)node.Attribute("Value"));
        Assert.Equal(new[] { "ready", "{x:Null}" }, preparedValues);
    }

    [Fact]
    public void Literal_options_are_transport_metadata_and_do_not_format_the_raw_object_result()
    {
        var (assembly, bindings) = Factories(Prepare(Style(Triggers(Trigger(
            "{wx:Expression Code='Count + 1', FallbackValue=missing, StringFormat='{}{0:D2}'}", "3")))));
        var binding = Assert.Single(bindings);
        Assert.Equal("missing", binding.FallbackValue); Assert.Equal("{0:D2}", binding.StringFormat);
        Assert.Equal(3, Assert.IsType<int>(Evaluate(binding, Model(assembly))));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, null));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, new { Count = 2 }));
    }

    [Theory]
    [InlineData("{= MissingMember &amp;&amp; B}")]
    [InlineData("{wx:Expression 'A + 1'}")]
    public void Invalid_members_and_operator_types_are_owned_at_the_original_binding(string value)
        => AssertFailure(Prepare(Style(Triggers(Trigger(value)))), "WXSG0201", "Binding", XmlValue(value));

    [Fact]
    public void Classed_local_model_precedence_is_explicit_and_classless_local_annotations_remain_rejected()
    {
        var body = Style(Triggers(Trigger("{= Different}", extra: " x:DataType=\"local:TriggerOverrideModel\"")));
        var (assembly, bindings) = Factories(Prepare(body));
        var overrideModel = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.TriggerOverrideModel", true)!)!;
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), overrideModel)));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(bindings[0], Model(assembly)));
        AssertFailure(Prepare(body, true), "WXSG0218", XName.Get("DataType", NativeTestSchema.Xaml), "local:TriggerOverrideModel");
    }

    [Fact]
    public void A_view_root_or_local_trigger_hint_does_not_replace_the_own_style_contract()
    {
        foreach (var extra in new[] { "", " x:DataType=\"local:TriggerExpressionModel\"" })
            AssertFailure(Prepare(Style(Triggers(Trigger("{= A}", extra: extra)), model: null), rootType: "local:TriggerExpressionModel"), "WXSG0201", "Binding", "{= A}");
        AssertFailure(Prepare(Style(Triggers(Trigger("{= A}")), model: null), true), "WXSG0218", "Binding", "{= A}");
    }

    [Theory]
    [InlineData("<Style.Triggers><MultiTrigger><MultiTrigger.Conditions><Condition Binding=\"{= A}\" Value=\"True\" /></MultiTrigger.Conditions></MultiTrigger></Style.Triggers>")]
    [InlineData("<Style.Resources><DataTemplate x:Key=\"T\"><DataTemplate.Triggers><DataTrigger Binding=\"{= A}\" Value=\"True\" /></DataTemplate.Triggers><Border /></DataTemplate></Style.Resources>")]
    [InlineData("<Style.Triggers><local:CustomExpressionTrigger Binding=\"{= A}\" Value=\"True\" /></Style.Triggers>")]
    [InlineData("<Style.Resources><DataTrigger x:Key=\"Stored\" Binding=\"{= A}\" Value=\"True\" /></Style.Resources>")]
    public void Conditions_template_custom_trigger_and_resource_scopes_keep_their_existing_exclusion(string content)
        => AssertFailure(Prepare(Style(content)), "WXSG0201", "Binding", "{= A}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Multi_data_trigger_condition_expressions_keep_native_value_comparison(bool classless)
    {
        var fixture = Prepare(Style(Triggers("""
            <MultiDataTrigger>
              <MultiDataTrigger.Conditions>
                <Condition Binding="{= A}" Value="True" />
              </MultiDataTrigger.Conditions>
            </MultiDataTrigger>
            """)), classless);
        var (assembly, bindings) = Factories(fixture);
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
        var condition = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Where(element => element.Name.LocalName == "Condition"));
        Assert.Equal("True", (string?)condition.Attribute("Value"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Typed_data_template_condition_expressions_compare_the_presented_item(bool classless)
    {
        var fixture = Prepare("""
            <DataTemplate x:Key="T" x:DataType="local:TriggerExpressionModel">
              <Border x:Name="Card" />
              <DataTemplate.Triggers>
                <MultiDataTrigger>
                  <MultiDataTrigger.Conditions>
                    <Condition Binding="{= A}" Value="True" />
                  </MultiDataTrigger.Conditions>
                  <Setter TargetName="Card" Property="Tag" Value="Active" />
                </MultiDataTrigger>
              </DataTemplate.Triggers>
            </DataTemplate>
            """, classless);
        var (assembly, bindings) = Factories(fixture);
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
    }

    [Fact]
    public void New_trigger_permission_does_not_expand_nested_values_or_classless_descendants()
    {
        var cases = new[]
        {
            (Triggers(Trigger("{Binding Source={wx:Expression A}}")), "Binding", "{Binding Source={wx:Expression A}}", "WXSG0201"),
            (Triggers(Trigger("{Binding A}", "{= A}")), "Value", "{= A}", "WXSG0201"),
            (Triggers(Trigger("{wx:Expression A, FallbackValue={wx:Bind B}}")), "Binding", "{wx:Expression A, FallbackValue={wx:Bind B}}", "WXSG0215")
        };
        foreach (var (content, attribute, value, id) in cases) AssertFailure(Prepare(Style(content)), id, attribute, value);
        const string descendant = "<DataTrigger Binding=\"{= A}\" Value=\"True\"><Setter Property=\"Tag\" Value=\"{= B}\" /></DataTrigger>";
        AssertFailure(Prepare(Style(Triggers(descendant)), true), "WXSG0218", "Value", "{= B}");

        // Sealed122 already admits classed Setter.Value expressions, even below a native DataTrigger.
        // Preserve that legacy path rather than introducing a ban as part of new Binding admission.
        const string legacy = "<DataTrigger Binding=\"{Binding A}\" Value=\"True\"><Setter Property=\"Tag\" Value=\"{= B}\" /></DataTrigger>";
        var (assembly, bindings) = Factories(Prepare(Style(Triggers(legacy))));
        Assert.False(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
    }

    [Fact]
    public void Visible_is_not_an_adapter_for_an_object_valued_trigger_binding()
        => AssertFailure(Prepare(Style(Triggers(Trigger("{wx:Visible A}")))), "WXSG0201", "Binding", "{wx:Visible A}");

    [Fact]
    public void Ordinary_native_binding_and_multi_binding_shapes_are_not_rewritten_as_expressions()
    {
        var body = Style("<Style.Resources><local:NeverConverter x:Key=\"NativeConverter\" /></Style.Resources>" + Triggers(
            Trigger("{Binding A}") + "<DataTrigger Value=\"True\"><DataTrigger.Binding><MultiBinding Converter=\"{StaticResource NativeConverter}\"><Binding Path=\"A\" /><Binding Path=\"B\" /></MultiBinding></DataTrigger.Binding></DataTrigger>"));
        var fixture = Prepare(body); fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Equal("{Binding A}", (string?)prepared.Descendants().First(node => node.Name.LocalName == "DataTrigger").Attribute("Binding"));
        var multi = Assert.Single(prepared.Descendants().Where(node => node.Name.LocalName == "MultiBinding"));
        Assert.Equal("{StaticResource NativeConverter}", (string?)multi.Attribute("Converter"));
        Assert.Equal(new[] { "A", "B" }, multi.Elements().Select(node => (string?)node.Attribute("Path")));
    }

    private static string Trigger(string value, string comparison = "True", string extra = "")
        => "<DataTrigger" + extra + " Binding=\"" + value + "\" Value=\"" + comparison + "\"><Setter Property=\"Visibility\" Value=\"Collapsed\" /></DataTrigger>";
    private static string Triggers(string content) => "<Style.Triggers>" + content + "</Style.Triggers>";
    private static string Style(string content, string? model = "TriggerExpressionModel")
        => "<Style x:Key=\"S\" TargetType=\"Border\"" + (model is null ? "" : " x:DataType=\"local:" + model + "\"") + ">\n" + content + "\n</Style>";
    private static NativeFixture Prepare(string body, bool classless = false, string? rootType = "local:ParentModel")
    {
        var schema = NativeTestSchema.Prepare("<UserControl.Resources>" + body + "</UserControl.Resources>", dataType: rootType, extraSource: Models);
        if (!classless) return schema;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:wx=\"urn:wxsg\" xmlns:local=\"clr-namespace:NativePrepareFixture\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/data-trigger-expression/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }
    private static (Assembly Assembly, MultiBinding[] Bindings) Factories(NativeFixture fixture, int count = 1)
    {
        fixture.AssertSuccess(count); using var image = new MemoryStream();
        var result = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Enumerable.Range(0, count).Select(id => Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { id }))).ToArray());
    }
    private static object Model(Assembly assembly) => Activator.CreateInstance(assembly.GetType("NativePrepareFixture.TriggerExpressionModel", true)!)!;
    private static object? Evaluate(MultiBinding binding, object? model) => binding.Converter.Convert(new[] { model! }, typeof(object), null!, CultureInfo.InvariantCulture);
    private static string XmlValue(string value) => value.Replace("&amp;", "&", StringComparison.Ordinal);
    private static void AssertFailure(NativeFixture fixture, string id, XName attribute, string value)
    {
        Assert.False(fixture.Result.Success, $"Unexpected acceptance: {attribute}={value}; factories={fixture.Result.BindingCount}.");
        fixture.AssertFailure(id); var errors = fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError).ToArray();
        Assert.NotEmpty(errors);
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Attributes(attribute).Where(item => item.Value == value));
        var location = (IXmlLineInfo)owner;
        Assert.All(errors, error => { Assert.Equal(id, error.Id); Assert.Equal(fixture.Input.FilePath, error.FilePath); Assert.Equal(location.LineNumber, error.Line); Assert.Equal(location.LinePosition, error.Column); });
    }
}
