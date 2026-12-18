using System;
using System.ComponentModel;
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

public sealed class NativeOneTimeBindingTests
{
    internal const string Models = """
        namespace NativePrepareFixture {
          public class PlainRoot {
            public virtual PlainChild Child => throw new System.InvalidOperationException("Runtime-only getter.");
            public PlainPoint Point => default;
          }
          public class PlainChild {
            public virtual string? Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class RuntimeRoot : PlainRoot {
            public override PlainChild Child => new RuntimeChild();
          }
          public class RuntimeChild : PlainChild {
            public override string? Name => "leaf";
          }
          public struct PlainPoint { public string Name => throw new System.InvalidOperationException("Runtime-only getter."); }
          public class ObservableRoot : System.ComponentModel.INotifyPropertyChanged {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class ProviderRoot : System.Windows.Data.ObjectDataProvider {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class CollectionRoot : System.Collections.Generic.List<string> {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class DependencyRoot : System.Windows.DependencyObject {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
          public class DynamicRoot : System.Dynamic.DynamicObject {
            public string Name => throw new System.InvalidOperationException("Runtime-only getter.");
          }
        }
        """;

    [Theory]
    [InlineData(false, "OneTime")]
    [InlineData(true, "'OneTime'")]
    public void OneTime_poco_factories_keep_typed_readonly_paths_and_native_options(bool classless, string mode)
    {
        var fixture = Prepare(classless, "<TextBlock Text=\"{e:Bind Child.Name, Mode=" + mode
            + ", FallbackValue=unavailable, TargetNullValue='null leaf', StringFormat='{}{0}'}\" />");
        var (assembly, binding) = Factory(fixture);
        Assert.Equal(BindingMode.OneTime, binding.Mode);
        Assert.Equal("unavailable", binding.FallbackValue);
        Assert.Equal("null leaf", binding.TargetNullValue);
        Assert.Equal("{0}", binding.StringFormat);
        Assert.Equal("(0).(1)", binding.Path.Path);
        var steps = binding.Path.PathParameters.Cast<PropertyDescriptor>().ToArray();
        Assert.Equal(2, steps.Length);
        var rootType = assembly.GetType("NativePrepareFixture.PlainRoot", true)!;
        var childType = assembly.GetType("NativePrepareFixture.PlainChild", true)!;
        Assert.Equal(rootType, steps[0].ComponentType);
        Assert.Equal(childType, steps[0].PropertyType);
        Assert.Equal(childType, steps[1].ComponentType);
        Assert.Equal(typeof(string), steps[1].PropertyType);
        Assert.Equal(new[] { "Child", "Name" }, steps.Select(step => step.Name));
        Assert.All(steps, step => { Assert.True(step.IsReadOnly); Assert.False(step.SupportsChangeEvents); });
        // Preparation and factory creation succeeded despite both declared getters throwing.
        var plain = Activator.CreateInstance(rootType)!;
        Assert.Throws<InvalidOperationException>(() => steps[0].GetValue(plain));
        var runtime = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RuntimeRoot", true)!)!;
        var child = steps[0].GetValue(runtime);
        Assert.Equal("leaf", steps[1].GetValue(child!));
        Assert.Same(DependencyProperty.UnsetValue, steps[0].GetValue(null!));
        Assert.Same(DependencyProperty.UnsetValue, steps[0].GetValue(new object()));
        Assert.Throws<NotSupportedException>(() => steps[0].SetValue(runtime, child));
        Assert.Null(Application.Current);
    }

    [Theory]
    [InlineData("")]
    [InlineData(", Mode=OneWay")]
    public void Poco_paths_still_require_explicit_OneTime(string option)
    {
        AssertOwnedFailure(Prepare(false, "<TextBlock Text=\"{wx:Bind Child.Name" + option + "}\" />"), "Text");
    }

    [Theory]
    [InlineData("Mode=onetime")]
    [InlineData("Mode=OneTime, Mode=OneTime")]
    [InlineData("mode=OneTime")]
    public void Invalid_or_repeated_modes_are_rejected_on_an_otherwise_valid_observable_path(string option)
    {
        AssertOwnedFailure(Prepare(false, "<TextBlock Text=\"{wx:Bind Name, " + option + "}\" />",
            model: "ObservableRoot"), "Text");
    }

    [Theory]
    [InlineData("<TextBlock Text=\"{wx:Bind Child.Missing, Mode=OneTime}\" />", "Text")]
    [InlineData("<TextBlock Text=\"{wx:Bind Point.Name, Mode=OneTime}\" />", "Text")]
    [InlineData("<TextBlock DataContext=\"{Binding Child}\" Text=\"{wx:Bind Name, Mode=OneTime}\" />", "Text")]
    [InlineData("<UserControl.Resources><Style x:Key=\"S\" TargetType=\"TextBlock\"><Setter Property=\"Text\" Value=\"{wx:Bind Child.Name, Mode=OneTime}\" /></Style></UserControl.Resources>", "Value")]
    public void OneTime_does_not_relax_member_receiver_context_or_deferred_scope_fences(string body, string attribute)
    {
        AssertOwnedFailure(Prepare(false, body), attribute);
    }

    [Theory]
    [InlineData("ProviderRoot")]
    [InlineData("CollectionRoot")]
    [InlineData("DependencyRoot")]
    public void OneTime_does_not_accept_runtime_shaped_reference_sources(string model)
    {
        AssertOwnedFailure(Prepare(false, "<TextBlock Text=\"{wx:Bind Name, Mode=OneTime}\" />", model), "Text");
    }

    private static NativeFixture Prepare(bool classless, string body, string model = "PlainRoot")
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:" + model,
            declarations: "xmlns:e=\"urn:typed-xaml\"", extraSource: Models);
        if (!classless) return fixture;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\" xmlns:e=\"urn:typed-xaml\">\n"
            + "<DataTemplate x:Key=\"T\" x:DataType=\"local:" + model + "\">\n" + body + "\n</DataTemplate></ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/one-time/Rows.xaml", "Resources/Rows.xaml", "Page", text);
        return new(fixture.Compilation, input, fixture.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken));
    }

    private static (Assembly Assembly, Binding Binding) Factory(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Assert.IsType<Binding>(method.Invoke(null, new object[] { 0 })));
    }

    private static void AssertOwnedFailure(NativeFixture fixture, string attribute)
    {
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal("TX0215", error.Id);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        var lines = fixture.Input.Text.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains(attribute + "=", StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Line);
        Assert.Equal(lines[line].IndexOf(attribute + "=", StringComparison.Ordinal) + 1, error.Column);
    }
}
