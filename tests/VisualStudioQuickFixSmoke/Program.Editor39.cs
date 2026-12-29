using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    // The VS host targets .NET Framework. Compile the relevant Controls contract
    // against the host's WPF references so Roslyn resolves the real assembly identity.
    private const string FormContract = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using System.Windows;
        using System.Windows.Input;
        namespace TypedXaml.Wpf.Controls
        {
            public sealed class FormError { }
            public struct FormSaveResult { }
            public sealed class Form : FrameworkElement
            {
                public static readonly DependencyProperty EditProperty, ValidatorProperty, SaveHandlerProperty;
                public object Edit { get; set; }
                public Func<object, CancellationToken, Task<IEnumerable<FormError>>> Validator { get; set; }
                public Func<object, CancellationToken, Task<FormSaveResult>> SaveHandler { get; set; }
            }
            public sealed class GuardedCommand : Freezable, ICommand
            {
                public static readonly DependencyProperty FormProperty, CommandProperty;
                public Form Form { get; set; }
                public ICommand Command { get; set; }
                public event EventHandler CanExecuteChanged;
                public bool CanExecute(object value) => true;
                public void Execute(object value) { }
                protected override Freezable CreateInstanceCore() => new GuardedCommand();
            }
        }
        """;

    private const string FormEditorModel = """
        namespace QuickFixFixture
        {
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf.Controls;
            public sealed class LoanDraft
            {
                public Task<FormSaveResult> SaveOnDraft(LoanDraft value, CancellationToken token) => null;
            }
            public class BaseEditor
            {
                public Task<FormSaveResult> SaveHidden(LoanDraft draft, CancellationToken token) => null;
            }
            public sealed class LoanEditor : BaseEditor, System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                public LoanDraft Draft { get; set; }
                public System.Windows.Input.ICommand NewCheckoutCommand { get; set; }
                /// <summary>Check availability for this draft.</summary>
                public Task<IEnumerable<FormError>> ValidateLoanAsync(LoanDraft draft, CancellationToken token) => null;
                internal Task<FormSaveResult> SaveLoanAsync(LoanDraft draft, CancellationToken token) => null;
                public Task<FormSaveResult> SaveLoanAsync(string text) => null;
                public new Task<object> SaveHidden(LoanDraft draft, CancellationToken token) => null;
                private Task<FormSaveResult> SavePrivate(LoanDraft value, CancellationToken token) => null;
                public static Task<FormSaveResult> SaveStatic(LoanDraft value, CancellationToken token) => null;
                public Task<FormSaveResult> SaveWithoutToken(LoanDraft value) => null;
                public Task<FormSaveResult> SaveOther(object value, CancellationToken token) => null;
                public Task<IEnumerable<FormError>> ValidateWrong(string value, CancellationToken token) => null;
                public Task<FormError[]> ValidateArray(LoanDraft value, CancellationToken token) => null;
            }
        }
        """;

    private static async Task VerifyEditor39Async(AnalyzerReference reference)
    {
        using var workspace = new AdhocWorkspace();
        var token = CancellationToken.None;
        var path = Path.Combine(AppContext.BaseDirectory, "Editor39.xaml");
        var owner = Path.ChangeExtension(path, ".csproj");
        var (solution, id, source, config) = AddProject(workspace.CurrentSolution, owner, path, EditorXaml, CreateConfig(path));
        var controls = CSharpCompilation.Create("TypedXaml.Wpf.Controls",
            new[] { CSharpSyntaxTree.ParseText(FormContract) }, solution.GetProject(id)!.MetadataReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = controls.Emit(image, cancellationToken: token);
        Require(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        solution = solution.AddMetadataReference(id, MetadataReference.CreateFromImage(image.ToArray()))
            .WithDocumentText(source, SourceText.From(ModelSource + Environment.NewLine + FormEditorModel));

        Project Target(bool implicitExtensions, bool editor39)
        {
            var options = CreateConfig(path, itemGroup: "WxsgNativePage", implicitProperties: true,
                implicitExtensions: implicitExtensions, grid35: true, grid37: true, grid38: true, grid39: editor39)
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor39 = " + editor39);
            return solution.WithAnalyzerConfigDocumentText(config, SourceText.From(options)).GetProject(id)!;
        }
        var current = Target(false, true);
        var compact = Target(true, true);
        var previous = Target(true, false);
        var compilation = await current.GetCompilationAsync(token);
        var errors = compilation!.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Require(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(d => d.ToString())));
        const string page = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:QuickFixFixture" xmlns:tx="urn:typed-xaml"
                         xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                         x:Class="QuickFixFixture.View" x:DataType="local:LoanEditor">
                BODY
            </UserControl>
            """;
        async Task CheckList(Project project, string body, params string[] expected)
        {
            var markup = page.Replace("BODY", body);
            var at = markup.IndexOf('|');
            var tag = markup.Substring(markup.LastIndexOf('<', at) + 1);
            Require(XamlBindingMemberCompletionProvider.TryGetTrigger(tag.Substring(0, tag.IndexOf('|')), false, out var attribute),
                "Expected List Members for " + body);
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { project }, new[] { owner },
                path, markup.Remove(at, 1), at, token, attribute);
            var names = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(names.SequenceEqual(expected) && list?.Import is null &&
                (list is null || list.Span.Contains(new TextSpan(at, 0))), "Unexpected editor suggestions for " +
                body + " [" + string.Join(", ", names) + "]");
        }
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("ui:Form Validator='{tx:Handler ", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("ui:Form SaveHandler='{Handler ", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("ui:Form SaveHandler='{tx:Handler &apos;", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("ui:Form SaveHandler='{tx:Handler \"", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("TextBlock Text='{tx:Handler ", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("ui:Form Edit='{tx:Handler ", true),
            "Start handler completion only on form validator and save attributes.");

        const string validator = """<ui:Form Edit="{tx:Bind Draft}" Validator="{tx:Handler |}" />""";
        const string save = """<ui:Form SaveHandler="{tx:Handler Sa|}" Edit="{tx:Bind Draft}" />""";
        await CheckList(current, validator, "ValidateLoanAsync");
        await CheckList(current, save, "SaveLoanAsync");
        await CheckList(current, save.Replace("Sa|", "'Sa|ve'"), "SaveLoanAsync");
        await CheckList(compact, save.Replace("tx:", "").Replace("Sa|", "'Sa|ve'"), "SaveLoanAsync");
        await CheckList(current, save.Replace("Sa|}", "'Sa|"), "SaveLoanAsync");
        await CheckList(current, save.Replace("Sa|", "Sa|v&#101;"), "SaveLoanAsync");
        await CheckList(current, save.Replace("Sa|", "&quot;S&#x61;|ve&quot;"), "SaveLoanAsync");
        await CheckList(current, save.Replace("Sa|", "SaveH|"));
        await CheckList(current, validator.Replace("|}", "Val|"), "ValidateLoanAsync");
        await CheckList(compact, save.Replace("tx:", ""), "SaveLoanAsync");
        await CheckList(current, save.Replace("tx:Handler", "Handler"));
        await CheckList(current, save.Replace("tx:Handler", "local:Handler"));
        await CheckList(previous, validator);
        await CheckList(previous, save.Replace("tx:", ""));
        await CheckList(current, validator.Replace("{tx:Bind Draft}", "{Binding Draft}"));
        await CheckList(current, validator.Replace("ui:Form", "local:Form"));

        var text = page.Replace("BODY", validator.Replace("|", "'  ValidateLoanAsync  '")
            .Replace(" />", " SaveHandler='{tx:Handler &apos;SaveLoanAsync&apos;}' />"));
        foreach (var name in new[] { "ValidateLoanAsync", "SaveLoanAsync" })
        {
            var span = new TextSpan(text.IndexOf(name, StringComparison.Ordinal), name.Length);
            var hover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { current }, new[] { owner }, path, text, span.Start + 1, token);
            Require(hover is { } tip && tip.Span == span && tip.Content.Contains("LoanEditor." + name) &&
                tip.Content.Contains("LoanDraft draft") && tip.Content.Contains("CancellationToken token") &&
                tip.Content.Contains(name == "ValidateLoanAsync" ? "Check availability for this draft." : "FormSaveResult"),
                "Expected a verified form method signature for " + name + " but got " + hover?.Content);
            var definition = await XamlBindingNavigation.FindDefinitionAsync(new[] { current }, new[] { owner }, path, text, span, token);
            Require(definition is not null && definition.Text.ToString(definition.Span) == name &&
                definition.Text.ToString().IndexOf(name + "(LoanDraft", StringComparison.Ordinal) == definition.Span.Start,
                "Go to Definition must resolve the matching overload of " + name);
            Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { previous }, new[] { owner }, path, text, span.Start, token) is null &&
                await XamlBindingNavigation.FindDefinitionAsync(new[] { previous }, new[] { owner }, path, text, span, token) is null,
                "Older packages must suppress form method navigation and hover.");
        }

        var missing = page.Replace("BODY", validator.Replace("tx:Bind", "Bind")).Replace("xmlns:tx=\"urn:typed-xaml\"", "");
        var caret = missing.IndexOf('|');
        missing = missing.Remove(caret, 1);
        var import = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { compact }, new[] { owner },
            path, missing, caret, token);
        Require(import?.WithImport("ValidateLoanAsync") is { } edit && edit.TryApply(missing, out var updated) &&
            updated.Contains("xmlns:tx=\"urn:typed-xaml\"") && updated.Contains("{tx:Handler ValidateLoanAsync}"),
            "A handler completion and its missing namespace must commit together.");
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(previous, path, missing, new TextSpan(caret, 0), token) is null,
            "Older packages must not offer an import for Handler.");

        const string guard = """<Button><Button.Command><ui:Gua| /></Button.Command></Button>""";
        await CheckList(current, guard, "GuardedCommand");
        await CheckList(previous, guard);
        await CheckList(current, guard.Replace("ui:", "local:"));
        await CheckList(current, """<StackPanel><ui:Gua| /></StackPanel>""");
        const string guarded = """
            <Button><Button.Command>
                <ui:GuardedCommand Form="{Binding ElementName=LoanForm}" Command="{tx:Bind NewChe|}" />
            </Button.Command></Button>
            """;
        await CheckList(current, guarded, "NewCheckoutCommand");
        var commandPage = page.Replace("BODY", guarded.Replace("NewChe|", "NewCheckoutCommand"));
        var pos = commandPage.IndexOf("ui:GuardedCommand", StringComparison.Ordinal);
        Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { current }, new[] { owner },
                    path, commandPage, pos + 4, token) is { } help && help.Content.Contains("TryLeaveAsync") &&
                await XamlPropertyQuickInfoProvider.FindAsync(new[] { previous }, new[] { owner },
                    path, commandPage, pos + 4, token) is null,
            "GuardedCommand help requires the 3.9 project capability.");

        var editor = SourceText.From(page.Replace("local:LoanEditor", "local:ViewModel").Replace("BODY", """
            <tx:If When="{tx:Bind CanEdit}">
                <TextBox Text="{tx:Bind Name}" />
                <tx:Else><TextBox Text="{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}" /></tx:Else>
            </tx:If>
            """));
        var analyzed = current.Solution.WithAdditionalDocumentText(current.AdditionalDocumentIds.Single(), editor)
            .GetProject(id)!.AddAnalyzerReference(reference);
        var warnings = await XamlEditorDiagnostics.AnalyzeAsync(new[] { analyzed }, new[] { owner }, path, editor, token);
        Require(warnings.Length == 1 && warnings[0].Diagnostic.Id == "TX0246" &&
            warnings[0].Diagnostic.Severity == DiagnosticSeverity.Warning &&
            editor.ToString(warnings[0].Diagnostic.Location.SourceSpan) == "{tx:Bind Name}",
            "Expected a pending-edit warning only on the delayed TextBox. Got " + string.Join(", ", warnings.Select(d => d.Message)));
    }
}
