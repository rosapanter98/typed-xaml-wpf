using System;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeHierarchyBindingTests
{
    private const string Source = """
        namespace NativePrepareFixture
        {
            public sealed class TreeGroup : Model
            {
                public System.Collections.ObjectModel.ObservableCollection<TreeGroup> Children { get; } = new();
            }

            public sealed class HiddenHierarchy : System.Windows.HierarchicalDataTemplate
            {
                public new System.Windows.Data.BindingBase? ItemsSource { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("ItemsSource", "Children")]
    [InlineData("ItemsSource", "Children, Mode=OneTime")]
    [InlineData("p:HierarchicalDataTemplate.ItemsSource", "Children")]
    public void ClassBackedTemplateUsesItsOwnItemContractForChildren(string member, string binding)
    {
        var fixture = Prepare(Template($"{member}=\"{{wx:Bind {binding}}}\""));
        fixture.AssertSuccess(2);
        Assert.Contains("__source.@Children", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitlyTypedClasslessHierarchyUsesTheSameNativeBindingValue()
    {
        var schema = Prepare("<TextBlock />");
        const string body = """
            <HierarchicalDataTemplate x:Key="Hierarchy" x:DataType="local:TreeGroup" ItemsSource="{wx:Bind Children}">
              <TextBlock Text="{wx:Bind Name}" />
            </HierarchicalDataTemplate>
            """;
        var text = $"""
            <ResourceDictionary xmlns="{NativeTestSchema.Presentation}" xmlns:x="{NativeTestSchema.Xaml}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml">
              {body}
            </ResourceDictionary>
            """;
        const string path = "Resources/Hierarchy.xaml";
        var input = new XamlFileInput(path, path, "Page", text);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        new NativeFixture(schema.Compilation, input, schema.Options, result).AssertSuccess(2);
        Assert.Contains("__source.@Children", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ItemsSource=\"{wx:Bind Children, Mode=TwoWay}\"", "Mode=TwoWay")]
    [InlineData("ItemsSource=\"{wx:Bind Missing}\"", "Missing")]
    [InlineData("ItemsSource=\"{Binding Path=Children, FallbackValue={wx:Bind Children}}\"", "directly")]
    [InlineData("other:ItemsSource=\"{wx:Bind Children}\"", "dependency property")]
    [InlineData("other:HierarchicalDataTemplate.ItemsSource=\"{wx:Bind Children}\"", "dependency property")]
    public void UnsupportedHierarchyBindingsFailWithoutEmittingCompilerMarkup(string assignment, string reason)
    {
        var fixture = Prepare(Template(assignment));
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void MissingTemplateAnnotationDoesNotBorrowTheEnclosingTreeType()
    {
        var fixture = Prepare("""
            <TreeView>
              <TreeView.ItemTemplate>
                <HierarchicalDataTemplate ItemsSource="{wx:Bind Children}"><TextBlock /></HierarchicalDataTemplate>
              </TreeView.ItemTemplate>
            </TreeView>
            """, dataType: "local:TreeGroup");
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Message.Contains("explicit, resolvable x:DataType", StringComparison.Ordinal));
    }

    [Fact]
    public void AHiddenItemsSourceDoesNotBecomeACanonicalBindingSink()
    {
        var fixture = Prepare(Template("ItemsSource=\"{wx:Bind Children}\"", "local:HiddenHierarchy"));
        fixture.AssertFailure("TX0215");
    }

    private static NativeFixture Prepare(string markup, string? dataType = "local:Model")
        => NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: Source,
            declarations: $"xmlns:p=\"{NativeTestSchema.Presentation}\" xmlns:other=\"urn:other\"");

    private static string Template(string assignment, string template = "HierarchicalDataTemplate") => $$"""
        <TreeView>
          <TreeView.ItemTemplate>
            <{{template}} x:DataType="local:TreeGroup" {{assignment}}>
              <TextBlock Text="{wx:Bind Name}" />
            </{{template}}>
          </TreeView.ItemTemplate>
        </TreeView>
        """;
}
