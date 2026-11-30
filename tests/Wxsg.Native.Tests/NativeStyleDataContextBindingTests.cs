using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeStyleDataContextBindingTests
{
    private const string Models = """
        namespace StyleDataContextFixture {
          public class ParentModel {
            public ChildModel Child => throw new System.InvalidOperationException("Compile-only model.");
            public string ParentOnly => throw new System.InvalidOperationException("Compile-only model.");
          }
          public class ChildModel {
            public string Label { get; private set; } = "label";
            public string WritableName { get; set; } = "name";
            public string Name => throw new System.InvalidOperationException("Compile-only model.");
            public bool Flag => throw new System.InvalidOperationException("Compile-only model.");
          }
          public class NestedModel {
            public string Caption => throw new System.InvalidOperationException("Compile-only model.");
          }
          public static class NativeProperties {
            public static readonly System.Windows.DependencyProperty UnprovenProperty = ChooseProperty();
            private static System.Windows.DependencyProperty ChooseProperty() =>
              System.Environment.TickCount >= 0
                ? System.Windows.FrameworkElement.DataContextProperty
                : System.Windows.FrameworkElement.TagProperty;
          }
          public class WrapperBorder : System.Windows.Controls.Border {
            public new object DataContext { get; set; } = null!;
          }
          public class HiddenBorder : System.Windows.Controls.Border {
            public new static readonly System.Windows.DependencyProperty DataContextProperty =
              System.Windows.DependencyProperty.Register("DataContext", typeof(object), typeof(HiddenBorder));
            public new object DataContext {
              get => GetValue(DataContextProperty);
              set => SetValue(DataContextProperty, value);
            }
          }
        }
        """;

    [Theory]
    [InlineData(false, false, false, "DataContext", "Child", false)]
    [InlineData(true, false, false, "DataContext", "Child", false)]
    [InlineData(false, true, false, "DataContext", "UnknownParentPath", false)]
    [InlineData(true, true, true, "DataContext", "Child", true)]
    [InlineData(false, false, true, "FrameworkElement.DataContext", "Child", false)]
    public void Canonical_context_setter_reads_an_unknown_parent_without_changing_the_sibling_model(
        bool classless, bool objectBinding, bool wrapper, string property, string path, bool propertyElement)
    {
        var fixture = Prepare(classless, Style(property, path, "{Binding Name}", objectBinding, wrapper, propertyElement: propertyElement));
        Assert.Empty(Validate(fixture, classless));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Context_setter_exception_does_not_hide_a_direct_sibling_typo(bool classless)
    {
        const string value = "{Binding Nmae}";
        var fixture = Prepare(classless, Style("DataContext", "Child", value));
        var error = Assert.Single(Validate(fixture, classless));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", value);
    }

    [Fact]
    public void Explicit_alternate_source_remains_native_fallback()
    {
        var resources = "<Style.Resources><vm:ParentModel x:Key=\"Parent\" /></Style.Resources>";
        var fixture = Prepare(true, Style("DataContext", "Child",
            "{Binding ParentOnly, Source={StaticResource Parent}}", resources: resources));
        Assert.Empty(Validate(fixture, true));
    }

    [Fact]
    public void Nested_typed_template_keeps_its_own_contract()
    {
        const string path = "Captiom";
        var resources = "<Style.Resources><DataTemplate x:Key=\"T\" x:DataType=\"vm:NestedModel\">"
            + "<TextBlock Text=\"{Binding " + path + "}\" /></DataTemplate></Style.Resources>";
        var fixture = Prepare(true, Style("DataContext", "Child", "{Binding Name}", resources: resources));
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.NestedModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Text", "{Binding " + path + "}");
    }

    [Fact]
    public void A_distinct_custom_datacontext_dp_keeps_ordinary_child_model_validation()
    {
        const string value = "{Binding Child}";
        var fixture = Prepare(true, Style("DataContext", "Child", "{Binding Name}", target: "vm:HiddenBorder"));
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", value);
    }

    [Theory]
    [InlineData("vm:HiddenBorder", "FrameworkElement.DataContext")]
    [InlineData("vm:WrapperBorder", "DataContext")]
    public void Canonical_dp_identity_survives_an_explicit_owner_or_only_a_hidden_clr_wrapper(string target, string property)
    {
        var fixture = Prepare(true, Style(property, "Child",
            "{Binding Name}", target: target));
        Assert.Empty(Validate(fixture, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_style_contract_does_not_type_an_owned_datacontext_source_expression(bool classless)
    {
        const string value = "{wx:Expression Name}";
        AssertExpressionFailure(Prepare(classless, ExpressionStyle(value)), value);
    }

    [Fact]
    public void A_class_backed_setter_can_explicitly_declare_its_parent_source_contract()
    {
        var fixture = Prepare(false, ExpressionStyle("{wx:Expression Child}", ownSetterModel: true));
        fixture.AssertSuccess(1);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_explicit_parent_setter_contract_does_not_borrow_the_style_child_member()
    {
        const string value = "{wx:Expression Name}"; // ChildModel has Name; ParentModel does not.
        var error = AssertExpressionFailure(Prepare(false, ExpressionStyle(value, ownSetterModel: true)), value);
        Assert.Contains("Name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unproven_native_property_skips_only_its_own_value_path()
    {
        const string typo = "{Binding Nmae}";
        var fixture = Prepare(true, """
            <Style x:Key="S" x:DataType="vm:ChildModel" TargetType="Border">
              <Setter Property="{x:Static vm:NativeProperties.UnprovenProperty}" Value="{Binding Child}" />
              <Setter Property="Tag" Value="{Binding Nmae}" />
            </Style>
            """);
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", typo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Proven_other_static_property_forms_keep_the_child_model_path_check(bool objectStatic)
    {
        const string value = "{Binding Nmae}";
        var setter = objectStatic
            ? "<Setter><Setter.Property><x:Static Member=\"FrameworkElement.TagProperty\" /></Setter.Property>"
                + "<Setter.Value><Binding Path=\"Nmae\" /></Setter.Value></Setter>"
            : "<Setter Property=\"{x:Static FrameworkElement.TagProperty}\" Value=\"" + value + "\" />";
        var fixture = Prepare(!objectStatic,
            "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"Border\">" + setter + "</Style>");
        var error = Assert.Single(Validate(fixture, !objectStatic));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, objectStatic ? "Path" : "Value", objectStatic ? "Nmae" : value);
    }

    [Fact]
    public void Framework_content_element_datacontext_keeps_its_parent_source_boundary()
    {
        var fixture = Prepare(true, Style("DataContext", "Child", "{Binding Name}", target: "Paragraph"));
        Assert.Empty(Validate(fixture, true));
    }

    [Fact]
    public void Object_type_target_is_resolved_before_classifying_each_setter_value()
    {
        const string value = "{Binding Nmae}";
        var fixture = Prepare(true, """
            <Style x:Key="S" x:DataType="vm:ChildModel">
              <Style.TargetType><x:Type TypeName="Border" /></Style.TargetType>
              <Setter Property="DataContext" Value="{Binding Child}" />
              <Setter Property="Tag" Value="{Binding Nmae}" />
            </Style>
            """);
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", value);
    }

    [Fact]
    public void Classed_style_resource_setter_does_not_borrow_the_direct_target_or_model()
    {
        const string resource = "<Style.Resources><Setter x:Key=\"Unused\" Property=\"Tag\" "
            + "Value=\"{Binding UnknownResourcePath}\" /></Style.Resources>";
        var valid = Prepare(false, "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"Border\">"
            + resource + "<Setter Property=\"Tag\" Value=\"{Binding Name}\" /></Style>");
        Assert.Empty(Validate(valid, false));
        const string typo = "{Binding Nmae}";
        var invalid = Prepare(false, "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"Border\">"
            + resource + "<Setter Property=\"Tag\" Value=\"" + typo + "\" /></Style>");
        var error = Assert.Single(Validate(invalid, false));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("StyleDataContextFixture.ChildModel", error.Message, StringComparison.Ordinal);
        AssertLocation(invalid, error, "Value", typo);
    }

    [Theory]
    [InlineData(false, "Name")]
    [InlineData(true, "Name")]
    [InlineData(true, "Label")]
    public void Canonical_automation_name_checks_twoway_source_writability_at_the_original_setter_value(bool classless, string path)
    {
        var value = "{Binding " + path + ", Mode=TwoWay}";
        var fixture = Prepare(classless, "<Style x:Key=\"Automation\" x:DataType=\"vm:ChildModel\" TargetType=\"MenuItem\">\n"
            + "<Setter Property=\"AutomationProperties.Name\" Value=\"" + value + "\" />\n</Style>");
        var error = Assert.Single(Validate(fixture, classless));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", value);
    }

    [Theory]
    [InlineData("Name", "OneWay")]
    [InlineData("WritableName", "TwoWay")]
    public void Supported_automation_name_bindings_remain_native_and_preserve_the_authored_value(string path, string mode)
    {
        var value = "{Binding " + path + ", Mode=" + mode + "}";
        var fixture = Prepare(true, "<Style x:Key=\"Automation\" x:DataType=\"vm:ChildModel\" TargetType=\"MenuItem\">\n"
            + "<Setter Property=\"AutomationProperties.Name\" Value=\"" + value + "\" />\n</Style>");
        Assert.Empty(Validate(fixture, true));
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Equal(value, Assert.Single(prepared.Descendants(XName.Get("Setter", NativeTestSchema.Presentation)))
            .Attribute("Value")!.Value);
    }

    [Theory]
    [InlineData("System.Windows.Automation", "AutomationProperties")]
    [InlineData("OtherAutomation", "CustomOwner")]
    public void Untrusted_automation_metadata_does_not_borrow_framework_registration_proof(string clrNamespace, string ownerName)
    {
        var seed = Prepare(true, "<Style x:Key=\"Seed\" TargetType=\"MenuItem\" />");
        const string source = """
            namespace System.Windows.Automation {
              public static class AutomationProperties {
                public static readonly System.Windows.DependencyProperty NameProperty =
                  System.Windows.DependencyProperty.RegisterAttached("Name", typeof(string), typeof(AutomationProperties));
                public static string GetName(System.Windows.DependencyObject target) => (string)target.GetValue(NameProperty);
                public static void SetName(System.Windows.DependencyObject target, string value) => target.SetValue(NameProperty, value);
              }
            }
            namespace OtherAutomation {
              public static class CustomOwner {
                public static readonly System.Windows.DependencyProperty NameProperty =
                  System.Windows.DependencyProperty.RegisterAttached("Name", typeof(string), typeof(CustomOwner));
                public static string GetName(System.Windows.DependencyObject target) => (string)target.GetValue(NameProperty);
                public static void SetName(System.Windows.DependencyObject target, string value) => target.SetValue(NameProperty, value);
              }
            }
            """;
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("AutomationLookalike",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source)], seed.Compilation.References,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var image = new System.IO.MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var reference = Microsoft.CodeAnalysis.MetadataReference.CreateFromImage(image.ToArray());
        const string typo = "{Binding Nmae}";
        // Opaque application metadata keeps native fallback for its own value;
        // a normal sibling setter must still use the declared ChildModel.
        var fixture = Prepare(true, "<Style x:Key=\"Automation\" x:DataType=\"vm:ChildModel\" TargetType=\"MenuItem\">\n"
            + "<Setter Property=\"{x:Static meta:" + ownerName + ".NameProperty}\" Value=\"{Binding Label, Mode=TwoWay}\" />\n"
            + "<Setter Property=\"Tag\" Value=\"" + typo + "\" />\n</Style>", reference,
            "xmlns:meta=\"clr-namespace:" + clrNamespace + ";assembly=AutomationLookalike\"");
        var assembly = Assert.IsAssignableFrom<Microsoft.CodeAnalysis.IAssemblySymbol>(fixture.Compilation.GetAssemblyOrModuleSymbol(reference));
        var owner = assembly.GetTypeByMetadataName(clrNamespace + "." + ownerName);
        Assert.NotNull(owner);
        Assert.Contains(owner.GetMembers("NameProperty"), member => member is Microsoft.CodeAnalysis.IFieldSymbol field && field.IsStatic && field.IsReadOnly);
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        AssertLocation(fixture, error, "Value", typo);
    }

    [Fact]
    public void Canonical_automation_registration_survives_a_source_field_alias_and_addowner()
    {
        const string aliasSource = """
            namespace StyleDataContextFixture {
              public static class AutomationAlias {
                public static readonly System.Windows.DependencyProperty NameProperty =
                  System.Windows.Automation.AutomationProperties.NameProperty.AddOwner(typeof(System.Windows.Controls.MenuItem));
              }
            }
            """;
        const string value = "{Binding Label, Mode=TwoWay}";
        var fixture = Prepare(true, "<Style x:Key=\"Automation\" x:DataType=\"vm:ChildModel\" TargetType=\"MenuItem\">\n"
            + "<Setter Property=\"{x:Static vm:AutomationAlias.NameProperty}\" Value=\"" + value + "\" />\n</Style>",
            extraSource: aliasSource);
        var error = Assert.Single(Validate(fixture, true));
        Assert.Equal("WXSG0210", error.Id);
        AssertLocation(fixture, error, "Value", value);
    }

    private static string ExpressionStyle(string value, bool ownSetterModel = false)
        => "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"Border\">\n"
            + "<Setter Property=\"DataContext\"" + (ownSetterModel ? " x:DataType=\"vm:ParentModel\"" : "")
            + " Value=\"" + value + "\" />\n<Setter Property=\"Tag\" Value=\"{Binding Name}\" />\n</Style>";

    private static DiagnosticInfo AssertExpressionFailure(NativeFixture fixture, string value)
    {
        fixture.AssertFailure("WXSG0201");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal("WXSG0201", error.Id);
        AssertLocation(fixture, error, "Value", value);
        return error;
    }

    private static string Style(string property, string path, string tag, bool objectBinding = false,
        bool wrapper = false, string target = "Border", string resources = "", bool propertyElement = false)
    {
        var contextSetter = objectBinding
            ? "<Setter Property=\"" + property + "\"><Setter.Value><Binding Path=\"" + path + "\" /></Setter.Value></Setter>"
            : "<Setter Property=\"" + property + "\" Value=\"{Binding " + path + "}\" />";
        if (propertyElement)
            contextSetter = "<Setter><Setter.Property>" + property + "</Setter.Property><Setter.Value>"
                + "<Binding Path=\"" + path + "\" /></Setter.Value></Setter>";
        var setters = contextSetter + "\n<Setter Property=\"Tag\" Value=\"" + tag + "\" />";
        if (wrapper) setters = "<Style.Setters>\n" + setters + "\n</Style.Setters>";
        return "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"" + target + "\">\n"
            + resources + "\n" + setters + "\n</Style>";
    }

    private static NativeFixture Prepare(bool classless, string style, Microsoft.CodeAnalysis.MetadataReference? reference = null, string declarations = "", string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare("<UserControl.Resources>" + style + "</UserControl.Resources>",
            dataType: "vm:ParentModel", declarations: "xmlns:vm=\"clr-namespace:StyleDataContextFixture\" " + declarations, extraSource: Models + extraSource, reference: reference);
        if (!classless) return schema;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
             + "\" xmlns:vm=\"clr-namespace:StyleDataContextFixture\" xmlns:wx=\"urn:wxsg\" " + declarations + ">\n" + style + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/style-data-context/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static ImmutableArray<DiagnosticInfo> Validate(NativeFixture fixture, bool classless)
    {
        fixture.AssertSuccess(0);
        var original = fixture.ParseOriginal();
        return classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken)
            : WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
    }

    private static void AssertLocation(NativeFixture fixture, DiagnosticInfo error, string attribute, string value)
    {
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes(attribute).Where(candidate => candidate.Value == value));
        var location = (IXmlLineInfo)owner;
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(location.LineNumber, error.Line);
        Assert.Equal(location.LinePosition, error.Column);
    }
}
