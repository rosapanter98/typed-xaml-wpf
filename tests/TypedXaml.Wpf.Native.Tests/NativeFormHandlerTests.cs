using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormHandlerTests
{
    private static readonly MetadataReference Controls = NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using System.Windows;
        namespace TypedXaml.Wpf.Controls;
        public sealed class FormError { }
        public readonly struct FormSaveResult { }
        public sealed class Form : FrameworkElement
        {
            public static readonly DependencyProperty EditProperty = DependencyProperty.Register(nameof(Edit), typeof(object), typeof(Form));
            public static readonly DependencyProperty ValidatorProperty = DependencyProperty.Register(nameof(Validator),
                typeof(Func<object, CancellationToken, Task<IEnumerable<FormError>>>), typeof(Form));
            public static readonly DependencyProperty SaveHandlerProperty = DependencyProperty.Register(nameof(SaveHandler),
                typeof(Func<object, CancellationToken, Task<FormSaveResult>>), typeof(Form));
            public object Edit { get; set; }
            public System.Windows.Input.ICommand SubmitCommand { get; }
            public Func<object, CancellationToken, Task<IEnumerable<FormError>>> Validator { get; set; }
            public Func<object, CancellationToken, Task<FormSaveResult>> SaveHandler { get; set; }
        }
        """);

    private const string Model = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel;
        using System.Threading;
        using System.Threading.Tasks;
        using TypedXaml.Wpf.Controls;
        namespace NativePrepareFixture
        {
        public partial class View { private sealed class __WXSG_FormHandler<A, B, C> { } }
        public sealed class Draft
        {
            public Task<FormSaveResult> OnDraft(Draft draft, CancellationToken token) => throw new NotImplementedException();
        }
        public interface First { Task<FormSaveResult> Save(Draft draft, CancellationToken token); }
        public interface Second { Task<FormSaveResult> Save(Draft draft, CancellationToken token); }
        public interface Both : First, Second, INotifyPropertyChanged { Draft Draft { get; } }
        internal class Parent
        {
            public Task<FormSaveResult> Inherited(Draft draft, CancellationToken token) => throw new NotImplementedException();
        }
        internal sealed class HandlerModel : Parent, INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public Draft? Draft { get; set; }
            public HandlerModel? Selected { get; set; }
            public object Untyped => Draft!;
            public Func<object, CancellationToken, Task<FormSaveResult>>? Existing { get; set; }
            public static Func<object, CancellationToken, Task<IEnumerable<FormError>>>? StaticValidator => null;
            internal Task<IEnumerable<FormError>> Validate(Draft draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> Save(Draft draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> Save(object draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> @class(Draft draft, CancellationToken token) => throw new NotImplementedException();
            private Task<FormSaveResult> Hidden(Draft draft, CancellationToken token) => throw new NotImplementedException();
            public static Task<FormSaveResult> Static(Draft draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> Wrong(object draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> Generic<T>(T draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> ByRef(in Draft draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormSaveResult> MissingToken(Draft draft) => throw new NotImplementedException();
            public Task<FormSaveResult> Optional(Draft draft, CancellationToken token, int n = 0) => throw new NotImplementedException();
            public ValueTask<FormSaveResult> Value(Draft draft, CancellationToken token) => throw new NotImplementedException();
            public Task<FormError[]> Array(Draft draft, CancellationToken token) => throw new NotImplementedException();
        }
        }
        """;

    private static NativeFixture Prepare(string body, bool compact = false, bool direct = false, string? model = "local:HandlerModel") =>
        NativeTestSchema.Prepare(body, model, """xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" """,
            extraSource: Model, reference: Controls, implicitExtensions: compact, directBindings: direct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Named_form_command_uses_the_form_instead_of_the_outer_view_model(bool direct)
    {
        var fixture = Prepare("""
            <StackPanel>
              <ui:Form x:Name="LoanForm" Edit="{Bind Draft}" SaveHandler="{Handler Save}"/>
              <Button Command="{Bind #LoanForm.SubmitCommand}"/>
            </StackPanel>
            """, compact: true, direct: direct);
        fixture.AssertSuccess(3);
        Assert.Contains(".ElementName = \"LoanForm\";", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false, "Save")]
    [InlineData(false, true, "Inherited")]
    [InlineData(true, false, "@class")]
    [InlineData(true, true, "Save")]
    public void Handlers_bind_to_the_outer_model_independently_of_attribute_order(bool compact, bool direct, string method)
    {
        var body = $$"""<ui:Form SaveHandler="{Handler {{method}}}" Validator="{Handler Validate}" Edit="{Bind Draft}"/>""";
        var fixture = Prepare(compact ? body : body.Replace("{", "{wx:", StringComparison.Ordinal), compact, direct);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain(":Handler ", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("{Handler ", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("Draft", "TwoWay")]
    [InlineData("Draft", "OneTime")]
    [InlineData("Selected.Draft", "OneTime")]
    public void Existing_edit_modes_and_a_bound_save_delegate_compile_with_a_typed_validator(string path, string mode)
    {
        var fixture = Prepare($$"""
            <ui:Form Edit="{Bind {{path}}, Mode={{mode}}}" SaveHandler="{Bind Existing, Mode=OneTime}"
                     Validator="{Handler Validate}"/>
            """, compact: true, direct: true);
        fixture.AssertSuccess(3);
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create("Form9",
            [CSharpSyntaxTree.ParseText(Model, parse9), CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    [Theory]
    [InlineData("SaveHandler", "Hidden")]
    [InlineData("SaveHandler", "Static")]
    [InlineData("SaveHandler", "OnDraft")]
    [InlineData("SaveHandler", "Wrong")]
    [InlineData("SaveHandler", "Generic")]
    [InlineData("SaveHandler", "ByRef")]
    [InlineData("SaveHandler", "MissingToken")]
    [InlineData("SaveHandler", "Optional")]
    [InlineData("SaveHandler", "Value")]
    [InlineData("SaveHandler", "Validate")]
    [InlineData("Validator", "Save")]
    [InlineData("Validator", "Array")]
    [InlineData("SaveHandler", "Mi&#115;sing")]
    public void Unsupported_signatures_point_at_the_method_and_explain_the_call(string target, string method)
    {
        var fixture = Prepare($$"""<ui:Form Edit="{wx:Bind Draft}" {{target}}="{wx:Handler {{method}}}"/>""");
        fixture.AssertFailure("TX0233");
        var error = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0233");
        var span = fixture.Result.DiagnosticSpans[error];
        Assert.Equal(method, fixture.Input.Text.Substring(span.Start, span.Length));
        Assert.Contains("Draft, CancellationToken", error.Message);
        Assert.Contains(target == "Validator" ? "Task<IEnumerable<FormError>>" : "Task<FormSaveResult>", error.Message);
    }

    [Theory]
    [InlineData("<ui:Form SaveHandler='{wx:Handler Save}'/>")]
    [InlineData("<ui:Form Edit='{Binding Draft}' SaveHandler='{wx:Handler Save}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Untyped}' SaveHandler='{wx:Handler Save}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' SaveHandler='{wx:Handler}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' SaveHandler='{wx:Handler Save()}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' SaveHandler='{wx:Handler Model.Save}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' SaveHandler='{wx:Handler Method=Save}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' SaveHandler='{wx:Handler Save, Extra}'/>")]
    [InlineData("<ui:Form Edit='{wx:Bind Draft}' Tag='{wx:Handler Save}'/>")]
    [InlineData("<Button Command='{wx:Handler Save}'/>")]
    [InlineData("<Button Tag='{Binding ConverterParameter={wx:Handler Save}}'/>")]
    [InlineData("<Button><Button.Tag><wx:Handler/></Button.Tag></Button>")]
    public void Handler_requires_a_direct_form_target_typed_edit_and_one_method_name(string body) =>
        Prepare(body).AssertFailure("TX0233");

    [Theory]
    [InlineData(" {wx:Handler Save}")]
    [InlineData(" {Handler Save}")]
    [InlineData("{}{wx:Handler Save}")]
    public void Wpf_literals_are_preserved(string value)
    {
        var fixture = Prepare($"<TextBlock Tag='{value}'/>", compact: true);
        fixture.AssertSuccess(0);
        Assert.Contains(value, fixture.Result.PreparedXaml);
    }

    [Fact]
    public void An_implicit_handler_cannot_hide_in_a_binding_argument() =>
        Prepare("""<TextBlock Text="{Binding ConverterParameter={Handler Save}}"/>""", compact: true).AssertFailure("TX0233");

    [Fact]
    public void Ambiguous_inherited_methods_are_not_picked_by_declaration_order()
    {
        var fixture = Prepare("""<ui:Form Edit="{wx:Bind Draft}" SaveHandler="{wx:Handler Save}"/>""", model: "local:Both");
        fixture.AssertFailure("TX0233");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0233" && d.Message.Contains("ambiguous"));
    }

    [Fact]
    public void Existing_delegate_bindings_remain_ordinary_wpf_markup()
    {
        var fixture = Prepare("""
            <ui:Form Edit="{Binding Draft}" Validator="{x:Static local:HandlerModel.StaticValidator}"
                     SaveHandler="{Binding Existing}"/>
            """, compact: true, direct: true);
        fixture.AssertSuccess(0);
        Assert.Contains("{Binding Existing}", fixture.Result.PreparedXaml);
        Assert.Contains("HandlerModel.StaticValidator", fixture.Result.PreparedXaml);
    }
}
