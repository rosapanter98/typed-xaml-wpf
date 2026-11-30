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
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeElementExpressionTests
{
    private const string FocusValue =
        "{wx:Visible 'Name == &quot;&quot; &amp;&amp; !Element.IsKeyboardFocusWithin', ElementName=Editor, FallbackValue=Collapsed}";

    [Theory]
    [InlineData("readonly-focus-dp")]
    [InlineData("inline-style")]
    [InlineData("named-clr-event-and-normal-vm-member")]
    public void Page_named_elements_emit_compilable_observations_without_reading_getters(string shape)
    {
        string body, member;
        if (shape == "inline-style")
        {
            body = "<Grid><TextBox x:Name=\"Editor\" /><Border><Border.Style>"
                + "<Style TargetType=\"Border\" x:DataType=\"local:Model\"><Setter Property=\"Visibility\""
                + " Value=\"{e:Visible '!Element.IsKeyboardFocusWithin', ElementName='Editor'}\" />"
                + "</Style></Border.Style></Border></Grid>";
            member = "IsKeyboardFocusWithin";
        }
        else if (shape == "named-clr-event-and-normal-vm-member")
        {
            body = "<Grid><local:NotifyingEditor Name=\"Editor\" />"
                + "<Border Visibility=\"{wx:Visible Element.Ready, ElementName=Editor}\" /></Grid>";
            member = "Ready";
        }
        else
        {
            body = Page(FocusValue);
            member = "IsKeyboardFocusWithin";
        }

        var binding = Factory(Prepare(body));
        var named = binding.Bindings.OfType<Binding>().Where(item => item.ElementName == "Editor").ToArray();
        Assert.NotEmpty(named);
        Assert.Contains(named, item => Observes(item, member));
        if (member == "IsKeyboardFocusWithin")
            Assert.Contains(named.Where(item => item.Path is not null).SelectMany(item => item.Path.PathParameters).OfType<DependencyProperty>(),
                property => ReferenceEquals(property, UIElement.IsKeyboardFocusWithinProperty));
        if (shape == "readonly-focus-dp") Assert.Equal("Collapsed", binding.FallbackValue);
        Assert.Null(System.Windows.Application.Current);

        if (shape == "named-clr-event-and-normal-vm-member")
        {
            // Without ElementName, Element retains its existing meaning as a VM property.
            var ordinary = Prepare("<Border Visibility=\"{Element.Ready ? Visibility.Visible : Visibility.Collapsed}\" />",
                model: "local:VmElementModel");
            var vmBinding = Factory(ordinary);
            Assert.All(vmBinding.Bindings.OfType<Binding>(), item => Assert.True(string.IsNullOrEmpty(item.ElementName)));
            Assert.Contains(vmBinding.Bindings.OfType<Binding>(), item => Observes(item, "Element") || Observes(item, "Ready"));
        }
    }

    [Fact]
    public void Same_property_symbol_on_model_and_named_roots_keeps_both_observations()
    {
        var fixture = Prepare("""
            <Grid>
              <local:NotifyingEditor x:Name="Editor" />
              <Border Visibility="{wx:Visible 'Ready &amp;&amp; Element.Ready', ElementName=Editor}" />
            </Grid>
            """, model: "local:NotifyingEditor");
        var paths = Factory(fixture).Bindings.OfType<Binding>().ToArray();
        Assert.Contains(paths, item => string.IsNullOrEmpty(item.ElementName) && Observes(item, "Ready"));
        Assert.Contains(paths, item => item.ElementName == "Editor" && Observes(item, "Ready"));
    }

    [Fact]
    public void Nested_named_element_chain_keeps_its_element_source_and_each_property_step()
    {
        var binding = Factory(Prepare("""
            <Grid>
              <TextBox x:Name="Editor" />
              <Border Visibility="{wx:Visible 'Element.Text.Length == 0', ElementName=Editor}" />
            </Grid>
            """));
        Assert.Contains(binding.Bindings.OfType<Binding>(), item => item.ElementName == "Editor"
            && Observes(item, "Text") && Observes(item, "Length"));
    }
    [Theory]
    [InlineData("unknown-name")]
    [InlineData("duplicate-page-name")]
    [InlineData("unknown-property")]
    [InlineData("invalid-operator")]
    [InlineData("empty-option")]
    [InlineData("malformed-option")]
    [InlineData("duplicate-option")]
    [InlineData("nonliteral-option")]
    [InlineData("unused-option")]
    [InlineData("missing-model")]
    [InlineData("vm-element-collision")]
    [InlineData("data-template")]
    [InlineData("control-template")]
    [InlineData("resource-object")]
    [InlineData("name-only-in-template")]
    [InlineData("custom-scope-target")]
    [InlineData("inherited-custom-scope-target")]
    [InlineData("custom-scope-source")]
    [InlineData("inherited-custom-scope-source")]
    public void Unsupported_element_sources_fail_at_the_original_attribute_without_outputs(string shape)
    {
        var value = FocusValue;
        var body = Page(value);
        string? model = "local:Model";
        switch (shape)
        {
            case "unknown-name":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Missing}";
                body = Page(value);
                break;
            case "duplicate-page-name":
                body = "<Grid><TextBox x:Name=\"Editor\" /><TextBlock Name=\"Editor\" />"
                    + "<Border Visibility=\"" + value + "\" /></Grid>";
                break;
            case "unknown-property":
                value = "{wx:Visible Element.MissingProperty, ElementName=Editor}";
                body = Page(value);
                break;
            case "invalid-operator":
                value = "{wx:Visible 'Element.IsKeyboardFocusWithin + Count', ElementName=Editor}";
                body = Page(value);
                break;
            case "empty-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=''}";
                body = Page(value);
                break;
            case "malformed-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName}";
                body = Page(value);
                break;
            case "duplicate-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor, ElementName=Editor}";
                body = Page(value);
                break;
            case "nonliteral-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName={Binding Name}}";
                body = Page(value);
                break;
            case "unused-option":
                value = "{wx:Visible Flag, ElementName=Editor}";
                body = Page(value);
                break;
            case "missing-model":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor}";
                body = Page(value); model = null;
                break;
            case "vm-element-collision":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor}";
                body = Page(value); model = "local:VmElementModel";
                break;
            case "data-template":
                body = "<UserControl.Resources><DataTemplate x:Key=\"T\" x:DataType=\"local:Model\">"
                    + "<Border Visibility=\"" + value + "\" /></DataTemplate></UserControl.Resources>"
                    + "<TextBox x:Name=\"Editor\" />";
                break;
            case "control-template":
                body = "<UserControl.Resources><ControlTemplate x:Key=\"T\" TargetType=\"Button\" x:DataType=\"local:Model\">"
                    + "<Border Visibility=\"" + value + "\" /></ControlTemplate></UserControl.Resources>"
                    + "<TextBox x:Name=\"Editor\" />";
                break;
            case "resource-object":
                body = "<UserControl.Resources><Border x:Key=\"R\" x:DataType=\"local:Model\" Visibility=\"" + value
                    + "\" /></UserControl.Resources><TextBox x:Name=\"Editor\" />";
                break;
            case "name-only-in-template":
                body = "<Grid><ContentControl><ContentControl.ContentTemplate><DataTemplate>"
                    + "<TextBox x:Name=\"Editor\" /></DataTemplate></ContentControl.ContentTemplate></ContentControl>"
                    + "<Border Visibility=\"" + value + "\" /></Grid>";
                break;
            case "custom-scope-target":
            case "inherited-custom-scope-target":
            case "custom-scope-source":
            case "inherited-custom-scope-source":
                var scopeType = shape.StartsWith("inherited-", StringComparison.Ordinal) ? "InheritedScope" : "CustomScope";
                var target = "<Border Visibility=\"" + value + "\" />";
                var editor = "<TextBox x:Name=\"Editor\" />";
                body = shape.EndsWith("-source", StringComparison.Ordinal)
                    ? "<Grid><local:" + scopeType + ">" + editor + "</local:" + scopeType + ">" + target + "</Grid>"
                    : "<Grid>" + editor + "<local:" + scopeType + ">" + target + "</local:" + scopeType + "></Grid>";
                break;
            default: throw new ArgumentOutOfRangeException(nameof(shape));
        }

        var fixture = Prepare(body, model);
        fixture.AssertFailure("WXSG0201");
        var rawValue = value.Replace("&quot;", "\"").Replace("&amp;", "&");
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes().Where(attribute => attribute.Value == rawValue));
        var location = (IXmlLineInfo)owner;
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.Id == "WXSG0201"
            && diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition));
        Assert.True(error.IsError);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
    }

    private static string Page(string value)
        => "<Grid>\n<TextBox x:Name=\"Editor\" />\n<Border Visibility=\"" + value + "\" />\n</Grid>";

    private static NativeFixture Prepare(string body, string? model = "local:Model")
        => NativeTestSchema.Prepare(body, dataType: model, declarations: "xmlns:e=\"urn:wxsg\"", extraSource: Models);

    private static MultiBinding Factory(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var factory = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return Assert.IsType<MultiBinding>(factory.Invoke(null, new object[] { 0 }));
    }

    private static bool Observes(Binding binding, string member)
        => binding.Path?.Path?.Contains(member, StringComparison.Ordinal) == true
            || binding.Path?.PathParameters.OfType<PropertyDescriptor>().Any(property => property.Name == member) == true
            || binding.Path?.PathParameters.OfType<DependencyProperty>().Any(property => property.Name == member) == true;

    private const string Models = """
        namespace NativePrepareFixture {
          [System.Windows.Markup.NameScopeProperty("Scope")]
          public class CustomScope : System.Windows.Controls.StackPanel {
            public System.Windows.Markup.INameScope Scope { get; } = new System.Windows.NameScope();
          }
          public class InheritedScope : CustomScope { }
          public class NotifyingEditor : System.Windows.FrameworkElement {
            public bool Ready => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.EventHandler ReadyChanged { add {} remove {} }
          }
          public class VmElementModel : System.ComponentModel.INotifyPropertyChanged {
            public ElementState Element => throw new System.InvalidOperationException("Schema getters must not run.");
            public string Name => throw new System.InvalidOperationException("Schema getters must not run.");
            public bool Flag => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class ElementState : System.ComponentModel.INotifyPropertyChanged {
            public bool Ready => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;
}
