using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSharedReaderTests
{
    private const string Owner = "global::__SharedDescriptors";

    private static (NativeFixture Fixture, CSharpCompilation Assembly) Prepare(string body, string model, string source)
    {
        var fixture = NativeTestSchema.Prepare(body, model, extraSource: source);
        var compiler = new WpfNativeBindingCompiler(true, [], [], false, Owner, null);
        var result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(Owner, result.BindingSupport);
        CSharpCompilation Compile(CSharpParseOptions parse) => fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(result.GeneratedSource, parse), CSharpSyntaxTree.ParseText(support, parse));
        var temporary = Compile(CSharpParseOptions.Default.WithPreprocessorSymbols(WpfNativeDirectBindingEmitter.TemporarySymbol));
        var final = Compile(CSharpParseOptions.Default);
        NativeFixture.AssertCompiles(temporary);
        // WPF and generators must resolve the same metadata from both compilations.
        foreach (var extension in final.Assembly.GlobalNamespace.GetNamespaceMembers().Single(ns => ns.Name == "NativePrepareFixture")
                     .GetTypeMembers().Where(type => type.BaseType?.ToDisplayString() == "System.Windows.Data.Binding"))
        {
            var shadow = temporary.GetTypeByMetadataName(extension.ToDisplayString());
            Assert.NotNull(shadow);
            Assert.Equal(extension.DeclaredAccessibility, shadow.DeclaredAccessibility);
            Assert.Equal(extension.BaseType!.ToDisplayString(), shadow.BaseType!.ToDisplayString());
            Assert.Equal(extension.GetMembers().Select(member => (member.DeclaredAccessibility, member.ToDisplayString())),
                shadow.GetMembers().Select(member => (member.DeclaredAccessibility, member.ToDisplayString())));
        }
        return (fixture with { Result = result }, final);
    }

    [Theory]
    [InlineData("", BindingMode.Default)]
    [InlineData(", Mode=OneWay", BindingMode.OneWay)]
    [InlineData(", Mode=OneTime", BindingMode.OneTime)]
    public void Shared_readers_keep_their_markup_contract_property_types_and_authored_locations(string option, BindingMode mode)
    {
        var (fixture, compilation) = Prepare("""
            <StackPanel>
                <TextBlock Text="{wx:Bind Name, Mode=OneWay}" />
                <TextBlock Text="{wx:Bind Count, Mode=OneWay}" />
            </StackPanel>
            """.Replace(", Mode=OneWay", option, StringComparison.Ordinal), "local:Item", """
            namespace NativePrepareFixture;
            internal class Item : System.ComponentModel.INotifyPropertyChanged
            {
                public string Name => "Ada";
                public int Count => 5;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            """);
        var tree = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource);
        var getters = tree.GetRoot().DescendantNodes().OfType<SimpleLambdaExpressionSyntax>().ToArray();
        Assert.Equal(2, getters.Length);
        for (int i = 0; i < getters.Length; i++)
        {
            var location = getters[i].GetLocation().GetMappedLineSpan();
            Assert.Equal(NativeTestSchema.FilePath, location.Path);
            Assert.Equal(2 + i, location.StartLinePosition.Line);
        }
        using var image = new MemoryStream();
        var emit = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        NativeDirectView.RunOnSta(() =>
        {
            var extension = assembly.GetExportedTypes().Single(t => t.IsSubclassOf(typeof(Binding)));
            var binding = (Binding)Activator.CreateInstance(extension)!;
            var property = extension.GetProperty("Id")!;
            var item = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Item", true)!)!;
            for (int i = 0; i < 2; i++)
            {
                property.SetValue(binding, i);
                Assert.Equal(mode, binding.Mode);
                Assert.Equal("(0)", binding.Path.Path);
                var reader = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(binding.Path.PathParameters));
                Assert.Equal(i == 0 ? typeof(string) : typeof(int), reader.PropertyType);
                Assert.Equal(i == 0 ? "Ada" : (object)5, reader.GetValue(item));
                Assert.True(reader.IsReadOnly);
            }
            var error = Assert.Throws<TargetInvocationException>(() => property.SetValue(binding, 2));
            Assert.IsType<ArgumentOutOfRangeException>(error.InnerException);
            Assert.Equal(1, property.GetValue(binding));
        });
    }

    [Theory]
    [InlineData("private")]
    [InlineData("protected")]
    public void View_only_types_remain_accessible_in_both_markup_passes(string access)
    {
        var (_, compilation) = Prepare("""<TextBlock Text="{wx:Bind Name, Mode=OneWay}" />""", "local:View+Item", $$"""
            namespace NativePrepareFixture;
            public partial class View
            {
                {{access}} class Item : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Name => "Ada";
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }
            }
            """);
        NativeFixture.AssertCompiles(compilation);
    }

    [Fact]
    public void Obsolete_views_keep_their_lexical_context_for_obsolete_getters()
    {
        var (_, compilation) = Prepare("""<TextBlock Text="{wx:Bind Caption, Mode=OneWay}" />""", "local:Item", """
            namespace NativePrepareFixture;
            [System.Obsolete("View superseded")]
            public partial class View { }
            public sealed class Item : Model
            {
                [System.Obsolete("Legacy member", true)]
                public string Caption => "Ada";
            }
            """);
        NativeFixture.AssertCompiles(compilation);
    }
}
