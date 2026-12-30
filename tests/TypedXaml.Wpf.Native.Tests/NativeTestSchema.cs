using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

internal sealed record NativeFixture(CSharpCompilation Compilation, XamlFileInput Input,
    GeneratorOptions Options, WpfNativeBindingCompilation Result)
{
    internal XamlDocumentModel ParseOriginal()
    {
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(Compilation, Options);
        var parsed = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateDocumentEnrichers()).Parse(Input);
        Assert.NotNull(parsed.Document);
        Assert.True(parsed.Document.IsValid, string.Join(Environment.NewLine, parsed.Diagnostics));
        return parsed.Document;
    }

    internal void AssertSuccess(int bindings)
    {
        Assert.True(Result.Success, string.Join(Environment.NewLine, Result.Diagnostics));
        Assert.DoesNotContain(Result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(bindings, Result.BindingCount);
        Assert.NotEmpty(Result.PreparedXaml);
        if (bindings == 0) Assert.Empty(Result.GeneratedSource);
        else
        {
            Assert.NotEmpty(Result.GeneratedSource);
            Assert.DoesNotContain("InitializeComponent", Result.GeneratedSource, StringComparison.Ordinal);
            Assert.DoesNotContain("new global::System.Windows.Controls",
                Result.GeneratedSource.Replace("new global::System.Windows.Controls.BooleanToVisibilityConverter()", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            AssertCompiles(Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Result.GeneratedSource,
                (CSharpParseOptions)Compilation.SyntaxTrees.First().Options)));
        }
    }

    internal void AssertFailure(string id)
    {
        Assert.False(Result.Success);
        Assert.Empty(Result.PreparedXaml);
        Assert.Empty(Result.GeneratedSource);
        Assert.Contains(Result.Diagnostics, diagnostic => diagnostic.Id == id && diagnostic.IsError);
    }

    internal static void AssertCompiles(Compilation compilation)
    {
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }
}

internal static class NativeTestSchema
{
    internal const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    internal const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    internal const string FilePath = "Views/Prepared.xaml";
    private static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    internal static NativeFixture Prepare(string body, string? dataType = "local:Model", string declarations = "",
        bool omittedHeaders = false, string extraSource = "", MetadataReference? reference = null, bool implicitProperties = false,
        bool implicitExtensions = false, bool directBindings = false, bool directBindingsReport = false,
        bool directTwoWay = true, string[]? defines = null)
    {
        var parse = defines is null ? null : CSharpParseOptions.Default.WithPreprocessorSymbols(defines);
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(Source, parse) };
        if (extraSource.Length != 0) trees.Add(CSharpSyntaxTree.ParseText(extraSource, parse));
        var references = reference is null ? References : References.Add(reference);
        var compilation = CSharpCompilation.Create("NativeSchema_" + Guid.NewGuid().ToString("N"), trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithNullableContextOptions(NullableContextOptions.Enable));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), item => item.Severity == DiagnosticSeverity.Error);
        var headers = omittedHeaders ? "" : "xmlns=\"" + Presentation + "\" xmlns:x=\"" + Xaml + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\" ";
        var text = "<UserControl " + headers + declarations + " x:Class=\"NativePrepareFixture.View\"" +
            (dataType is null ? "" : " x:DataType=\"" + dataType + "\"") + ">\n" + body + "\n</UserControl>";
        var input = new XamlFileInput(FilePath, FilePath, "Page", text);
        var options = GeneratorOptions.From(new GlobalOptions(), compilation.AssemblyName);
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: implicitProperties,
            implicitExtensions: implicitExtensions) { DirectBindings = directBindings, DirectTwoWayBindings = directTwoWay, DirectBindingsReport = directBindingsReport };
        var result = compiler.Prepare(input, compilation, options, TestContext.Current.CancellationToken);
        return new(compilation, input, options, result);
    }

    internal static MetadataReference ControlReference(string assemblyName, string? source = null)
    {
        var compilation = CSharpCompilation.Create(assemblyName,
            [CSharpSyntaxTree.ParseText(source ?? ControlSource(helper: false))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    internal static string ControlSource(bool helper)
    {
        var initializer = helper ? "CreateProperty()" : "System.Windows.DependencyProperty.Register(\"Value\", typeof(bool), typeof(OwnedControl))";
        return "namespace NativeFallbackControls { public class OwnedControl : System.Windows.FrameworkElement { public static readonly System.Windows.DependencyProperty ValueProperty = " + initializer +
            "; private static System.Windows.DependencyProperty CreateProperty() => System.Windows.DependencyProperty.Register(\"Value\", typeof(bool), typeof(OwnedControl));" +
            " public bool Value { get => (bool)GetValue(ValueProperty); set => SetValue(ValueProperty, value); } } }";
    }

    private sealed class GlobalOptions : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = key switch
            {
                "build_property.XamlSourceGenEnabled" => "true",
                "build_property.XamlSourceGenBackend" => "Native",
                _ => string.Empty
            };
            return value.Length != 0;
        }
    }

    private const string Source = """
        [assembly: System.Windows.Markup.XmlnsPrefix("clr-namespace:NativePrepareFixture", "local")]
        [assembly: System.Windows.Markup.XmlnsPrefix("urn:typed-xaml", "wx")]
        [assembly: System.Windows.Markup.XmlnsDefinition("urn:native-tests:controls", "NativePrepareFixture.Mapped")]
        [assembly: System.Windows.Markup.XmlnsPrefix("urn:native-tests:controls", "ui")]
        namespace NativePrepareFixture
        {
            public partial class View : System.Windows.Controls.UserControl { }
            public class Model : System.ComponentModel.INotifyPropertyChanged
            {
                public bool Flag => throw new System.InvalidOperationException("Schema getters must not run.");
                public int Count => throw new System.InvalidOperationException("Schema getters must not run.");
                public string Name => throw new System.InvalidOperationException("Schema getters must not run.");
                public ChildModel Child => throw new System.InvalidOperationException("Schema getters must not run.");
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            public class ChildModel : System.ComponentModel.INotifyPropertyChanged
            {
                public string Name => throw new System.InvalidOperationException("Schema getters must not run.");
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            public class ParentModel : System.ComponentModel.INotifyPropertyChanged
            {
                public ChildModel Child => throw new System.InvalidOperationException("Schema getters must not run.");
                public string ParentOnly => throw new System.InvalidOperationException("Schema getters must not run.");
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            public class RowModel { public string Name => throw new System.InvalidOperationException("Schema getters must not run."); }
            public enum Choice { Normal, Active }
            public class EnumBase : System.Windows.FrameworkElement
            {
                public static readonly System.Windows.DependencyProperty ValueProperty = System.Windows.DependencyProperty.Register("Value", typeof(Choice), typeof(EnumBase));
                public Choice Value { get => (Choice)GetValue(ValueProperty); set => throw new System.InvalidOperationException("Schema setters must not run."); }
            }
            public class EnumDerived : EnumBase
            {
                public new static readonly System.Windows.DependencyProperty ValueProperty = System.Windows.DependencyProperty.Register("Value", typeof(string), typeof(EnumDerived));
                public new string Value { get => (string)GetValue(ValueProperty); set => throw new System.InvalidOperationException("Schema setters must not run."); }
            }
            public class ShadowPanel : System.Windows.Controls.StackPanel { public new string DataContext { get; set; } = "shadow"; }
        }
        namespace NativePrepareFixture.Mapped { public class SourceLabel : System.Windows.Controls.TextBlock { } }
        """;
}
