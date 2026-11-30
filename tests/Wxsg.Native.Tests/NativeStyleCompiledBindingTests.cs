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
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeStyleCompiledBindingTests
{
    private const string PlainModels = """
        namespace NativePrepareFixture {
          public class StylePlainModel {
            public StylePlainChild Child => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class StylePlainChild {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Classless_own_typed_style_emits_a_real_typed_setter_binding(bool explicitSetters)
    {
        var value = explicitSetters
            ? "{e:Bind Name, Mode=OneWay, FallbackValue=missing, TargetNullValue='null leaf', StringFormat='{}{0}'}"
            : "{wx:Bind Name}";
        var content = Setter("Text", value);
        if (explicitSetters) content = "<Style.Setters>" + content + "</Style.Setters>";
        var fixture = Prepare(Style(content, target: explicitSetters ? "{x:Type TextBlock}" : "TextBlock"));
        var (_, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneWay, binding.Mode);
        AssertPath(binding, "NativePrepareFixture.Model", "Name");
        if (explicitSetters)
        {
            Assert.Equal("missing", binding.FallbackValue);
            Assert.Equal("null leaf", binding.TargetNullValue);
            Assert.Equal("{0}", binding.StringFormat);
        }
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Empty(xml.Descendants().Attributes(XName.Get("DataType", NativeTestSchema.Xaml)));
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("e:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Null(Application.Current);
    }

    [Fact]
    public void Classed_own_typed_style_compiles_a_nested_observable_path()
    {
        var fixture = Prepare(Style(Setter("Text", "{wx:Bind Child.Name}")),
            classless: false, rootModel: "local:ParentModel");
        var (_, binding) = Factory(fixture);
        var steps = AssertPath(binding, "NativePrepareFixture.Model", "Child", "Name");
        Assert.Equal("NativePrepareFixture.ChildModel", steps[1].ComponentType.FullName);
        Assert.All(steps, step => Assert.True(step.IsReadOnly));
    }

    [Fact]
    public void OneTime_style_path_accepts_plain_reference_models_without_running_getters()
    {
        var fixture = Prepare(Style(Setter("Text", "{wx:Bind Child.Name, Mode=OneTime}"),
            model: "local:StylePlainModel"), extraSource: PlainModels);
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneTime, binding.Mode);
        var steps = AssertPath(binding, "NativePrepareFixture.StylePlainModel", "Child", "Name");
        Assert.Equal("NativePrepareFixture.StylePlainChild", steps[1].ComponentType.FullName);
        Assert.All(steps, step => { Assert.True(step.IsReadOnly); Assert.False(step.SupportsChangeEvents); });
        // The helper compiled and its Binding was created without evaluating either throwing getter.
        var source = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.StylePlainModel", true)!)!;
        Assert.Throws<InvalidOperationException>(() => steps[0].GetValue(source));
    }

    [Theory]
    [InlineData("", "Text", "", "WXSG0218")]
    [InlineData("{Binding Target}", "Text", "", "WXSG0218")]
    [InlineData("TextBlock", "Text", " TargetName=\"Named\"", "WXSG0218")]
    [InlineData("TextBlock", "MissingProperty", "", "WXSG0218")]
    [InlineData("TextBlock", "ActualWidth", "", "WXSG0215")]
    public void Unproven_or_unwritable_setter_targets_fail_at_the_original_value(
        string target, string property, string extra, string id)
    {
        const string value = "{wx:Bind Name}";
        AssertFailure(Prepare(Style(Setter(property, value, extra), target: target)), id, value);
    }

    [Fact]
    public void Classed_setter_without_a_model_cannot_use_the_target_type_as_its_source()
    {
        const string value = "{wx:Bind Text}";
        AssertFailure(Prepare(Style(Setter("Text", value), model: null),
            classless: false, rootModel: null), "WXSG0215", value);
    }

    [Fact]
    public void A_classed_root_hint_alone_does_not_admit_a_compiled_style_setter()
    {
        const string value = "{wx:Bind Name}";
        AssertFailure(Prepare(Style(Setter("Text", value), model: null),
            classless: false, rootModel: "local:Model"), "WXSG0215", value);
    }

    [Fact]
    public void A_public_wrapper_does_not_make_a_proven_readonly_source_dp_writable()
    {
        const string value = "{wx:Bind Name}";
        const string source = """
            namespace NativePrepareFixture {
              public class ReadOnlyStyleTarget : System.Windows.FrameworkElement {
                private static readonly System.Windows.DependencyPropertyKey ValuePropertyKey =
                  System.Windows.DependencyProperty.RegisterReadOnly("Value", typeof(string),
                    typeof(ReadOnlyStyleTarget), new System.Windows.PropertyMetadata(""));
                public static readonly System.Windows.DependencyProperty ValueProperty = ValuePropertyKey.DependencyProperty;
                public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
              }
            }
            """;
        AssertFailure(Prepare(Style(Setter("Value", value), target: "local:ReadOnlyStyleTarget"),
            extraSource: source), "WXSG0218", value);
    }
    [Fact]
    public void Style_setters_retain_the_existing_readonly_bind_option_contract()
    {
        foreach (var option in new[] { "Mode=TwoWay", "Source=Other" })
        {
            var value = "{wx:Bind Name, " + option + "}";
            AssertFailure(Prepare(Style(Setter("Text", value))), "WXSG0215", value);
        }
    }

    [Fact]
    public void Resources_triggers_value_objects_and_untyped_nested_styles_do_not_inherit_admission()
    {
        const string value = "{wx:Bind Name}";
        var contents = new[]
        {
            "<Style.Resources><TextBlock x:Key=\"Resource\" Text=\"" + value + "\" /></Style.Resources>",
            "<Style.Triggers><Trigger Property=\"IsEnabled\" Value=\"True\">" + Setter("Text", value) + "</Trigger></Style.Triggers>",
            "<Setter Property=\"Tag\"><Setter.Value><TextBlock Text=\"" + value + "\" /></Setter.Value></Setter>",
            "<Style.Resources>" + Style(Setter("Text", value), model: null, key: "Inner") + "</Style.Resources>"
        };
        foreach (var content in contents)
            AssertFailure(Prepare(Style(content)), "WXSG0218", value);
    }

    [Theory]
    [InlineData("Border", "DataContext")]
    [InlineData("ContentPresenter", "Content")]
    public void Parent_source_setters_require_a_local_parent_hint_without_changing_sibling_scope(
        string target, string property)
    {
        const string parentValue = "{wx:Bind Child}";
        var unknown = Prepare(Style(Setter(property, parentValue) + Setter("Tag", "{wx:Bind Name}"),
            target: target, model: "local:ChildModel"));
        AssertFailure(unknown, "WXSG0215", parentValue);

        var typed = Prepare(Style(
            Setter(property, parentValue, " x:DataType=\"local:ParentModel\"") + Setter("Tag", "{wx:Bind Name}"),
            target: target, model: "local:ChildModel"), classless: false);
        var (_, parent) = Factory(typed, count: 2);
        AssertPath(parent, "NativePrepareFixture.ParentModel", "Child");
        var (_, sibling) = Factory(typed, count: 2, id: 1);
        AssertPath(sibling, "NativePrepareFixture.ChildModel", "Name");
    }

    private static string Setter(string property, string value, string extra = "")
        => "<Setter Property=\"" + property + "\"" + extra + " Value=\"" + value + "\" />\n";

    private static string Style(string content, string target = "TextBlock",
        string? model = "local:Model", string key = "S")
        => "<Style x:Key=\"" + key + "\"" + (model is null ? "" : " x:DataType=\"" + model + "\"")
            + (target.Length == 0 ? "" : " TargetType=\"" + target + "\"") + ">\n" + content + "</Style>";

    private static NativeFixture Prepare(string body, bool classless = true,
        string? rootModel = "local:Model", string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare(classless ? "<TextBlock />" : "<UserControl.Resources>"
            + body + "</UserControl.Resources>", dataType: rootModel, declarations: "xmlns:e=\"urn:wxsg\"", extraSource: extraSource);
        if (!classless) return schema;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:wxsg\" xmlns:e=\"urn:wxsg\">\n"
            + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/native-style-compiled/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static (Assembly Assembly, Binding Binding) Factory(NativeFixture fixture, int count = 1, int id = 0)
    {
        fixture.AssertSuccess(count);
        using var image = new MemoryStream();
        var result = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var factory = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Assert.IsType<Binding>(factory.Invoke(null, new object[] { id })));
    }

    private static PropertyDescriptor[] AssertPath(Binding binding, string root, params string[] names)
    {
        var steps = binding.Path.PathParameters.Cast<PropertyDescriptor>().ToArray();
        Assert.Equal(names, steps.Select(step => step.Name));
        Assert.Equal(root, steps[0].ComponentType.FullName);
        Assert.All(steps, step => Assert.True(step.IsReadOnly));
        Assert.Same(DependencyProperty.UnsetValue, steps[0].GetValue(new object()));
        return steps;
    }

    private static void AssertFailure(NativeFixture fixture, string id, string value)
    {
        fixture.AssertFailure(id);
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(id, error.Id);
        var attribute = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes().Where(candidate => candidate.Value == value));
        var location = (IXmlLineInfo)attribute;
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(location.LineNumber, error.Line);
        Assert.Equal(location.LinePosition, error.Column);
    }
}
