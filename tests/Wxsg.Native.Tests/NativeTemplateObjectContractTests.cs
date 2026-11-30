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
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTemplateObjectContractTests
{
    private const string ExtraSource = """
        namespace NativePrepareFixture {
          public class DerivedTemplate : System.Windows.DataTemplate { }
          public class HiddenResourcesTemplate : System.Windows.DataTemplate {
            public new System.Windows.ResourceDictionary Resources => throw new System.InvalidOperationException("Compile-only property.");
          }
          public class RuntimeParent { public LiveModel Child { get; } = new LiveModel(); }
          public class LiveModel : System.ComponentModel.INotifyPropertyChanged {
            public string Name { get; set; } = "child";
            public bool Flag { get; set; } = true;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;

    [Theory]
    [InlineData("ContextMenu")]
    [InlineData("Border")]
    public void Own_object_contract_after_a_rebind_keeps_the_assignment_parent_typed(string type)
    {
        var node = "<" + type + " x:DataType=\"local:ChildModel\" DataContext=\"{Binding Child}\" Tag=\"{Binding Name}\" />";
        var body = type == "ContextMenu" ? "<Border><Border.ContextMenu>" + node + "</Border.ContextMenu></Border>" : node;
        var fixture = Prepare(Template(body));
        fixture.AssertSuccess(0);
        Assert.Empty(Validate(fixture));
    }

    [Fact]
    public void Ordinary_paths_keep_the_child_parent_and_sibling_contracts_separate()
    {
        const string childTypo = "{Binding Nmae}";
        var child = Prepare(Template("<StackPanel><Border x:DataType=\"local:ChildModel\" DataContext=\"{Binding Child}\" Tag=\""
            + childTypo + "\" /><TextBlock Text=\"{Binding ParentOnly}\" /></StackPanel>"));
        child.AssertSuccess(0);
        var childError = Assert.Single(Validate(child));
        Assert.Equal("WXSG0210", childError.Id);
        Assert.Contains("NativePrepareFixture.ChildModel", childError.Message, StringComparison.Ordinal);
        AssertLocation(child, childError, "Tag", childTypo);

        const string parentTypo = "{Binding Name}"; // Exists on the declared child, not on its parent.
        var parent = Prepare(Template("<Border x:DataType=\"local:ChildModel\" DataContext=\"" + parentTypo
            + "\" Tag=\"{Binding Name}\" />"));
        parent.AssertSuccess(0);
        var parentError = Assert.Single(Validate(parent));
        Assert.Equal("WXSG0210", parentError.Id);
        Assert.Contains("NativePrepareFixture.ParentModel", parentError.Message, StringComparison.Ordinal);
        AssertLocation(parent, parentError, "DataContext", parentTypo);
    }

    [Fact]
    public void Own_contract_emits_compilable_property_and_expression_factories_with_typed_values()
    {
        var fixture = Prepare(Template("""
            <Border x:DataType="local:LiveModel" DataContext="{Binding Child}"
                    Tag="{wx:Bind Name}" Visibility="{wx:Visible Flag}" />
            """, model: "RuntimeParent"));
        fixture.AssertSuccess(2);
        Assert.Empty(Validate(fixture));
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Empty(prepared.Descendants().Attributes(XName.Get("DataType", NativeTestSchema.Xaml)));
        Assert.Equal("{Binding Child}", (string?)Assert.Single(prepared.Descendants(
            XName.Get("Border", NativeTestSchema.Presentation))).Attribute("DataContext"));

        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var factory = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var bindings = Enumerable.Range(0, 2).Select(id => factory.Invoke(null, new object[] { id })).ToArray();
        var path = Assert.Single(bindings.OfType<Binding>());
        var visible = Assert.Single(bindings.OfType<MultiBinding>());
        var descriptor = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(path.Path.PathParameters.Cast<object>()));
        var modelType = assembly.GetType("NativePrepareFixture.LiveModel", true)!;
        var model = Activator.CreateInstance(modelType)!;
        Assert.Equal(modelType, descriptor.ComponentType);
        Assert.Equal("Name", descriptor.Name);
        Assert.Equal("child", descriptor.GetValue(model));
        Assert.Equal(Visibility.Visible, visible.Converter.Convert(new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture));
        modelType.GetProperty("Flag")!.SetValue(model, false);
        Assert.Equal(Visibility.Collapsed, visible.Converter.Convert(new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture));
        Assert.Same(DependencyProperty.UnsetValue, descriptor.GetValue(new object()));
        Assert.Same(DependencyProperty.UnsetValue, visible.Converter.Convert(new object[] { new object() },
            typeof(Visibility), null!, CultureInfo.InvariantCulture));
        Assert.Null(Application.Current);
    }

    [Fact]
    public void A_derived_typed_data_template_admits_an_own_framework_content_element_contract()
    {
        var fixture = Prepare("""
            <local:DerivedTemplate x:Key="T" x:DataType="local:ParentModel">
              <TextBlock><Span x:DataType="local:ChildModel" DataContext="{Binding Child}" Tag="{Binding Name}" /></TextBlock>
            </local:DerivedTemplate>
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(Validate(fixture));
    }

    [Fact]
    public void An_own_typed_data_template_can_reopen_the_contract_after_a_resources_boundary()
    {
        var fixture = Prepare(Template("""
            <Border>
              <Border.Resources>
                <DataTemplate x:Key="Inner" x:DataType="local:ParentModel">
                  <Border x:DataType="local:ChildModel" DataContext="{Binding Child}" Tag="{Binding Name}" />
                </DataTemplate>
              </Border.Resources>
            </Border>
            """));
        fixture.AssertSuccess(0);
        Assert.Empty(Validate(fixture));
    }

    [Fact]
    public void Qualified_base_resources_remain_a_boundary_when_a_derived_template_hides_resources()
    {
        var fixture = Prepare("""
            <local:HiddenResourcesTemplate x:Key="T" x:DataType="local:ParentModel">
              <FrameworkTemplate.Resources>
                <TextBlock x:Key="R" x:DataType="local:ChildModel" Text="{Binding Name}" />
              </FrameworkTemplate.Resources>
              <Border />
            </local:HiddenResourcesTemplate>
            """);
        fixture.AssertFailure("WXSG0218");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        AssertLocation(fixture, error, XName.Get("DataType", NativeTestSchema.Xaml), "local:ChildModel");
    }
    [Fact]
    public void A_hidden_dictionary_typed_resources_property_is_also_a_lexical_boundary()
    {
        var fixture = Prepare("""
            <local:HiddenResourcesTemplate x:Key="T" x:DataType="local:ParentModel">
              <local:HiddenResourcesTemplate.Resources>
                <TextBlock x:Key="R" x:DataType="local:ChildModel" Text="{Binding Name}" />
              </local:HiddenResourcesTemplate.Resources>
              <Border />
            </local:HiddenResourcesTemplate>
            """);
        fixture.AssertFailure("WXSG0218");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        AssertLocation(fixture, error, XName.Get("DataType", NativeTestSchema.Xaml), "local:ChildModel");
    }
    [Theory]
    [InlineData("<Border x:Key=\"R\" x:DataType=\"local:ChildModel\" />", false)]
    [InlineData("<Border><Border.Resources><Border x:Key=\"R\" x:DataType=\"local:ChildModel\" /></Border.Resources></Border>", true)]
    [InlineData("<Border><Border.Tag><ResourceDictionary><Border x:Key=\"R\" x:DataType=\"local:ChildModel\" /></ResourceDictionary></Border.Tag></Border>", true)]
    [InlineData("<Border><Border.Tag><Style TargetType=\"Border\" x:DataType=\"local:Model\"><Setter Property=\"Tag\"><Setter.Value><Border x:DataType=\"local:ChildModel\" /></Setter.Value></Setter></Style></Border.Tag></Border>", true)]
    [InlineData("<Border><Border.Tag><DataTemplate><Border x:DataType=\"local:ChildModel\" /></DataTemplate></Border.Tag></Border>", true)]
    [InlineData("<Border><Border.Tag><ControlTemplate TargetType=\"Button\"><ControlTemplate.Resources><Border x:Key=\"R\" x:DataType=\"local:ChildModel\" /></ControlTemplate.Resources><Border /></ControlTemplate></Border.Tag></Border>", true)]
    [InlineData("<DataGrid><DataGrid.Columns><DataGridTextColumn x:DataType=\"local:ChildModel\" /></DataGrid.Columns></DataGrid>", true)]
    [InlineData("<Border><Border.Tag x:DataType=\"local:ChildModel\"><Border /></Border.Tag></Border>", true)]
    public void Explicit_object_contracts_do_not_cross_unsupported_lexical_boundaries(string body, bool inTemplate)
    {
        var fixture = Prepare(inTemplate ? Template(body) : body);
        fixture.AssertFailure("WXSG0218");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        AssertLocation(fixture, error, XName.Get("DataType", NativeTestSchema.Xaml), "local:ChildModel");
    }

    [Fact]
    public void An_admitted_object_still_requires_a_resolvable_declared_model()
    {
        var fixture = Prepare(Template("<Border x:DataType=\"local:MissingModel\" />"));
        fixture.AssertFailure("WXSG0200");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        AssertLocation(fixture, error, XName.Get("DataType", NativeTestSchema.Xaml), "local:MissingModel");
    }

    private static string Template(string body, string model = "ParentModel")
        => "<DataTemplate x:Key=\"T\" x:DataType=\"local:" + model + "\">\n" + body + "\n</DataTemplate>";

    private static NativeFixture Prepare(string body)
    {
        var schema = NativeTestSchema.Prepare("<Border />", extraSource: ExtraSource);
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:wxsg\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/template-object-contract/Templates.xaml", "Resources/Templates.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static System.Collections.Immutable.ImmutableArray<DiagnosticInfo> Validate(NativeFixture fixture)
        => WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, TestContext.Current.CancellationToken);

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
