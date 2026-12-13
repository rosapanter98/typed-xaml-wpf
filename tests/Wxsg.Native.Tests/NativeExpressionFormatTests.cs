using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeExpressionFormatTests
{
    private const string ModelSource = """
        namespace NativePrepareFixture {
          public class FormatModel : System.ComponentModel.INotifyPropertyChanged {
            public int Count { get; set; } = 12;
            public int? Maybe { get; set; }
            public bool Flag { get; set; } = true;
            public object? Child { get; set; }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nonempty_format_keeps_real_factory_results_numeric_or_null_for_wpf(bool classless)
    {
        var fixture = Prepare(classless, """
            <StackPanel>
              <TextBlock Text="{e:Expression Code='Count + 1', StringFormat='{}{0:D4}', FallbackValue=missing}" />
              <TextBlock Text="{wx:Expression Maybe, StringFormat='{}{0:D4}'}" />
            </StackPanel>
            """);
        var (assembly, bindings) = Factories(fixture, 2);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FormatModel", true)!)!;
        Assert.Equal("{0:D4}", bindings[0].StringFormat);
        Assert.Equal("missing", bindings[0].FallbackValue);
        var number = Evaluate(bindings[0], model);
        Assert.Equal(13, Assert.IsType<int>(number));
        Assert.Equal("0013", string.Format(CultureInfo.InvariantCulture, bindings[0].StringFormat, number));
        Assert.Null(Evaluate(bindings[1], model));
        model.GetType().GetProperty("Maybe")!.SetValue(model, 7);
        Assert.Equal(7, Assert.IsType<int>(Evaluate(bindings[1], model)));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(bindings[0], null));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(bindings[0], new { Count = 12 }));
        Assert.Equal(13, Assert.IsType<int>(Evaluate(bindings[0], model)));
        Assert.Null(Application.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Absent_empty_and_null_formats_keep_the_existing_string_conversion(bool classless)
    {
        string[] options = ["", ", StringFormat=''", ", StringFormat={x:Null}"];
        var body = "<StackPanel>" + string.Join("\n", options.Select(option =>
            "<TextBlock Text=\"{wx:Expression Count" + option + "}\" />\n" +
            "<TextBlock Text=\"{wx:Expression Maybe" + option + "}\" />")) + "</StackPanel>";
        var (assembly, bindings) = Factories(Prepare(classless, body), 6);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FormatModel", true)!)!;
        for (var index = 0; index < bindings.Length; index += 2)
        {
            var expectedFormat = index == 2 ? string.Empty : null;
            Assert.Equal(expectedFormat, bindings[index].StringFormat);
            Assert.Equal(expectedFormat, bindings[index + 1].StringFormat);
            Assert.Equal("12", Assert.IsType<string>(Evaluate(bindings[index], model)));
            Assert.Equal(string.Empty, Assert.IsType<string>(Evaluate(bindings[index + 1], model)));
        }
    }

    [Fact]
    public void Literal_formats_reuse_quoted_escape_and_alias_meanings()
    {
        var fixture = Prepare(false, """
            <StackPanel>
              <TextBlock Text="{wx:Expression Count, StringFormat={}{0:D4}}" />
              <TextBlock Text="{e:Expression Count, StringFormat='Value: {0}, ready'}" />
              <TextBlock Text="{wx:Expression Count, StringFormat='{x:Null}'}" />
              <TextBlock Text="{wx:Expression Count, StringFormat=\'{0}\'}" />
            </StackPanel>
            """);
        var (assembly, bindings) = Factories(fixture, 4);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FormatModel", true)!)!;
        Assert.Equal("{0:D4}", bindings[0].StringFormat);
        Assert.Equal("Value: {0}, ready", bindings[1].StringFormat);
        Assert.Equal("{x:Null}", bindings[2].StringFormat);
        Assert.Equal("'12'", string.Format(CultureInfo.InvariantCulture, bindings[3].StringFormat, 12));
        Assert.All(bindings, binding => Assert.Equal(12, Assert.IsType<int>(Evaluate(binding, model))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Format_interpolates_properties_and_preserves_literal_text(bool classless)
    {
        var fixture = Prepare(classless, """
            <StackPanel>
              <TextBlock Text="{e:Format ' {{Count}} = {Count:D3}, ready = {Flag} '}" />
              <TextBlock Text="{wx:Format Pattern='&quot;{Count}&quot; items', FallbackValue=Unavailable}" />
            </StackPanel>
            """);
        var (assembly, bindings) = Factories(fixture, 2);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FormatModel", true)!)!;
        Assert.Equal(" {Count} = 012, ready = True ", Evaluate(bindings[0], model));
        Assert.Equal("\"12\" items", Evaluate(bindings[1], model));
        Assert.Equal("Unavailable", bindings[1].FallbackValue);
        model.GetType().GetProperty("Count")!.SetValue(model, 5);
        Assert.Equal(" {Count} = 005, ready = True ", Evaluate(bindings[0], model));
        Assert.Equal("\"5\" items", Evaluate(bindings[1], model));
    }

    [Fact]
    public void Format_references_distinguish_property_paths_from_same_named_literal_text()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Format 'Name: {Name} / {Child.Name} (Count: {Count:D2})'}" />
            """);
        fixture.AssertSuccess(1);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(["Model.Name", "Model.Child", "ChildModel.Name", "Model.Count"],
            references.Select(r => r.Property.ContainingType.Name + "." + r.Property.Name));
        var text = fixture.Input.Text;
        foreach (var reference in references.Reverse())
            text = text.Remove(reference.Span.Start, reference.Span.Length).Insert(reference.Span.Start, "X");
        Assert.Contains("'Name: {X} / {X.X} (Count: {X:D2})'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Visible_accepts_the_same_literal_option_without_changing_the_enum_result()
    {
        var fixture = Prepare(false, "<Border Visibility=\"{e:Visible Flag, StringFormat='State: {0}'}\" />");
        var (assembly, bindings) = Factories(fixture, 1);
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.FormatModel", true)!)!;
        Assert.Equal("State: {0}", bindings[0].StringFormat);
        Assert.Equal(Visibility.Visible, Assert.IsType<Visibility>(bindings[0].Converter.Convert(
            new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture)));
        model.GetType().GetProperty("Flag")!.SetValue(model, false);
        Assert.Equal(Visibility.Collapsed, Assert.IsType<Visibility>(bindings[0].Converter.Convert(
            new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData(false, "{wx:Format '{Missing}'}")]
    [InlineData(true, "{wx:Format 'Items: {Count'}")]
    [InlineData(false, "{wx:Format '{Count}', Pattern='{Flag}'}")]
    [InlineData(false, "{wx:Format '{Count}', StringFormat='{}{0}'}")]
    [InlineData(false, "{wx:Format {Binding Count}}")]
    [InlineData(false, "{wx:Format 'No placeholders'}")]
    [InlineData(false, "{wx:Expression Count, StringFormat='N0', StringFormat='N1'}")]
    [InlineData(true, "{wx:Expression Count, stringFormat='N0'}")]
    [InlineData(false, "{wx:Expression Count, StringFormat={Binding Name}}")]
    [InlineData(true, "{wx:Expression Count, StringFormat='{}{0:D4}}")]
    [InlineData(false, "{wx:Expression Count, Format='N0'}")]
    [InlineData(true, "{wx:Expression Missing, StringFormat='{}{0:D4}'}")]
    [InlineData(false, "{wx:Expression 'Flag + 1', StringFormat='{}{0:D4}'}")]
    public void Invalid_owned_options_or_expressions_fail_at_the_original_text_attribute(bool classless, string value)
    {
        AssertOwnedFailure(Prepare(classless, "<TextBlock Text=\"" + value + "\" />"));
    }

    [Fact]
    public void Formatting_does_not_reopen_an_explicitly_changed_data_context()
    {
        AssertOwnedFailure(Prepare(true, """
            <TextBlock DataContext="{Binding Child}"
                       Text="{wx:Expression Count, StringFormat='{}{0:D4}'}" />
            """));
    }

    private static NativeFixture Prepare(bool classless, string body)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:FormatModel",
            declarations: "xmlns:e=\"urn:typed-xaml\"", extraSource: ModelSource);
        if (!classless) return fixture;
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\" xmlns:e=\"urn:typed-xaml\">\n"
            + "<DataTemplate x:Key=\"T\" x:DataType=\"local:FormatModel\">\n" + body + "\n</DataTemplate></ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/expression-format/Rows.xaml", "Resources/Rows.xaml", "Page", text);
        return new(fixture.Compilation, input, fixture.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken));
    }

    private static (Assembly Assembly, MultiBinding[] Bindings) Factories(NativeFixture fixture, int count)
    {
        fixture.AssertSuccess(count);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var bindings = Enumerable.Range(0, count)
            .Select(index => Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { index }))).ToArray();
        return (assembly, bindings);
    }

    private static object? Evaluate(MultiBinding binding, object? model)
        => binding.Converter.Convert(new[] { model! }, typeof(string), null!, CultureInfo.InvariantCulture);

    private static void AssertOwnedFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0201");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal("TX0201", error.Id);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        var lines = fixture.Input.Text.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("Text=", StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Line);
        Assert.Equal(lines[line].IndexOf("Text=", StringComparison.Ordinal) + 1, error.Column);
    }
}
