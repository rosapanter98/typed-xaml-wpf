using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTemplateParentExpressionTests
{
    private const string OwnerContract = """
        using System.Collections.ObjectModel;
        using System.Windows;
        using System.Windows.Controls;

        namespace NativePrepareFixture;

        public sealed class TemplateOwner : Control
        {
            public static readonly DependencyProperty DetailsProperty =
                DependencyProperty.Register(nameof(Details), typeof(DetailInfo), typeof(TemplateOwner));

            public static readonly DependencyProperty ItemsProperty =
                DependencyProperty.Register(nameof(Items), typeof(ObservableCollection<string>), typeof(TemplateOwner));

            public DetailInfo Details => (DetailInfo)GetValue(DetailsProperty);
            public ObservableCollection<string> Items => (ObservableCollection<string>)GetValue(ItemsProperty);
        }

        public sealed class DetailInfo : DependencyObject
        {
            public static readonly DependencyProperty ScoreProperty =
                DependencyProperty.Register(nameof(Score), typeof(int), typeof(DetailInfo));

            public int Score => (int)GetValue(ScoreProperty);
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_expression_input_observes_the_templated_parent_and_canonical_dp_paths(bool classless)
    {
        var fixture = Prepare(
            "{wx:TemplateBind Code='Details.Score + Items.Count', FallbackValue=missing, TargetNullValue=empty, StringFormat='{}{0} items'}",
            classless);
        var expression = CreateBinding(fixture);

        Assert.Equal(BindingMode.OneWay, expression.Mode);
        Assert.Equal("missing", expression.FallbackValue);
        Assert.Equal("empty", expression.TargetNullValue);
        Assert.Equal("{0} items", expression.StringFormat);

        var children = expression.Bindings.Cast<Binding>().ToArray();
        Assert.Equal(4, children.Length);
        Assert.All(children, child =>
            Assert.Equal(RelativeSourceMode.TemplatedParent, child.RelativeSource!.Mode));
        Assert.Equal(".", children[0].Path.Path);

        var observerNames = children.Skip(1)
            .Select(child => child.Path.PathParameters.OfType<DependencyProperty>().Select(dp => dp.Name).ToArray())
            .ToArray();
        Assert.Contains(observerNames, path => path.SequenceEqual(new[] { "Details", "Score" }));
        Assert.Equal(2, observerNames.Count(path => path.SequenceEqual(new[] { "Items" })));
    }

    [Theory]
    [InlineData("Code='Details.Score', Mode=TwoWay", "read-only")]
    [InlineData("Code='Details.Score', Converter={x:Null}", "read-only")]
    [InlineData("Code='Details.Score', Path=Details", "read-only")]
    [InlineData("Details, Code='Details.Score'", "omit the binding path")]
    [InlineData("Code='Missing + 1'", "Missing")]
    public void Invalid_expression_reports_an_authored_diagnostic(string arguments, string message)
    {
        var fixture = Prepare("{wx:TemplateBind " + arguments + "}", classless: false);

        fixture.AssertFailure("TX0201");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0201" &&
            diagnostic.FilePath == fixture.Input.FilePath && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    private static NativeFixture Prepare(string markup, bool classless)
    {
        var template = $$"""
            <ControlTemplate TargetType="local:TemplateOwner">
                <TextBlock Text="{{markup}}" />
            </ControlTemplate>
            """;
        if (!classless)
            return NativeTestSchema.Prepare($$"""
                <local:TemplateOwner>
                    <local:TemplateOwner.Template>{{template}}</local:TemplateOwner.Template>
                </local:TemplateOwner>
                """, dataType: null, extraSource: OwnerContract);

        var schema = NativeTestSchema.Prepare("<TextBlock />", dataType: null, extraSource: OwnerContract);
        var input = schema.Input with
        {
            Text = $$"""
                <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}"
                                    xmlns:x="{{NativeTestSchema.Xaml}}"
                                    xmlns:local="clr-namespace:NativePrepareFixture"
                                    xmlns:wx="urn:typed-xaml">
                    <Style TargetType="local:TemplateOwner">
                        <Setter Property="Template">
                            <Setter.Value>{{template}}</Setter.Value>
                        </Setter>
                    </Style>
                </ResourceDictionary>
                """
        };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        return schema with { Input = input, Result = result };
    }

    private static MultiBinding CreateBinding(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(candidate => candidate.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { 0 }));
    }
}
