using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExpressionConversionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Implicit_numeric_conversion_occurs_before_boxing_the_expression_result(bool classless)
    {
        const string modelSource = """
            namespace NativePrepareFixture {
              public class NumberModel : System.ComponentModel.INotifyPropertyChanged {
                public int Count => 2;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
            }
            """;
        var fixture = Prepare(classless, "NumberModel", "<ProgressBar Value=\"{Count + 1}\" />", modelSource);
        var value = Evaluate(fixture, "NumberModel", typeof(double));
        Assert.Equal(3d, Assert.IsType<double>(value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Implicit_user_conversion_is_not_replaced_by_a_different_explicit_conversion(bool classless)
    {
        const string modelSource = """
            namespace NativePrepareFixture {
              public readonly struct NumberValue {
                public static implicit operator int(NumberValue value) => 1;
                public static explicit operator double(NumberValue value) => 99d;
              }
              public class ConversionModel : System.ComponentModel.INotifyPropertyChanged {
                public NumberValue Number => default;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
            }
            """;
        var fixture = Prepare(classless, "ConversionModel", "<ProgressBar Value=\"{wx:Expression Number}\" />", modelSource);
        var value = Evaluate(fixture, "ConversionModel", typeof(double));
        Assert.Equal(1d, Assert.IsType<double>(value));
    }

    [Theory]
    [InlineData(false, "Count + 1", 3d)]
    [InlineData(true, "Count + 1", 3d)]
    [InlineData(false, "MissingCount + 1", null)]
    [InlineData(true, "MissingCount + 1", null)]
    public void Lifted_numeric_conversion_preserves_the_value_or_null_before_boxing(bool classless, string expression, double? expected)
    {
        const string modelSource = """
            namespace NativePrepareFixture {
              public class NullableNumberModel : System.ComponentModel.INotifyPropertyChanged {
                public int? Count => 2;
                public int? MissingCount => null;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
              public class NullableTarget : System.Windows.FrameworkElement {
                public static readonly System.Windows.DependencyProperty ValueProperty =
                  System.Windows.DependencyProperty.Register("Value", typeof(double?), typeof(NullableTarget));
                public double? Value {
                  get => (double?)GetValue(ValueProperty);
                  set => SetValue(ValueProperty, value);
                }
              }
            }
            """;
        var fixture = Prepare(classless, "NullableNumberModel", "<local:NullableTarget Value=\"{" + expression + "}\" />", modelSource);
        var value = Evaluate(fixture, "NullableNumberModel", typeof(double?));
        if (expected.HasValue)
            Assert.Equal(expected.Value, Assert.IsType<double>(value));
        else
            Assert.Null(value);
    }

    private static NativeFixture Prepare(bool classless, string modelName, string body, string modelSource)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:" + modelName, extraSource: modelSource);
        if (!classless) return fixture;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\">"
            + "<DataTemplate x:Key=\"T\" x:DataType=\"local:" + modelName + "\">" + body + "</DataTemplate></ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/numeric/Rows.xaml", "Resources/Rows.xaml", "Page", text);
        return new NativeFixture(fixture.Compilation, input, fixture.Options,
            new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation, fixture.Options,
                TestContext.Current.CancellationToken));
    }

    private static object? Evaluate(NativeFixture fixture, string modelName, Type targetType)
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(", ", emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = (System.Windows.Data.MultiBinding)method.Invoke(null, new object[] { 0 })!;
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture." + modelName, true)!)!;
        var value = binding.Converter.Convert(new object[] { model }, targetType, null!, CultureInfo.InvariantCulture);
        Assert.Null(System.Windows.Application.Current);
        return value;
    }
}
