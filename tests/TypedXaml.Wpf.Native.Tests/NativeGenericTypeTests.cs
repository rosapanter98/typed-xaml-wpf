using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeGenericTypeTests
{
    private const string Source = """
        using System.Windows;
        using System.Windows.Controls;
        namespace NativePrepareFixture
        {
            public class Picker<T> : ComboBox
            {
                protected Picker() { }
                public static readonly DependencyProperty SelectedProperty =
                    DependencyProperty.Register(nameof(Selected), typeof(T), typeof(Picker<T>));
                public T Selected { get => (T)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
            }
            public class Pair<T, U> : Control where T : class, new() where U : T { }
            public class Node<T> : Control where T : System.IComparable<T> { }
            public class Customer { public string Address { get; } = ""; }
            public sealed class Company : Customer { }
            public sealed class Supplier { }
            public class Shop : Model
            {
                public Customer Customer { get; } = new();
                public Customer[] Customers { get; } = [];
                public Supplier Supplier { get; } = new();
            }
            internal class Hidden { }
            internal class Internal<T> : Control { }
            public sealed class Final<T> : Control { }
            public abstract class Abstract<T> : Control { }
            public class PrivateCtor<T> : Control { private PrivateCtor() { } }
            public class Constructor<T> : Control { public Constructor(int count) { } }
            public class NonControl<T> { }
        }
        namespace Other { public sealed class Supplier { } }
        """;

    [Fact]
    public void Repeated_closed_types_keep_one_public_CLR_type_across_pages_and_prefixes()
    {
        var first = Prepare("""
            <Grid xmlns:__wxsg="urn:already-used">
              <local:Picker wx:TypeArguments="local:Supplier" x:Name="Vendor" Grid.Row="1">
                <local:Picker.ItemTemplate><DataTemplate><TextBlock/></DataTemplate></local:Picker.ItemTemplate>
                <FrameworkElement.ToolTip><TextBlock/></FrameworkElement.ToolTip>
              </local:Picker>
              <local:Picker xmlns:__wxsg1="urn:inner" wx:TypeArguments="local:Supplier"/>
              <local:Picker xmlns:other="clr-namespace:Other" wx:TypeArguments="other:Supplier"/>
            </Grid>
            """);
        Assert.True(first.Result.Success, string.Join(Environment.NewLine, first.Result.Diagnostics));
        var root = XDocument.Parse(first.Result.PreparedXaml).Root!;
        var children = root.Elements().Single().Elements().ToArray();
        Assert.Equal(children[0].Name, children[1].Name);
        Assert.NotEqual(children[0].Name, children[2].Name);
        Assert.Equal("Vendor", (string?)children[0].Attribute(XName.Get("Name", NativeTestSchema.Xaml)));
        Assert.Equal("1", (string?)children[0].Attribute("Grid.Row"));
        Assert.Equal(children[0].Name + ".ItemTemplate", children[0].Elements().First().Name.ToString());
        Assert.Equal(XName.Get("FrameworkElement.ToolTip", NativeTestSchema.Presentation), children[0].Elements().Last().Name);
        Assert.DoesNotContain("TypeArguments", first.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Equal((XNamespace)"urn:inner", children[1].GetNamespaceOfPrefix("__wxsg1"));

        var otherAssembly = Prepare("""<local:Picker xmlns:s="clr-namespace:NativePrepareFixture" wx:TypeArguments="s:Supplier"/>""");
        Assert.True(otherAssembly.Result.Success, string.Join(Environment.NewLine, otherAssembly.Result.Diagnostics));
        Assert.NotEqual(children[0].Name, XDocument.Parse(otherAssembly.Result.PreparedXaml).Root!.Elements().Single().Name);
        var second = new WpfNativeBindingCompiler().Prepare(otherAssembly.Input with { FilePath = "Second.xaml", TargetPath = "Second.xaml" },
            first.Compilation, first.Options, TestContext.Current.CancellationToken);
        Assert.True(second.Success, string.Join(Environment.NewLine, second.Diagnostics));
        Assert.Equal(children[0].Name, XDocument.Parse(second.PreparedXaml).Root!.Elements().Single().Name);
        var combined = first.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(first.Result.GeneratedSource),
            CSharpSyntaxTree.ParseText(second.GeneratedSource));
        NativeFixture.AssertCompiles(combined);
        var closed = combined.GetTypeByMetadataName(children[0].Name.NamespaceName.Substring("clr-namespace:".Length) +
            "." + children[0].Name.LocalName);
        Assert.NotNull(closed);
        Assert.Equal(2, closed.DeclaringSyntaxReferences.Length);
        Assert.True(closed.IsSealed);
        Assert.Equal(Microsoft.CodeAnalysis.Accessibility.Public, closed.DeclaredAccessibility);
        Assert.Equal("NativePrepareFixture.Picker<NativePrepareFixture.Supplier>", closed.BaseType!.ToDisplayString());
        Assert.Equal(Microsoft.CodeAnalysis.Accessibility.Public, Assert.Single(closed.InstanceConstructors).DeclaredAccessibility);
    }

    [Theory]
    [InlineData("local:Customer")]
    [InlineData("Auto")]
    public void Forward_element_sources_and_stock_item_templates_keep_their_closed_types(string argument)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel x:DataType="local:Shop">
              <StackPanel.Resources>
                <Style x:Key="EditorStyle" TargetType="ComboBox"><Setter Property="MinWidth" Value="150"/></Style>
              </StackPanel.Resources>
              <TextBlock Text="{Bind Selected.Address, ElementName=Editor}" />
              <local:Picker x:Name="Editor" wx:TypeArguments="{{argument}}" ItemsSource="{Bind Customers}" Style="{StaticResource EditorStyle}">
                <local:Picker.ItemTemplate>
                  <DataTemplate><TextBlock Text="{Binding Missing}" /></DataTemplate>
                </local:Picker.ItemTemplate>
              </local:Picker>
            </StackPanel>
            """, extraSource: Source, implicitExtensions: true);
        fixture.AssertSuccess(2);
        var advice = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            fixture.Input.Text, false, fixture.Result, TestContext.Current.CancellationToken);
        Assert.Contains(advice, item => item.Diagnostic.Id == "TX0210" &&
            item.Diagnostic.Message.Contains("Missing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_closed_dependency_property_reaches_the_normal_binding_checks(bool direct)
    {
        var valid = """<local:Picker wx:TypeArguments="local:Customer" Selected="{wx:Bind Customer}" />""";
        NativeTestSchema.Prepare(valid, "local:Shop", extraSource: Source, directBindings: direct).AssertSuccess(1);
        var wrong = valid.Replace("Bind Customer", "Bind Supplier", StringComparison.Ordinal);
        NativeTestSchema.Prepare(wrong, "local:Shop", extraSource: Source, directBindings: direct).AssertFailure("TX0248");
    }

    [Fact]
    public void A_generic_owners_DataContext_property_element_stops_the_outer_scope()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="local:Customer" Tag="{wx:Bind Customer}">
              <local:Picker.DataContext><local:Supplier /></local:Picker.DataContext>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void External_picker_and_multiple_or_recursive_constraints_compile()
    {
        var reference = NativeTestSchema.ControlReference("PickerLibrary", """
            namespace Widgets { public class Choice<T> : System.Windows.Controls.ListBox where T : class { } }
            """);
        var fixture = NativeTestSchema.Prepare("""
            <Grid xmlns:lib="clr-namespace:Widgets;assembly=PickerLibrary">
              <lib:Choice wx:TypeArguments="local:Customer" Tag="{wx:Bind Name}"/>
              <local:Pair wx:TypeArguments=" local:Customer , local:Company " />
              <local:Node wx:TypeArguments="System.Int32" />
            </Grid>
            """, extraSource: Source, reference: reference);
        fixture.AssertSuccess(1);
        Assert.Contains("global::Widgets.Choice<global::NativePrepareFixture.Customer>", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("Picker", "")]
    [InlineData("Picker", "local:Missing")]
    [InlineData("Picker", "local:Hidden")]
    [InlineData("Picker", "local:Customer,")]
    [InlineData("Picker", "local:Customer,local:Customer")]
    [InlineData("Pair", "local:Customer,local:Supplier")]
    [InlineData("Pair", "System.Int32,System.Int32")]
    [InlineData("Node", "local:Supplier")]
    [InlineData("Internal", "local:Customer")]
    [InlineData("Final", "local:Customer")]
    [InlineData("Abstract", "local:Customer")]
    [InlineData("PrivateCtor", "local:Customer")]
    [InlineData("Constructor", "local:Customer")]
    [InlineData("NonControl", "local:Customer")]
    public void Invalid_constructions_report_the_directive(string host, string arguments)
    {
        var fixture = Prepare($"<local:{host} wx:TypeArguments='{arguments}' />");
        fixture.AssertFailure("TX0249");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(fixture.Input.Text.Split('\n')[1].IndexOf("wx:TypeArguments", StringComparison.Ordinal) + 1, diagnostic.Column);
    }

    [Fact]
    public void Unsupported_placements_report_the_directive_and_stock_root_syntax_is_preserved()
    {
        Prepare("""<local:Picker x:TypeArguments="local:Customer" wx:TypeArguments="local:Customer" />""").AssertFailure("TX0249");
        Prepare("""<Grid><Grid.Children wx:TypeArguments="local:Supplier" /></Grid>""").AssertFailure("TX0249");
        NativeTestSchema.Prepare("<Grid/>", declarations: "wx:TypeArguments='local:Supplier'", extraSource: Source).AssertFailure("TX0249");
        var schema = Prepare("<Grid/>");
        var text = $"""
            <ResourceDictionary xmlns="{NativeTestSchema.Presentation}" xmlns:x="{NativeTestSchema.Xaml}"
                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:tx="urn:typed-xaml">
              <local:Picker x:Key="Picker" tx:TypeArguments="local:Customer"/>
            </ResourceDictionary>
            """;
        var input = new XamlFileInput("Resources.xaml", "Resources.xaml", "Page", text);
        var compiler = new WpfNativeBindingCompiler();
        var result = compiler.PrepareResourceDictionary(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        (schema with { Result = result }).AssertFailure("TX0249");
        var root = schema.Input with { Text = schema.Input.Text.Replace("<UserControl ", "<local:Picker x:TypeArguments='local:Supplier' ",
            StringComparison.Ordinal).Replace("</UserControl>", "</local:Picker>", StringComparison.Ordinal) };
        var prepared = compiler.Prepare(root, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        Assert.True(prepared.Success, string.Join(Environment.NewLine, prepared.Diagnostics));
        Assert.Equal("local:Supplier", (string?)XDocument.Parse(prepared.PreparedXaml).Root!.Attribute(XName.Get("TypeArguments", NativeTestSchema.Xaml)));
    }

    private static NativeFixture Prepare(string body) => NativeTestSchema.Prepare(body, "local:Shop", extraSource: Source);
}
