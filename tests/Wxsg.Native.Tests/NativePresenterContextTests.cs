using System;
using System.Collections.Immutable;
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

public sealed class NativePresenterContextTests
{
    private const string Models = """
        namespace PresenterContextFixture {
          public class ParentModel {
            public ChildModel Child { get; } = new ChildModel();
            public string ParentOnly => "parent";
          }
          public class ChildModel {
            public string Name => "child";
            public bool Flag => true;
          }
          public class HiddenPresenter : System.Windows.Controls.ContentPresenter {
            public new static readonly System.Windows.DependencyProperty ContentProperty =
              System.Windows.DependencyProperty.Register("Content", typeof(object), typeof(HiddenPresenter));
            public new object Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
          }
          public class WrapperPresenter : System.Windows.Controls.ContentPresenter {
            public new object Content { get; set; } = null!;
          }
        }
        """;

    [Fact]
    public void Typed_presenter_reads_content_from_parent_and_tag_from_its_declared_child()
    {
        Assert.Empty(Validate(Prepare(Presenter()), false));
    }

    [Fact]
    public void Typed_presenter_still_reports_an_invalid_parent_content_path()
    {
        const string value = "{Binding MissingParent}";
        var fixture = Prepare(Presenter(value: value));
        AssertPathError(fixture, false, "ParentModel", "Content", value);
    }

    [Fact]
    public void Untyped_presenter_without_content_does_not_borrow_the_outer_model()
    {
        Assert.Empty(Validate(Prepare("<ContentPresenter Tag=\"{Binding MissingOnParent}\" />"), false));
    }

    [Fact]
    public void Untyped_presenter_keeps_content_parent_checked_and_other_bindings_untyped()
    {
        const string value = "{Binding MissingParent}";
        var fixture = Prepare("<ContentPresenter Content=\"" + value + "\" Tag=\"{Binding Name}\" />");
        AssertPathError(fixture, false, "ParentModel", "Content", value);
    }

