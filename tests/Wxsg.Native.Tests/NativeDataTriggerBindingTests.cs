using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDataTriggerBindingTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public enum TriggerState { Idle, Active }
          public class TriggerModel : System.ComponentModel.INotifyPropertyChanged {
            public bool IsBusy => true;
            public bool Ready { get; set; }
            public string Name => "ready";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class PlainTriggerModel {
            public PlainTriggerChild Child { get; } = new PlainTriggerChild();
            public TriggerState State => TriggerState.Active;
            public string? Missing => null;
          }
          public class PlainTriggerChild { public string Name => "ready"; }
          public class DerivedTrigger : System.Windows.DataTrigger { }
          public class HiddenTrigger : System.Windows.DataTrigger {
            public new System.Windows.Data.BindingBase? Binding { get; set; }
          }
        }
        """;

    [Fact]
    public void A_direct_style_trigger_uses_its_own_model_contract_instead_of_the_view_root()
    {
        var fixture = Prepare(Style(Triggers(Trigger())));
        var (assembly, bindings) = Factories(fixture);
        var binding = Assert.Single(bindings);
        Assert.Equal(BindingMode.OneWay, binding.Mode);
        var step = Assert.Single(Steps(binding));
        Assert.Equal("NativePrepareFixture.TriggerModel", step.ComponentType.FullName);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.TriggerModel", true)!)!;
        Assert.Equal(true, step.GetValue(model));
        Assert.True(step.IsReadOnly);
        Assert.Same(DependencyProperty.UnsetValue, step.GetValue(new object()));
        Assert.Same(DependencyProperty.UnsetValue, step.GetValue(null!));
        var trigger = new DataTrigger { Binding = binding, Value = true };
        Assert.Same(binding, trigger.Binding);
        Assert.Null(Application.Current);
    }

    [Fact]
    public void A_classed_trigger_can_explicitly_override_an_admitted_styles_source_type()
    {
        var body = Style(Triggers(Trigger("{wx:Bind Child.Name, Mode=OneTime}", "ready",
            extra: " x:DataType=\"local:PlainTriggerModel\"")));
        var (assembly, bindings) = Factories(Prepare(body));
        var binding = Assert.Single(bindings);
        Assert.Equal("NativePrepareFixture.PlainTriggerModel", Steps(binding)[0].ComponentType.FullName);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.PlainTriggerModel", true)!)!;
        Assert.Equal("ready", Read(binding, model));
        Prepare(body, classless: true).AssertFailure("WXSG0218");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Own_typed_style_string_reads_compile_in_classed_and_classless_pages(bool classless)
    {
        var fixture = Prepare(Style(Triggers(Trigger("{wx:Bind Name}", "ready"))), classless);
        var (assembly, bindings) = Factories(fixture);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.TriggerModel", true)!)!;
        Assert.Equal("ready", Assert.Single(Steps(Assert.Single(bindings))).GetValue(model));
        var prepared = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Where(node => node.Name.LocalName == "DataTrigger"));
        Assert.Equal("ready", (string?)prepared.Attribute("Value"));
    }

    [Theory]
    [InlineData("MultiBinding", false)]
    [InlineData("MultiBinding", true)]
    [InlineData("PriorityBinding", false)]
    [InlineData("PriorityBinding", true)]
    public void Direct_style_trigger_collection_reads_use_the_typed_style(string binding, bool classless)
    {
        const string children = "<wx:Bind Path='IsBusy' /><Binding Path='Name' />";
        var collection = binding == "PriorityBinding"
            ? $"<PriorityBinding.Bindings>{children}</PriorityBinding.Bindings>"
            : children;
        var fixture = Prepare(Style(Triggers($"<DataTrigger Value='True'><DataTrigger.Binding>" +
            $"<{binding}>{collection}</{binding}></DataTrigger.Binding></DataTrigger>")), classless);
        var (_, bindings) = Factories(fixture);

        var step = Assert.Single(Steps(Assert.Single(bindings)));
        Assert.True(step.IsReadOnly);
        Assert.Equal("NativePrepareFixture.TriggerModel", step.ComponentType.FullName);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        var parent = Assert.Single(prepared.Descendants(XName.Get(binding, NativeTestSchema.Presentation)));
        Assert.NotNull(Assert.Single(parent.Descendants().Where(element => element.Attribute("Id") is not null)));
        Assert.Equal("Name", (string?)parent.Descendants(XName.Get("Binding", NativeTestSchema.Presentation)).Single().Attribute("Path"));
    }

    [Theory]
    [InlineData("<DataTrigger Value='True'><DataTrigger.Binding><PriorityBinding><wx:Bind Path='Ready' Mode='TwoWay' /></PriorityBinding></DataTrigger.Binding></DataTrigger>")]
    [InlineData("<DataTrigger Value='True'><DataTrigger.Binding><PriorityBinding><wx:Bind Path='Ready' Mode='Default' /></PriorityBinding></DataTrigger.Binding></DataTrigger>")]
    [InlineData("<local:DerivedTrigger Value='True'><local:DerivedTrigger.Binding><PriorityBinding><wx:Bind Path='IsBusy' /></PriorityBinding></local:DerivedTrigger.Binding></local:DerivedTrigger>")]
    [InlineData("<DataTrigger Value='True'><DataTrigger.Binding><MultiBinding><MultiBinding.Converter><PriorityBinding><wx:Bind Path='IsBusy' /></PriorityBinding></MultiBinding.Converter></MultiBinding></DataTrigger.Binding></DataTrigger>")]
    public void Direct_style_trigger_collection_admission_stays_read_only_and_immediate(string trigger)
        => Prepare(Style(Triggers(trigger))).AssertFailure("WXSG0215");

    [Fact]
    public void A_collection_trigger_requires_the_owning_styles_contract()
    {
        const string trigger = "<DataTrigger Value='True' x:DataType='local:TriggerModel'><DataTrigger.Binding>" +
            "<PriorityBinding><wx:Bind Path='IsBusy' /></PriorityBinding></DataTrigger.Binding></DataTrigger>";
        Prepare(Style(Triggers(trigger), model: null), rootType: "local:TriggerModel").AssertFailure("WXSG0215");
    }

    [Fact]
    public void OneTime_poco_factories_retain_nested_string_enum_null_and_native_options()
    {
        var fixture = Prepare(Style(Triggers(
            Trigger("{wx:Bind Child.Name, Mode=OneTime, FallbackValue=missing, TargetNullValue='null leaf'}", "ready")
            + Trigger("{wx:Bind State, Mode=OneTime}", "{x:Static local:TriggerState.Active}")
            + Trigger("{wx:Bind Missing, Mode=OneTime}", "{x:Null}")), "PlainTriggerModel"), true);
        var (assembly, bindings) = Factories(fixture, 3);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.PlainTriggerModel", true)!)!;
        Assert.All(bindings, binding => Assert.Equal(BindingMode.OneTime, binding.Mode));
        Assert.Equal("missing", bindings[0].FallbackValue); Assert.Equal("null leaf", bindings[0].TargetNullValue);
        Assert.Equal("(0).(1)", bindings[0].Path.Path);
        Assert.Equal("ready", Read(bindings[0], model));
        Assert.Equal("Active", Read(bindings[1], model)!.ToString());
        Assert.Null(Read(bindings[2], model));
        Assert.All(bindings.SelectMany(Steps), step => { Assert.True(step.IsReadOnly); Assert.False(step.SupportsChangeEvents); });
        var values = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Where(node => node.Name.LocalName == "DataTrigger")
            .Select(node => (string?)node.Attribute("Value")).ToArray();
        Assert.Equal(new[] { "ready", "{x:Static local:TriggerState.Active}", "{x:Null}" }, values);
        Assert.Null(Application.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_multi_data_trigger_conditions_reuse_the_styles_typed_read_scope(bool classless)
    {
        var fixture = Prepare(Style(Triggers("""
            <MultiDataTrigger>
              <MultiDataTrigger.Conditions>
                <Condition Binding="{wx:Bind IsBusy}" Value="True" />
                <Condition Value="ready">
                  <Condition.Binding>
                    <PriorityBinding>
                      <wx:Bind Path="Name" />
                      <Binding Path="Name" />
                    </PriorityBinding>
                  </Condition.Binding>
                </Condition>
              </MultiDataTrigger.Conditions>
            </MultiDataTrigger>
            """)), classless);
        var (_, bindings) = Factories(fixture, 2);
        Assert.Equal(new[] { "IsBusy", "Name" }, bindings.Select(binding => Assert.Single(Steps(binding)).Name));
        Assert.All(bindings, binding => Assert.True(Assert.Single(Steps(binding)).IsReadOnly));
        var conditions = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("Condition", NativeTestSchema.Presentation)).ToArray();
        Assert.Equal(new[] { "True", "ready" }, conditions.Select(condition => (string?)condition.Attribute("Value")));
        Assert.NotNull(Assert.Single(conditions[1].Descendants().Where(element => element.Attribute("Id") is not null)));
    }

    [Fact]
    public void Conditions_inherit_the_style_type_past_the_multi_trigger_container()
    {
        var fixture = Prepare(Style(Triggers("""
            <MultiDataTrigger x:DataType="local:PlainTriggerModel">
              <MultiDataTrigger.Conditions>
                <Condition Binding="{wx:Bind IsBusy}" Value="True" />
                <Condition x:DataType="local:PlainTriggerModel"
                           Binding="{wx:Bind Child.Name, Mode=OneTime}" Value="ready" />
              </MultiDataTrigger.Conditions>
            </MultiDataTrigger>
            """)));
        var (_, bindings) = Factories(fixture, 2);
        Assert.Equal("NativePrepareFixture.TriggerModel", Steps(bindings[0])[0].ComponentType.FullName);
        Assert.Equal("NativePrepareFixture.PlainTriggerModel", Steps(bindings[1])[0].ComponentType.FullName);
    }

    [Fact]
    public void A_multi_data_trigger_condition_requires_the_styles_contract_and_a_read_mode()
    {
        var direct = "<MultiDataTrigger><MultiDataTrigger.Conditions>" +
            "<Condition Binding='{wx:Bind IsBusy}' Value='True' /></MultiDataTrigger.Conditions></MultiDataTrigger>";
        Prepare(Style(Triggers(direct), model: null), rootType: "local:TriggerModel").AssertFailure("WXSG0215");
        var twoWay = direct.Replace("IsBusy", "Ready, Mode=TwoWay", StringComparison.Ordinal);
        Prepare(Style(Triggers(twoWay))).AssertFailure("WXSG0215");
    }

    [Theory]
    [InlineData("DataTemplate", false)]
    [InlineData("DataTemplate", true)]
    [InlineData("HierarchicalDataTemplate", false)]
    [InlineData("HierarchicalDataTemplate", true)]
    public void Typed_data_template_triggers_use_its_item_contract(string template, bool classless)
    {
        var fixture = Prepare($$"""
            <{{template}} x:Key="T" x:DataType="local:TriggerModel">
              <Border x:Name="Card" />
              <DataTemplate.Triggers>
                <DataTrigger Binding="{wx:Bind IsBusy}" Value="True">
                  <Setter TargetName="Card" Property="Tag" Value="Busy" />
                </DataTrigger>
              </DataTemplate.Triggers>
            </{{template}}>
            """, classless);
        var (_, bindings) = Factories(fixture);
        var step = Assert.Single(Steps(Assert.Single(bindings)));
        Assert.Equal("NativePrepareFixture.TriggerModel", step.ComponentType.FullName);
        Assert.True(step.IsReadOnly);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Typed_control_template_triggers_use_the_control_source_contract(bool classless)
    {
        var fixture = Prepare("""
            <ControlTemplate x:Key="T" TargetType="Button" x:DataType="local:TriggerModel">
              <Border x:Name="Card" />
              <ControlTemplate.Triggers>
                <DataTrigger Binding="{wx:Bind IsBusy}" Value="True">
                  <Setter TargetName="Card" Property="Tag" Value="Busy" />
                </DataTrigger>
                <MultiDataTrigger>
                  <MultiDataTrigger.Conditions>
                    <Condition Value="ready">
                      <Condition.Binding>
                        <PriorityBinding><wx:Bind Path="Name" /><Binding Path="IsBusy" /></PriorityBinding>
                      </Condition.Binding>
                    </Condition>
                  </MultiDataTrigger.Conditions>
                  <Setter TargetName="Card" Property="Tag" Value="Ready" />
                </MultiDataTrigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """, classless);
        var (_, bindings) = Factories(fixture, 2);
        Assert.Equal(new[] { "IsBusy", "Name" }, bindings.Select(binding => Assert.Single(Steps(binding)).Name));
        Assert.All(bindings, binding =>
        {
            var step = Assert.Single(Steps(binding));
            Assert.Equal("NativePrepareFixture.TriggerModel", step.ComponentType.FullName);
            Assert.True(step.IsReadOnly);
        });
    }

    [Fact]
    public void Classless_control_template_only_validates_ordinary_paths_against_its_trigger_contract()
    {
        var fixture = Prepare("""
            <ControlTemplate x:Key="T" TargetType="Button" x:DataType="local:TriggerModel">
              <TextBlock x:Name="Card" Text="{Binding BodyOnly}" />
              <ControlTemplate.Triggers>
                <DataTrigger Binding="{Binding MissingTriggerPath}" Value="True">
                  <Setter TargetName="Card" Property="Tag" Value="{Binding VisualOnly}" />
                </DataTrigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """, classless: true);
        fixture.AssertSuccess(0);
        var diagnostics = WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Contains("MissingTriggerPath", Assert.Single(diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_classless_control_template_trigger_contract_does_not_open_its_resources()
    {
        Prepare("""
            <DataTemplate x:Key="T" x:DataType="local:TriggerModel">
              <Button>
                <Button.Template>
                  <ControlTemplate TargetType="Button" x:DataType="local:TriggerModel">
                    <ControlTemplate.Resources>
                      <TextBlock x:Key="Label" Text="{wx:Bind Name}" />
                    </ControlTemplate.Resources>
                    <Border />
                  </ControlTemplate>
                </Button.Template>
              </Button>
            </DataTemplate>
            """, classless: true).AssertFailure("WXSG0218");
    }

    [Theory]
    [InlineData("<PriorityBinding><wx:Bind Path='Ready' Mode='TwoWay' /></PriorityBinding>")]
    [InlineData("<MultiBinding><PriorityBinding><wx:Bind Path='IsBusy' /></PriorityBinding></MultiBinding>")]
    [InlineData("<PriorityBinding><wx:Bind Path='Ready' Mode='TwoWay' /></PriorityBinding><Binding Path='Ready' />")]
    public void Template_trigger_binding_values_keep_their_read_only_scope(string collection)
    {
        var fixture = Prepare($$"""
            <DataTemplate x:Key="T" x:DataType="local:TriggerModel">
              <Border />
              <DataTemplate.Triggers>
                <DataTrigger Value="True">
                  <DataTrigger.Binding>{{collection}}</DataTrigger.Binding>
                </DataTrigger>
              </DataTemplate.Triggers>
            </DataTemplate>
            """);
        fixture.AssertFailure("WXSG0215");
    }

    [Fact]
    public void The_exact_canonical_qualified_binding_property_is_supported()
    {
        var fixture = Prepare(Style(Triggers(Trigger(bindingProperty: "DataTrigger.Binding"))));
        var (_, bindings) = Factories(fixture);
        Assert.Equal("IsBusy", Assert.Single(Steps(Assert.Single(bindings))).Name);
    }

    [Fact]
    public void Derived_and_hidden_custom_triggers_keep_the_native_only_boundary()
    {
        foreach (var type in new[] { "local:DerivedTrigger", "local:HiddenTrigger" })
            AssertFailure(Prepare(Style(Triggers(Trigger(type: type)))), "WXSG0215", "{wx:Bind IsBusy}");
    }

    [Fact]
    public void Root_and_local_trigger_hints_do_not_substitute_for_the_styles_own_contract()
    {
        foreach (var localHint in new[] { "", " x:DataType=\"local:TriggerModel\"" })
        {
            var fixture = Prepare(Style(Triggers(Trigger(extra: localHint)), model: null), rootType: "local:TriggerModel");
            AssertFailure(fixture, "WXSG0215", "{wx:Bind IsBusy}");
        }
        AssertFailure(Prepare(Style(Triggers(Trigger()), model: null), true), "WXSG0218", "{wx:Bind IsBusy}");
    }

    [Theory]
    [InlineData("<Style.Resources><DataTrigger x:Key=\"Stored\" Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></Style.Resources>")]
    [InlineData("<Style.Resources><DataTemplate x:Key=\"T\"><DataTemplate.Triggers><DataTrigger Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></DataTemplate.Triggers><Border /></DataTemplate></Style.Resources>")]
    [InlineData("<Setter Property=\"Tag\"><Setter.Value><DataTrigger Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></Setter.Value></Setter>")]
    [InlineData("<Style.Triggers><MultiTrigger><MultiTrigger.Conditions><Condition Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></MultiTrigger.Conditions></MultiTrigger></Style.Triggers>")]
    [InlineData("<Style.Triggers><Condition Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></Style.Triggers>")]
    [InlineData("<Style.Triggers><MultiDataTrigger><MultiDataTrigger.Conditions><DataTrigger Binding=\"{wx:Bind IsBusy}\" Value=\"True\" /></MultiDataTrigger.Conditions></MultiDataTrigger></Style.Triggers>")]
    public void Resources_template_triggers_value_objects_and_conditions_do_not_inherit_admission(string content)
        => AssertFailure(Prepare(Style(content)), "WXSG0215", "{wx:Bind IsBusy}");

    [Theory]
    [InlineData("{wx:Bind IsBusy, Mode=TwoWay}")]
    [InlineData("{Binding Source={wx:Bind IsBusy}}")]
    public void Existing_readonly_options_and_direct_marker_rules_still_apply(string value)
        => AssertFailure(Prepare(Style(Triggers(Trigger(value)))), "WXSG0215", value);

    [Fact]
    public void An_ordinary_native_data_trigger_binding_and_condition_value_remain_unchanged()
    {
        const string value = "{Binding IsBusy}";
        var fixture = Prepare(Style(Triggers(Trigger(value))));
        fixture.AssertSuccess(0);
        var trigger = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Where(node => node.Name.LocalName == "DataTrigger"));
        Assert.Equal(value, (string?)trigger.Attribute("Binding"));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
    }

    private static string Trigger(string value = "{wx:Bind IsBusy}", string condition = "True", string type = "DataTrigger", string extra = "", string bindingProperty = "Binding")
        => "<" + type + extra + " " + bindingProperty + "=\"" + value + "\" Value=\"" + condition
            + "\"><Setter Property=\"Visibility\" Value=\"Collapsed\" /></" + type + ">";
    private static string Triggers(string content) => "<Style.Triggers>" + content + "</Style.Triggers>";
    private static string Style(string content, string? model = "TriggerModel")
        => "<Style x:Key=\"S\" TargetType=\"Border\"" + (model is null ? "" : " x:DataType=\"local:" + model + "\"") + ">\n" + content + "\n</Style>";
    private static NativeFixture Prepare(string body, bool classless = false, string? rootType = "local:ParentModel")
    {
        var schema = NativeTestSchema.Prepare("<UserControl.Resources>" + body + "</UserControl.Resources>", dataType: rootType, extraSource: Models);
        if (!classless) return schema;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:wx=\"urn:wxsg\" xmlns:local=\"clr-namespace:NativePrepareFixture\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/data-trigger/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }
    private static (Assembly Assembly, Binding[] Bindings) Factories(NativeFixture fixture, int count = 1)
    {
        fixture.AssertSuccess(count);
        using var image = new MemoryStream();
        var result = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Enumerable.Range(0, count).Select(id => Assert.IsType<Binding>(method.Invoke(null, new object[] { id }))).ToArray());
    }
    private static PropertyDescriptor[] Steps(Binding binding) => binding.Path.PathParameters.Cast<PropertyDescriptor>().ToArray();
    private static object? Read(Binding binding, object source) { object? value = source; foreach (var step in Steps(binding)) value = step.GetValue(value!); return value; }
    private static void AssertFailure(NativeFixture fixture, string id, string value)
    {
        fixture.AssertFailure(id);
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(id, error.Id);
        var attribute = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Attributes("Binding")
            .Where(attribute => attribute.Value == value));
        var location = (IXmlLineInfo)attribute;
        Assert.Equal(fixture.Input.FilePath, error.FilePath); Assert.Equal(location.LineNumber, error.Line); Assert.Equal(location.LinePosition, error.Column);
    }
}
