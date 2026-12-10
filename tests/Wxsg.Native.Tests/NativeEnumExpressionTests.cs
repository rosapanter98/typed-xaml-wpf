using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeEnumExpressionTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public enum PanelMode { Browse, Focus }
          [System.Flags] public enum PanelFlags { None = 0, View = 1, Edit = 2 }
          public class EnumSourceModel : System.ComponentModel.INotifyPropertyChanged {
            public PanelMode Mode => PanelMode.Focus;
            public PanelMode? MaybeMode { get; set; } = PanelMode.Focus;
            public PanelFlags Flags { get; set; } = PanelFlags.View | PanelFlags.Edit;
            public int Number => 2;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class ModeHolder : System.ComponentModel.INotifyPropertyChanged {
            public PanelMode Focus => PanelMode.Browse;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public class PropertyShadowModel : System.ComponentModel.INotifyPropertyChanged {
            public global::NativePrepareFixture.PanelMode Mode => global::NativePrepareFixture.PanelMode.Focus;
            public ModeHolder PanelMode { get; } = new ModeHolder();
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
          public static class UnrelatedStatics {
            public const int Threshold = 2;
            public static PanelMode Current => throw new System.InvalidOperationException("Must not execute a static getter.");
            public static PanelMode GetMode() => throw new System.InvalidOperationException("Must not execute a static call.");
          }
        }
        namespace OtherEnums {
          public enum PanelMode { Browse, Focus }
          public class OtherEnumModel : System.ComponentModel.INotifyPropertyChanged {
            public PanelMode Mode => PanelMode.Focus;
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;

    [Fact]
    public void A_source_enum_constant_can_compare_the_declared_model_property()
    {
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{Mode == PanelMode.Focus}\" />"));
        var binding = Assert.Single(bindings); var model = Model(assembly);
        Assert.True(Assert.IsType<bool>(Evaluate(binding, model)));
        Assert.Equal("Mode", Assert.Single(Observed(binding)).Name);
        Assert.Equal(model.GetType(), Assert.Single(Observed(binding)).ComponentType);
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, null));
        Assert.Same(DependencyProperty.UnsetValue, Evaluate(binding, new object()));
        Assert.Null(Application.Current);
    }

    [Theory]
    [InlineData("NativePrepareFixture.PanelMode.Focus")]
    [InlineData("global::NativePrepareFixture.PanelMode.Focus")]
    public void Qualified_and_global_enum_fields_resolve_in_the_factory_scope(string constant)
    {
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{Mode == " + constant + "}\" />"));
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
    }

    [Theory]
    [InlineData("Mode == Focus")]
    [InlineData("Focus == (Mode)")]
    [InlineData("Mode != Browse")]
    public void Bare_constants_take_the_type_of_the_compared_model_property(string expression)
    {
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{= " + expression + "}\" />"));
        var binding = Assert.Single(bindings);
        Assert.True(Assert.IsType<bool>(Evaluate(binding, Model(assembly))));
        Assert.Equal("Mode", Assert.Single(Observed(binding)).Name);
    }

    [Fact]
    public void Bare_constants_follow_nullable_enum_values_in_visibility()
    {
        var fixture = Prepare("<Border Visibility=\"{wx:Visible 'MaybeMode == Focus'}\" />");
        var (assembly, bindings) = Factories(fixture);
        var model = Model(assembly);
        var binding = Assert.Single(bindings);

        Assert.Equal(Visibility.Visible, Assert.IsType<Visibility>(Evaluate(binding, model)));
        model.GetType().GetProperty("MaybeMode")!.SetValue(model, null);
        Assert.Equal(Visibility.Collapsed, Assert.IsType<Visibility>(Evaluate(binding, model)));
        Assert.Equal("MaybeMode", Assert.Single(Observed(binding)).Name);
    }

    [Fact]
    public void A_readable_model_property_wins_over_a_bare_constant()
    {
        var fixture = Prepare("<Border Tag=\"{= Mode == Focus}\" />", "ShadowModel",
            extra: ShadowClass("public PanelMode Focus => PanelMode.Browse;"));
        var (assembly, bindings) = Factories(fixture);
        var binding = Assert.Single(bindings);

        Assert.False(Assert.IsType<bool>(Evaluate(binding, Model(assembly, "NativePrepareFixture.ShadowModel"))));
        Assert.Equal(new[] { "Focus", "Mode" }, Observed(binding).Select(property => property.Name).OrderBy(name => name));
    }

    [Theory]
    [InlineData("Mode == Focsu", "")]
    [InlineData("Number == Focus", "")]
    [InlineData("Focus == Browse", "")]
    [InlineData("Mode == Focus", "public readonly PanelMode Focus = PanelMode.Browse;")]
    public void Bare_constants_do_not_hide_an_invalid_operand(string expression, string member)
    {
        AssertFailure(Prepare("<Border Tag=\"{= " + expression + "}\" />", "ShadowModel",
            extra: ShadowClass("public int Number => 2; " + member)));
    }

    [Fact]
    public void Temporarily_ambiguous_enum_members_keep_an_authored_diagnostic()
    {
        const string extra = """
            namespace NativePrepareFixture {
              public enum AmbiguousMode { Focus = 1 }
              public class AmbiguousModel {
                public AmbiguousMode Mode { get; set; }
              }
            }
            """;
        var fixture = Prepare("<Border Tag=\"{= Mode == Focus}\" />", "AmbiguousModel", extra: extra);
        fixture.AssertSuccess(1);
        var modelTree = fixture.Compilation.SyntaxTrees.Last();
        var editedTree = modelTree.WithChangedText(SourceText.From(extra.Replace("Focus = 1", "Focus = 1, Focus = 2")));
        var editedCompilation = fixture.Compilation.ReplaceSyntaxTree(modelTree, editedTree);
        var result = new WpfNativeBindingCompiler().Prepare(fixture.Input, editedCompilation, fixture.Options,
            TestContext.Current.CancellationToken);
        AssertFailure(fixture with { Compilation = editedCompilation, Result = result });
    }

    [Fact]
    public void Existing_bitwise_and_nullable_grammar_keeps_enum_identity_and_real_values()
    {
        var (assembly, bindings) = Factories(Prepare("""
            <StackPanel>
              <Border Tag="{(Flags &amp; PanelFlags.View) == PanelFlags.View}" />
              <Border Tag="{MaybeMode == PanelMode.Focus}" />
            </StackPanel>
            """), 2);
        var model = Model(assembly);
        Assert.All(bindings, binding => Assert.True(Assert.IsType<bool>(Evaluate(binding, model))));
        model.GetType().GetProperty("MaybeMode")!.SetValue(model, null);
        model.GetType().GetProperty("Flags")!.SetValue(model, Enum.Parse(assembly.GetType("NativePrepareFixture.PanelFlags", true)!, "None"));
        Assert.All(bindings, binding => Assert.False(Assert.IsType<bool>(Evaluate(binding, model))));
    }

    [Theory]
    [InlineData(false, "PanelMode.Focus")]
    [InlineData(true, "global::NativePrepareFixture.PanelMode.Focus")]
    public void Own_typed_style_trigger_expressions_use_their_actual_classed_or_generated_factory_scope(bool classless, string constant)
    {
        var body = "<Style x:Key=\"S\" TargetType=\"Border\" x:DataType=\"local:EnumSourceModel\"><Style.Triggers>"
            + "<DataTrigger Binding=\"{Mode == " + constant + "}\" Value=\"True\"><Setter Property=\"Visibility\" Value=\"Collapsed\" /></DataTrigger>"
            + "</Style.Triggers></Style>";
        var schema = Prepare("<UserControl.Resources>" + body + "</UserControl.Resources>");
        NativeFixture fixture = schema;
        if (classless)
        {
            var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
                + "\" xmlns:wx=\"urn:typed-xaml\" xmlns:local=\"clr-namespace:NativePrepareFixture\">" + body + "</ResourceDictionary>";
            var input = new XamlFileInput("E:/TestSpace/wxsg/enum-expression/Styles.xaml", "Resources/Styles.xaml", "Page", text);
            fixture = new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
                input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
        }
        var (assembly, bindings) = Factories(fixture);
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly))));
    }

    [Fact]
    public void An_invalid_enum_member_reports_the_original_attribute_without_outputs()
        => AssertFailure(Prepare("<Border Tag=\"{Mode == PanelMode.Missing}\" />"));

    [Theory]
    [InlineData("Mode == UnrelatedStatics.Current")]
    [InlineData("Number == UnrelatedStatics.Threshold")]
    [InlineData("Mode == UnrelatedStatics.GetMode()")]
    public void Enum_admission_does_not_enable_static_properties_nonenum_constants_or_calls(string expression)
        => AssertFailure(Prepare("<Border Tag=\"{" + expression + "}\" />"));

    [Fact]
    public void A_model_property_shadows_the_enum_head_while_global_qualification_bypasses_it()
    {
        var (assembly, bindings) = Factories(Prepare("""
            <StackPanel>
              <Border Tag="{Mode == PanelMode.Focus}" />
              <Border Tag="{Mode == @PanelMode.Focus}" />
              <Border Tag="{Mode == global::NativePrepareFixture.PanelMode.Focus}" />
            </StackPanel>
            """, "PropertyShadowModel"), 3);
        var model = Model(assembly, "NativePrepareFixture.PropertyShadowModel");
        Assert.False(Assert.IsType<bool>(Evaluate(bindings[0], model)));
        Assert.False(Assert.IsType<bool>(Evaluate(bindings[1], model)));
        Assert.True(Assert.IsType<bool>(Evaluate(bindings[2], model)));
        Assert.Contains(Observed(bindings[0]), property => property.Name == "PanelMode");
        Assert.Contains(Observed(bindings[0]), property => property.Name == "Focus");
    }

    [Fact]
    public void Field_event_method_nested_type_and_static_property_heads_do_not_become_enum_shortcuts()
    {
        var members = new[]
        {
            "public readonly ModeHolder PanelMode = new ModeHolder();",
            "public event System.EventHandler? PanelMode;",
            "public object PanelMode() => throw new System.InvalidOperationException();",
            "public class PanelMode { public const int Focus = 1; }",
            "public static ModeHolder PanelMode => throw new System.InvalidOperationException();"
        };
        foreach (var member in members)
            AssertFailure(Prepare("<Border Tag=\"{Mode == PanelMode.Focus}\" />", "ShadowModel", extra: ShadowClass(member)));
    }

    [Theory]
    [InlineData("public readonly object Visibility = new object();")]
    [InlineData("public event System.EventHandler? Visibility;")]
    [InlineData("public static object Visibility => throw new System.InvalidOperationException();")]
    public void A_target_enum_head_is_not_a_shortcut_past_model_members(string member)
    {
        var extra = "namespace NativePrepareFixture { public class VisibilityShadowModel : System.ComponentModel.INotifyPropertyChanged { public bool Flag => true; "
            + member + " public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} } } }";
        AssertFailure(Prepare("<Border Visibility=\"{Flag ? Visibility.Visible : Visibility.Collapsed}\" />", "VisibilityShadowModel", extra: extra), "Visibility");
        var (assembly, bindings) = Factories(Prepare("<Border Visibility=\"{Flag ? global::System.Windows.Visibility.Visible : global::System.Windows.Visibility.Collapsed}\" />", "VisibilityShadowModel", extra: extra));
        Assert.Equal(Visibility.Visible, Assert.IsType<Visibility>(Evaluate(Assert.Single(bindings), Model(assembly, "NativePrepareFixture.VisibilityShadowModel"))));
    }

    [Fact]
    public void Referenced_enum_constants_work_and_a_different_enum_identity_is_not_coerced()
    {
        var library = Reference("namespace ReferenceEnums { public enum PanelMode { Browse, Focus } }");
        const string extra = """
            namespace NativePrepareFixture {
              public class ReferencedEnumModel : System.ComponentModel.INotifyPropertyChanged {
                public ReferenceEnums.PanelMode RefMode => ReferenceEnums.PanelMode.Focus;
                public PanelMode Mode => PanelMode.Focus;
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
              }
            }
            """;
        AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(library.Image));
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{RefMode == ReferenceEnums.PanelMode.Focus}\" />", "ReferencedEnumModel", library.Reference, extra));
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly, "NativePrepareFixture.ReferencedEnumModel"))));
        AssertFailure(Prepare("<Border Tag=\"{Mode == ReferenceEnums.PanelMode.Focus}\" />", "ReferencedEnumModel", library.Reference, extra));
    }

    [Fact]
    public void A_same_named_reference_enum_does_not_replace_the_source_enum_symbol()
    {
        var library = Reference("namespace NativePrepareFixture { public enum PanelMode { Browse = 98, Focus = 99 } }");
        AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(library.Image));
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{Mode == PanelMode.Focus}\" />", reference: library.Reference));
        var model = Model(assembly);
        Assert.Equal(1, Convert.ToInt32(model.GetType().GetProperty("Mode")!.GetValue(model), CultureInfo.InvariantCulture));
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), model)));
    }

    [Fact]
    public void Simple_enum_names_use_factory_namespace_not_the_models_namespace()
    {
        AssertFailure(Prepare("<Border Tag=\"{Mode == PanelMode.Focus}\" />", "other:OtherEnumModel"));
        var (assembly, bindings) = Factories(Prepare("<Border Tag=\"{Mode == global::OtherEnums.PanelMode.Focus}\" />", "other:OtherEnumModel"));
        Assert.True(Assert.IsType<bool>(Evaluate(Assert.Single(bindings), Model(assembly, "OtherEnums.OtherEnumModel"))));
    }

    [Fact]
    public void A_private_enum_in_an_unrelated_owner_is_not_accessible_from_the_factory()
    {
        const string extra = "namespace NativePrepareFixture { public static class Holder { private enum Secret { Active } } }";
        AssertFailure(Prepare("<Border Tag=\"{Number == 2 &amp;&amp; global::NativePrepareFixture.Holder.Secret.Active == global::NativePrepareFixture.Holder.Secret.Active}\" />", extra: extra));
    }

    [Fact]
    public void Generic_constant_spelling_is_not_an_enum_field()
        => AssertFailure(Prepare("<Border Tag=\"{Mode == PanelMode.Focus&lt;int&gt;}\" />"));

    [Fact]
    public void Explicit_enum_only_constants_still_require_a_model_dependency()
        => AssertFailure(Prepare("<Border Tag=\"{wx:Expression 'PanelMode.Focus == PanelMode.Focus'}\" />"));

    [Theory]
    [InlineData("PanelMode.Focus")]
    [InlineData("Focus")]
    public void Sourcegen_uses_the_shared_lexical_enum_binding_and_emits_a_compilable_view(string constant)
    {
        var result = Generate(Prepare("<Border Tag=\"{Mode == " + constant + "}\" />"));
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken)).Where(item => item.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        using var image = new MemoryStream(); var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Fact]
    public void Sourcegen_does_not_steal_a_model_field_name_for_an_enum_constant()
    {
        var fixture = Prepare("<Border Tag=\"{Mode == PanelMode.Focus}\" />", "ShadowModel", extra: ShadowClass("public readonly ModeHolder PanelMode = new ModeHolder();"));
        var result = Generate(fixture);
        var errors = result.Diagnostics.Where(error => error.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.NotEmpty(errors);
        var owner = (IXmlLineInfo)Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Attributes("Tag"));
        Assert.All(errors, error => { Assert.Equal("TX0201", error.Id); var span = error.Location.GetLineSpan(); Assert.Equal(fixture.Input.FilePath, span.Path); Assert.Equal(owner.LineNumber - 1, span.StartLinePosition.Line); Assert.Equal(owner.LinePosition - 1, span.StartLinePosition.Character); });
    }

    private static string ShadowClass(string member) => "namespace NativePrepareFixture { public class ShadowModel : System.ComponentModel.INotifyPropertyChanged { public global::NativePrepareFixture.PanelMode Mode => global::NativePrepareFixture.PanelMode.Focus; "
        + member + " public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged {add{} remove{}} } }";
    private static NativeFixture Prepare(string body, string model = "EnumSourceModel", MetadataReference? reference = null, string extra = "")
        => NativeTestSchema.Prepare(body, dataType: model.Contains(':') ? model : "local:" + model,
            declarations: "xmlns:other=\"clr-namespace:OtherEnums\"", extraSource: Models + extra, reference: reference);
    private static (Assembly Assembly, MultiBinding[] Bindings) Factories(NativeFixture fixture, int count = 1)
    {
        fixture.AssertSuccess(count); using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics)); var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Enumerable.Range(0, count).Select(id => Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { id }))).ToArray());
    }
    private static object Model(Assembly assembly, string name = "NativePrepareFixture.EnumSourceModel") => Activator.CreateInstance(assembly.GetType(name, true)!)!;
    private static object? Evaluate(MultiBinding binding, object? model) => binding.Converter.Convert(new[] { model! }, typeof(object), null!, CultureInfo.InvariantCulture);
    private static PropertyDescriptor[] Observed(MultiBinding binding) => binding.Bindings.OfType<Binding>().SelectMany(item => item.Path?.PathParameters.Cast<object>().OfType<PropertyDescriptor>() ?? []).ToArray();
    private static void AssertFailure(NativeFixture fixture, string ownerName = "Tag")
    {
        fixture.AssertFailure("TX0201"); var errors = fixture.Result.Diagnostics.Where(error => error.IsError).ToArray(); Assert.NotEmpty(errors);
        var owner = (IXmlLineInfo)Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Attributes(ownerName));
        Assert.All(errors, error => { Assert.Equal("TX0201", error.Id); Assert.Equal(fixture.Input.FilePath, error.FilePath); Assert.Equal(owner.LineNumber, error.Line); Assert.Equal(owner.LinePosition, error.Column); });
    }
    private static (MetadataReference Reference, byte[] Image) Reference(string source)
    {
        var seed = NativeTestSchema.Prepare("<Border />"); using var image = new MemoryStream();
        var compilation = CSharpCompilation.Create("EnumLibrary_" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(source)], seed.Compilation.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken); Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var bytes = image.ToArray(); return (MetadataReference.CreateFromImage(bytes), bytes);
    }
    private static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics, GeneratorDriverRunResult Run) Generate(NativeFixture fixture)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators: [new WpfXamlSourceGenerator().AsSourceGenerator()], additionalTexts: [new XamlText(fixture.Input.FilePath, fixture.Input.Text)],
            parseOptions: (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options, optionsProvider: new OptionsProvider());
        driver = driver.RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken); var run = driver.GetRunResult();
        Assert.All(run.Results, result => Assert.Null(result.Exception)); return (output, diagnostics, run);
    }
    private sealed class XamlText(string path, string text) : AdditionalText { public override string Path => path; public override SourceText GetText(CancellationToken token = default) => SourceText.From(text, Encoding.UTF8); }
    private sealed class OptionsProvider : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions Global = new Options(new Dictionary<string, string> { ["build_property.TypedXamlEnabled"] = "true", ["build_property.TypedXamlBackend"] = "SourceGen" });
        private static readonly AnalyzerConfigOptions File = new Options(new Dictionary<string, string> { ["build_metadata.AdditionalFiles.SourceItemGroup"] = "Page", ["build_metadata.AdditionalFiles.TargetPath"] = NativeTestSchema.FilePath });
        public override AnalyzerConfigOptions GlobalOptions => Global; public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Global; public override AnalyzerConfigOptions GetOptions(AdditionalText text) => File;
    }
    private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions { public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!); }
}