    [Fact]
    public void Explicit_source_and_template_binding_values_remain_native_fallback()
    {
        const string source = "{Binding MissingSource, Source={StaticResource Parent}}";
        const string template = "{TemplateBinding Content}";
        var fixture = Prepare("<UserControl.Resources><vm:ParentModel x:Key=\"Parent\" /></UserControl.Resources>"
            + "<StackPanel>" + Presenter(value: source) + Presenter(value: template) + "</StackPanel>");
        Assert.Empty(Validate(fixture, false));
        var values = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("ContentPresenter", NativeTestSchema.Presentation))
            .Select(node => (string?)node.Attribute("Content")).ToArray();
        Assert.Equal(new[] { source, template }, values);
    }

    [Fact]
    public void Direct_owned_content_expression_uses_the_known_parent_contract()
    {
        var fixture = Prepare(Presenter(value: "{wx:Expression Child}"));
        AssertOwnedFactory(fixture, "ChildModel");
    }

    [Fact]
    public void Contentcontrol_receiver_keeps_its_own_context_despite_the_shared_content_dp()
    {
        const string value = "{Binding Child}";
        var fixture = Prepare("<ContentControl x:DataType=\"vm:ChildModel\" Content=\"" + value + "\" Tag=\"{Binding Name}\" />");
        AssertPathError(fixture, false, "ChildModel", "Content", value);
    }

    [Fact]
    public void Classless_presenter_style_keeps_parent_content_unknown_and_sibling_child_typed()
    {
        Assert.Empty(Validate(Prepare(Style(), true), true));
    }

    [Fact]
    public void Style_contract_does_not_supply_the_unknown_parent_of_an_owned_content_expression()
    {
        const string value = "{wx:Expression ParentOnly}";
        var fixture = Prepare(Style(value: value), true);
        fixture.AssertFailure("TX0201");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Contains("x:DataType", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, "Value", value);
    }

    [Fact]
    public void Classed_setter_can_explicitly_type_the_parent_of_its_content_expression()
    {
        var fixture = Prepare("<UserControl.Resources>" + Style(value: "{wx:Expression ParentOnly}", setterHint: true)
            + "</UserControl.Resources>");
        AssertOwnedFactory(fixture, "parent");
    }

    [Fact]
    public void Contentcontrol_owner_on_a_presenter_selects_the_same_parent_source_dp()
    {
        Assert.Empty(Validate(Prepare(Presenter(property: "ContentControl.Content")), false));
    }

    [Fact]
    public void A_genuine_new_presenter_content_dp_keeps_its_declared_own_context()
    {
        const string value = "{Binding Child}";
        var fixture = Prepare(Presenter(type: "vm:HiddenPresenter"));
        AssertPathError(fixture, false, "ChildModel", "Content", value);
    }

    [Fact]
    public void Explicit_presenter_owner_selects_parent_source_past_a_hidden_registration()
    {
        Assert.Empty(Validate(Prepare(Presenter(type: "vm:HiddenPresenter", property: "ContentPresenter.Content")), false));
    }

    [Fact]
    public void Hiding_only_the_clr_wrapper_does_not_replace_the_canonical_content_dp()
    {
        Assert.Empty(Validate(Prepare(Presenter(type: "vm:WrapperPresenter")), false));
    }

    [Fact]
    public void Broad_frameworkelement_style_target_cannot_prove_the_content_source_model()
    {
        Assert.Empty(Validate(Prepare(Style(target: "FrameworkElement", property: "ContentPresenter.Content"), true), true));
    }

    private static string Presenter(string type = "ContentPresenter", string property = "Content", string value = "{Binding Child}")
        => "<" + type + " x:DataType=\"vm:ChildModel\" " + property + "=\"" + value + "\" Tag=\"{Binding Name}\" />";

    private static string Style(string target = "ContentPresenter", string property = "Content",
        string value = "{Binding Child}", bool setterHint = false)
        => "<Style x:Key=\"S\" x:DataType=\"vm:ChildModel\" TargetType=\"" + target + "\">\n"
            + "<Setter Property=\"" + property + "\"" + (setterHint ? " x:DataType=\"vm:ParentModel\"" : "")
            + " Value=\"" + value + "\" />\n<Setter Property=\"Tag\" Value=\"{Binding Name}\" />\n</Style>";

    private static NativeFixture Prepare(string body, bool classless = false)
    {
        var schema = NativeTestSchema.Prepare(body, dataType: "vm:ParentModel",
            declarations: "xmlns:vm=\"clr-namespace:PresenterContextFixture\"", extraSource: Models);
        if (!classless) return schema;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:vm=\"clr-namespace:PresenterContextFixture\" xmlns:wx=\"urn:typed-xaml\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/presenter-context/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static ImmutableArray<DiagnosticInfo> Validate(NativeFixture fixture, bool classless)
    {
        fixture.AssertSuccess(0);
        return classless
            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken)
            : WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken);
    }

    private static void AssertPathError(NativeFixture fixture, bool classless, string model, string attribute, string value)
    {
        var error = Assert.Single(Validate(fixture, classless));
        Assert.Equal("TX0210", error.Id);
        Assert.Contains("PresenterContextFixture." + model, error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error, attribute, value);
    }

    private static void AssertOwnedFactory(NativeFixture fixture, string expected)
    {
        fixture.AssertSuccess(1);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken));
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { 0 }));
        var parent = Activator.CreateInstance(assembly.GetType("PresenterContextFixture.ParentModel", true)!)!;
        var child = Activator.CreateInstance(assembly.GetType("PresenterContextFixture.ChildModel", true)!)!;
        var result = binding.Converter.Convert(new[] { parent }, typeof(object), null!, CultureInfo.InvariantCulture);
        if (expected == "ChildModel") Assert.Equal("PresenterContextFixture.ChildModel", result.GetType().FullName);
        else Assert.Equal(expected, result);
        Assert.Same(DependencyProperty.UnsetValue,
            binding.Converter.Convert(new[] { child }, typeof(object), null!, CultureInfo.InvariantCulture));
        Assert.Null(Application.Current);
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
