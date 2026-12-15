using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Diagnostics;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeBatchedValidationTests
{
    [Theory]
    [InlineData("mixed-and-numeric-conversion", true)]
    [InlineData("enum-result", true)]
    [InlineData("classless-style", true)]
    [InlineData("nested-template-contexts", true)]
    [InlineData("private-root-and-enum", true)]
    [InlineData("private-enum-bool-qualifier", true)]
    [InlineData("invalid-operator", false)]
    [InlineData("missing-members-at-distinct-coordinates", false)]
    [InlineData("invalid-result-conversion", false)]
    [InlineData("reserved-probe-collisions", false)]
    [InlineData("repeated-valid-paths", true)]
    [InlineData("rewritten-conditional", true)]
    [InlineData("rewritten-conditional-with-error", false)]
    [InlineData("errors-with-valid-siblings", false)]
    [InlineData("source-alias-readonly-target", false)]
    public void Batched_and_serial_preparation_are_exactly_equivalent(string name, bool expectedSuccess)
    {
        var fixture = Create(name);
        WpfNativeBindingCompilation Run(bool batch)
        {
            var compiler = new WpfNativeBindingCompiler(batch);
            return fixture.Classless
                ? compiler.PrepareResourceDictionary(fixture.Schema.Input, fixture.Schema.Compilation, fixture.Schema.Options,
                    TestContext.Current.CancellationToken)
                : compiler.Prepare(fixture.Schema.Input, fixture.Schema.Compilation, fixture.Schema.Options,
                    TestContext.Current.CancellationToken);
        }

        // Both passes see the exact same original compilation, input, options and lexical owner.
        var serial = Run(false);
        var batched = Run(true);
        Assert.True(expectedSuccess == serial.Success,
            name + ": expected serial Success=" + expectedSuccess + "; actual=" + serial.Success + Environment.NewLine
            + string.Join(Environment.NewLine, serial.Diagnostics.Select(d => d.Id + " " + d.Message)));
        Assert.Equal(serial.Success, batched.Success);
        Assert.Equal(serial.PreparedXaml, batched.PreparedXaml);
        Assert.Equal(serial.GeneratedSource, batched.GeneratedSource);
        Assert.Equal(serial.BindingCount, batched.BindingCount);
        Assert.Equal(serial.HintName, batched.HintName);
        Assert.Equal(serial.SourceMap, batched.SourceMap);
        Assert.Equal(serial.Diagnostics.Select(Describe).ToArray(), batched.Diagnostics.Select(Describe).ToArray());

        if (expectedSuccess)
        {
            Assert.True(serial.BindingCount > 0);
            Assert.DoesNotContain(serial.Diagnostics, diagnostic => diagnostic.IsError);
            Assert.NotEmpty(serial.PreparedXaml);
            Assert.NotEmpty(serial.GeneratedSource);
        }
        else
        {
            Assert.Empty(serial.PreparedXaml);
            Assert.Empty(serial.GeneratedSource);
            Assert.Contains(serial.Diagnostics, diagnostic => diagnostic.IsError);
        }
        if (name == "missing-members-at-distinct-coordinates")
        {
            var errors = serial.Diagnostics.Where(diagnostic => diagnostic.IsError).ToArray();
            Assert.Equal(2, errors.Length);
            Assert.NotEqual(errors[0].Line, errors[1].Line);
        }
    }

    private static (string Id, string Message, string File, int Line, int Column, bool Error,
        DiagnosticSeverity? Severity) Describe(DiagnosticInfo diagnostic)
        => (diagnostic.Id, diagnostic.Message, diagnostic.FilePath, diagnostic.Line, diagnostic.Column,
            diagnostic.IsError, WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity);

    private static Fixture Create(string name) => name switch
    {
        "mixed-and-numeric-conversion" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name}" />
              <ProgressBar Value="{wx:Expression Count + 1}" />
              <Border Visibility="{wx:Visible Flag}" />
            </StackPanel>
            """),
        "enum-result" => Classed("""
            <local:EnumBase Value="{Flag ? Choice.Active : Choice.Normal}" />
            """),
        "classless-style" => Classless("""
            <Style x:Key="S" x:DataType="local:Model" TargetType="{x:Type Border}">
              <Setter Property="Tag" Value="{a:Bind Name}" />
              <Setter Property="Visibility" Value="{a:Visible Flag}" />
            </Style>
            """),
        "nested-template-contexts" => Classless("""
            <DataTemplate x:Key="Outer" x:DataType="local:Model">
              <StackPanel>
                <TextBlock Text="{wx:Bind Name}" />
                <ContentControl>
                  <ContentControl.ContentTemplate>
                    <DataTemplate x:DataType="local:ChildModel">
                      <TextBlock Text="{wx:Expression Name}" />
                    </DataTemplate>
                  </ContentControl.ContentTemplate>
                </ContentControl>
              </StackPanel>
            </DataTemplate>
            """),
        "private-root-and-enum" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name}" />
              <TextBlock Text="{State}" />
            </StackPanel>
            """, model: "local:View+PrivateRoot", source: PrivateOwner),
        "private-enum-bool-qualifier" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name}" />
              <Border IsEnabled="{State == SecretState.Active}" />
            </StackPanel>
            """, model: "local:View+PrivateRoot", source: PrivateOwner),
        "invalid-operator" => Classed("""
            <Border Tag="{wx:Expression Flag + Count}" />
            """),
        "missing-members-at-distinct-coordinates" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Missing}" />

              <TextBlock Text="{wx:Bind Missing}" />
            </StackPanel>
            """),
        "invalid-result-conversion" => Classed("""
            <ProgressBar Value="{wx:Expression Name}" />
            """),
        "reserved-probe-collisions" => Classed("""
            <StackPanel>
              <Border Tag="{wx:Expression Count + 1}" />
              <ProgressBar Value="{wx:Expression Count + 1}" />
              <TextBlock Text="{wx:Bind Name}" />
            </StackPanel>
            """, source: ProbeCollisions),
        "rewritten-conditional" => Classed("""
            <wx:If When="{wx:Bind Flag}">
              <TextBlock Text="{wx:Bind Name}" />
            </wx:If>
            """),
        "rewritten-conditional-with-error" => Classed("""
            <StackPanel>
              <wx:If When="{wx:Bind Flag}">
                <TextBlock Text="{wx:Bind Name}" />
              </wx:If>
              <ProgressBar Value="{wx:Expression Name}" />
            </StackPanel>
            """),
        "repeated-valid-paths" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Child.Name}" />
              <TextBlock Text="{wx:Bind Child.Name}" />
              <ProgressBar Value="{Count + 1}" />
              <ProgressBar Value="{Count + 1}" />
            </StackPanel>
            """),
        "errors-with-valid-siblings" => Classed("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name}" />
              <Border Tag="{wx:Expression Flag + Count}" />
              <ProgressBar Value="{Count + 1}" />
              <TextBlock Text="{wx:Bind Missing}" />
            </StackPanel>
            """),
        "source-alias-readonly-target" => Classless("""
            <Style x:Key="ReadOnly" x:DataType="alias:Model" TargetType="alias:ReadOnlyBatchTarget">
              <Setter Property="Value" Value="{a:Bind Name}" />
            </Style>
            """, ReadOnlyTarget),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    private static Fixture Classed(string body, string model = "local:Model", string source = "")
        => new(NativeTestSchema.Prepare(body, dataType: model,
            declarations: "xmlns:a=\"urn:typed-xaml\" xmlns:alias=\"clr-namespace:NativePrepareFixture\"", extraSource: source), false);

    private static Fixture Classless(string body, string source = "")
    {
        var schema = NativeTestSchema.Prepare("<TextBlock />", extraSource: source);
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:alias=\"clr-namespace:NativePrepareFixture\""
            + " xmlns:wx=\"urn:typed-xaml\" xmlns:a=\"urn:typed-xaml\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/native-batched-validation/Resources.xaml",
            "Resources/Resources.xaml", "Page", text);
        return new(schema with { Input = input }, true);
    }

    private sealed record Fixture(NativeFixture Schema, bool Classless);

    private const string PrivateOwner = """
        namespace NativePrepareFixture {
          public partial class View {
            private enum SecretState { Idle, Active }
            private sealed class PrivateRoot : System.ComponentModel.INotifyPropertyChanged {
              public string Name => throw new System.InvalidOperationException("Never evaluate a schema getter.");
              public SecretState State => throw new System.InvalidOperationException("Never evaluate a schema getter.");
              public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
            }
          }
        }
        """;

    private const string ProbeCollisions = """
        namespace NativePrepareFixture {
          public partial class View {
            private static object __WXSG_ValidateExpression(object[] __values, Model __context)
              => throw new System.InvalidOperationException("User method must not run.");
            private static double __WXSG_ValidateExpressionResult(object[] __values, Model __context)
              => throw new System.InvalidOperationException("User method must not run.");
            private static object __WXSG_ValidateTypedPath(Model source)
              => throw new System.InvalidOperationException("User method must not run.");
          }
        }
        """;

    private const string ReadOnlyTarget = """
        namespace NativePrepareFixture {
          public class ReadOnlyBatchTarget : System.Windows.FrameworkElement {
            private static readonly System.Windows.DependencyPropertyKey ValuePropertyKey =
              System.Windows.DependencyProperty.RegisterReadOnly("Value", typeof(string),
                typeof(ReadOnlyBatchTarget), new System.Windows.PropertyMetadata(""));
            public static readonly System.Windows.DependencyProperty ValueProperty = ValuePropertyKey.DependencyProperty;
            public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
          }
        }
        """;
}
