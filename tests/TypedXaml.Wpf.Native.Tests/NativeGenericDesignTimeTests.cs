using System;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Compiler;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeGenericDesignTimeTests
{
    private const string Source = """
        namespace NativePrepareFixture;
        public sealed class Supplier { }
        public class Picker<T> : System.Windows.Controls.ListBox { public T? Item { get; set; } }
        public sealed class Editor : Model { public Supplier[] Suppliers { get; } = []; }
        public partial class View { private void Open(object sender, System.Windows.RoutedEventArgs args) { } }
        """;

    [Theory]
    [InlineData("local:Supplier", "", false)]
    [InlineData("Auto", "ItemsSource='{wx:Bind Suppliers}'", false)]
    [InlineData("Auto", "ItemsSource='{Bind Suppliers}'", true)]
    public void Named_child_exposes_a_closed_type_to_authored_CSharp(string argument, string source, bool implicitExtensions)
    {
        var fixture = NativeTestSchema.Prepare($"""
            <Grid x:DataType="local:Editor">
              <local:Picker x:Name="Vendors" wx:TypeArguments="{argument}" {source}/>
            </Grid>
            """, extraSource: Source, implicitExtensions: implicitExtensions);
        var declarations = new WpfNativeDesignTimeCompiler { ImplicitExtensions = implicitExtensions }
            .Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(declarations.Success, string.Join(Environment.NewLine, declarations.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(declarations.GeneratedSource),
            CSharpSyntaxTree.ParseText("""
                namespace NativePrepareFixture;
                public partial class View
                {
                    private Picker<Supplier> Picker => Vendors;
                    private Supplier? Selected => Vendors.Item;
                }
                """)));
    }

    [Theory]
    [InlineData("Grid", "DataContext")]
    [InlineData("ContentPresenter", "Content")]
    public void Auto_on_a_property_value_uses_the_same_parent_model_as_the_build(string owner, string property)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <{{owner}} x:DataType="local:Model">
              <{{owner}}.{{property}}>
                <local:Picker x:Name="Vendors" wx:TypeArguments="Auto" ItemsSource="{wx:Bind Suppliers}"/>
              </{{owner}}.{{property}}>
            </{{owner}}>
            """, "local:Editor", extraSource: Source);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var declarations = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(declarations.Success, string.Join(Environment.NewLine, declarations.Diagnostics));
        Assert.Contains("Picker<global::NativePrepareFixture.Supplier> Vendors;", declarations.GeneratedSource);
    }

    [Fact]
    public void Auto_does_not_reuse_a_model_across_a_DataContext_reset()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid DataContext="{Binding Other}">
              <local:Picker x:Name="Vendors" wx:TypeArguments="Auto" ItemsSource="{wx:Bind Suppliers}"/>
            </Grid>
            """, "local:Editor", extraSource: Source);
        var declarations = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Vendors", declarations.GeneratedSource);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0249");
    }

    [Fact]
    public void Ignored_directive_does_not_replace_an_ordinary_WPF_field()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button x:Name="OpenButton" wx:TypeArguments="local:Missing" />
            """, dataType: null, declarations: $"xmlns:mc='{WpfXmlNamespaces.MarkupCompatibility}' mc:Ignorable='wx'");
        var declarations = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(declarations.Success, string.Join(Environment.NewLine, declarations.Diagnostics));
        Assert.Contains("System.Windows.Controls.Button OpenButton;", declarations.GeneratedSource);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0249");
    }

    [Fact]
    public void Ordinary_event_proof_survives_a_generic_sibling_without_fabricating_a_wrapper_cast()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <local:Picker wx:TypeArguments="local:Supplier" Loaded="Open" />
              <Button Click="Open" />
            </StackPanel>
            """, dataType: null, extraSource: Source);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var receiver = Assert.Single(fixture.Result.EventReceivers);
        Assert.Equal("Click", receiver.EventName);
        var proof = NativeCSharpEventProof.Create(fixture.Compilation, "NativePrepareFixture.View", "NativePrepareFixture",
            TestContext.Current.CancellationToken, fixture.Result.EventReceivers);
        var evidence = XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(proof)));
        Assert.Equal("Click", (string?)Assert.Single(evidence.Elements("Receiver")).Attribute("EventName"));
    }

    [Fact]
    public void Discovery_resolves_aliases_and_ignores_foreign_directives_and_preview_subtrees()
    {
        var discovery = new WpfNativeXamlDiscovery("g=urn:typed-xaml");
        bool Select(string child) => discovery.IsAutomaticCandidate(
            $"<Page xmlns='{WpfXmlNamespaces.Presentation}' xmlns:x='{WpfXmlNamespaces.Xaml}' x:Class='App.View' " +
            $"xmlns:mc='{WpfXmlNamespaces.MarkupCompatibility}' xmlns:p='urn:preview' mc:Ignorable='p'>{child}</Page>",
            false, out _, out _);
        Assert.True(Select("<Picker g:TypeArguments='Auto'/>"));
        Assert.True(Select("<Picker xmlns:t='urn:typed-xaml' t:TypeArguments='local:Supplier'/>"));
        Assert.False(Select("<Picker xmlns:g='urn:other' g:TypeArguments='Auto'/>"));
        Assert.False(Select("<p:Design><Picker g:TypeArguments='Auto'/></p:Design>"));
        Assert.False(Select("<Picker x:TypeArguments='x:String'/>"));
    }
}
