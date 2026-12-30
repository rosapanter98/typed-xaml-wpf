using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyGenericTypesAsync(AnalyzerReference analyzer)
    {
        using var workspace = new AdhocWorkspace();
        var token = CancellationToken.None;
        var path = Path.Combine(AppContext.BaseDirectory, "GenericTypes.xaml");
        var owner = Path.ChangeExtension(path, ".csproj");
        const string model = """
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Windows;
            using System.Windows.Controls;
            namespace QuickFixFixture
            {
                public partial class View : UserControl { }
                public sealed class ViewModel : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public Supplier[] Suppliers { get; set; }
                    public int SupplierCount { get; set; }
                    public int[] SupplierIds { get; set; }
                    public Supplier SelectedSupplier { get; set; }
                    public Other SelectedOther { get; set; }
                    public ViewModel SelectedGroup { get; set; }
                    public string RootName { get; set; }
                }
                public sealed class Other : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public int Id { get; set; }
                }
                public sealed class Supplier : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public string DisplayName { get; set; }
                }
                public struct SupplierKey { }
                internal class SupplierSecret { }
                public class Picker<T> : ItemsControl where T : class
                {
                    public static readonly DependencyProperty OptionsProperty =
                        DependencyProperty.Register(nameof(Options), typeof(IEnumerable<T>), typeof(Picker<T>));
                    public IEnumerable<T> Options { get; set; }
                    public static readonly DependencyProperty SelectedProperty =
                        DependencyProperty.Register(nameof(Selected), typeof(T), typeof(Picker<T>));
                    public T Selected { get; set; }
                }
                public class Pair<T, U> : Control { }
                public sealed class ClosedPicker<T> : ItemsControl { }
            }
            """;
        const string page = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:QuickFixFixture" xmlns:q="urn:typed-xaml"
                         x:Class="QuickFixFixture.View" x:DataType="local:ViewModel">
                BODY
            </UserControl>
            """;
        var (solution, id, source, config) = AddProject(workspace.CurrentSolution, owner, path, EditorXaml, CreateConfig(path));
        solution = solution.WithDocumentText(source, SourceText.From(model));
        Project Target(bool enabled)
        {
            var options = CreateConfig(path, itemGroup: "WxsgNativePage", grid38: true, grid39: true, implicitExtensions: true)
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor310 = " + enabled);
            return solution.WithAnalyzerConfigDocumentText(config, SourceText.From(options)).GetProject(id)!;
        }
        var current = Target(true);
        var previous = Target(false);
        var owners = new[] { owner };
        var compilation = await current.GetCompilationAsync(token);
        var errors = compilation!.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Require(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(d => d.ToString())));

        async Task CheckList(Project project, string body, params string[] expected)
        {
            var text = page.Replace("BODY", body);
            var at = text.IndexOf('|');
            var tag = text.Substring(text.LastIndexOf('<', at) + 1);
            Require(XamlBindingMemberCompletionProvider.TryGetTrigger(tag.Substring(0, tag.IndexOf('|')), false, out var attr),
                "List Members must reach a generic control. " + body);
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { project }, owners,
                path, text.Remove(at, 1), at, token, attr);
            var names = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(names.SequenceEqual(expected) && list?.Import is null &&
                (list is null || list.Span.Contains(new TextSpan(at, 0))), "Unexpected suggestions for " +
                body + " [" + string.Join(", ", names) + "]");
        }
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("local:Picker q:TypeArguments='", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("local:Picker q:TypeArguments='local:", true),
            "Opening a type argument and entering its XML alias should both trigger completion.");
        const string directive = "<local:Picker q:Ty| />";
        await CheckList(current, directive, "TypeArguments");
        await CheckList(previous, directive);
        await CheckList(current, "<local:ClosedPicker q:Ty| />");
        await CheckList(current, "<local:Picker q:TypeArguments='Auto' q:Ty| />");
        await CheckList(current, "<local:Picker xmlns:q='urn:other' q:Ty| />");
        await CheckList(current, "<local:Picker q:TypeArguments='local:Sup|' />", "Supplier");
        await CheckList(previous, "<local:Picker q:TypeArguments='local:Sup|' />");
        await CheckList(current, "<local:Picker q:TypeArguments='local:Sup|' xmlns:local='clr-namespace:Other' />");
        await CheckList(current, "<local:Pair q:TypeArguments='local:Supplier, local:SupplierK|' />", "SupplierKey");
        const string auto = "<local:Picker q:TypeArguments='Au|' ItemsSource='{q:Bind Suppliers}' />";
        await CheckList(current, auto, "Auto");
        await CheckList(previous, auto);
        await CheckList(current, auto.Replace("{q:Bind", "{Binding"));
        await CheckList(current, auto.Replace("Suppliers", "SupplierIds"));
        await CheckList(current, auto.Replace("/>", "Options='{Bind Suppliers}' />"));
        await CheckList(current, auto.Replace("Au|", "Auto").Replace("Suppliers", "Sup|"), "Suppliers");
        await CheckList(current, auto.Replace("Au|", "local:O|"));
        foreach (var arg in new[] { "Auto", "local:Supplier" })
        {
            var list = $"<local:Picker q:TypeArguments='{arg}' Options='{{Bind Suppliers}}' Selected='{{Bind Selected|}}' />";
            await CheckList(current, list, "SelectedGroup", "SelectedSupplier");
            await CheckList(current, list.Replace("Selected|", "SelectedGroup.Selected|"), "SelectedGroup", "SelectedSupplier");
            await CheckList(current, list.Replace("Selected|", "Selected|, Converter={StaticResource Convert}"),
                "SelectedGroup", "SelectedOther", "SelectedSupplier");
            var collection = $"<local:Picker q:TypeArguments='{arg}' Options='{{Bind Sup|}}' />";
            await CheckList(current, collection, "Suppliers");
            await CheckList(current, collection.Replace("Options", "ItemsSource"), "Suppliers");
            await CheckList(current, collection.Replace("Sup|", "SelectedG|"), "SelectedGroup");
        }

        const string template = """
            <local:Picker q:TypeArguments="Auto" ItemsSource="{Bind Suppliers}">
                <local:Picker.ItemTemplate>
                    <DataTemplate><TextBlock Text="{q:Bind DisplayName}" /></DataTemplate>
                </local:Picker.ItemTemplate>
            </local:Picker>
            """;
        foreach (var host in new[] { template, template.Replace("ItemsSource", "Options"),
            template.Replace("Auto", "local:Suppli&#101;r") })
        {
            await CheckList(current, host.Replace("DisplayName", "Dis|"), "DisplayName");
            await CheckList(current, host.Replace("DisplayName", "Ro|"));
            await CheckList(previous, host.Replace("DisplayName", "Dis|"));
            var text = page.Replace("BODY", host);
            var argument = host.Contains("Auto") ? "Auto" : "local:Suppli&#101;r";
            foreach (var (value, target) in new[] { (argument, "Supplier"), ("q:TypeArguments", "Picker"),
                ("DisplayName", "DisplayName"), ("Suppliers", "Suppliers") })
            {
                var span = new TextSpan(text.IndexOf(value, StringComparison.Ordinal), value.Length);
                var tip = await XamlPropertyQuickInfoProvider.FindAsync(new[] { current }, owners, path, text, span.Start + 1, token);
                var expected = value == "DisplayName" ? "Supplier.DisplayName" :
                    value == "Suppliers" ? "ViewModel.Suppliers" : "Picker<QuickFixFixture.Supplier>";
                Require(tip is { } info && info.Span == span && info.Content.Contains(expected),
                    "Quick Info should show " + expected + " over " + value + ". Got " + tip?.Content);
                var definition = await XamlBindingNavigation.FindDefinitionAsync(new[] { current }, owners, path, text, span, token);
                Require(definition is not null && definition.Text.ToString(definition.Span) == target,
                    "Expected the authored declaration of " + target + " over " + value);
                Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { previous }, owners, path, text, span.Start, token) is null &&
                    await XamlBindingNavigation.FindDefinitionAsync(new[] { previous }, owners, path, text, span, token) is null,
                    "An older package cannot resolve generic control members.");
            }
        }
        var typo = page.Replace("BODY", template.Replace("DisplayName", "DisplayNmae"));
        var typoSpan = new TextSpan(typo.IndexOf("DisplayNmae", StringComparison.Ordinal), "DisplayNmae".Length);
        var correction = await XamlBindingQuickFixProvider.FindProjectFixAsync(current, path, typo, typoSpan, token);
        Require(correction is not null && correction.TryApply(typo, out var fixedText) && fixedText == page.Replace("BODY", template),
            "An inferred item binding should offer a correction against Supplier.");
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(previous, path, typo, typoSpan, token) is null,
            "The VSIX cannot use inferred generic item types to suggest fixes for older packages.");
        var beside = page.Replace("BODY", "<StackPanel><local:Picker q:TypeArguments='Auto' ItemsSource='{Bind Suppliers}'/>" +
            "<TextBlock Text='{Bind RootNmae}'/></StackPanel>");
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(previous, path, beside,
                new TextSpan(beside.IndexOf("RootNmae", StringComparison.Ordinal), 8), token) is not null,
            "Unrelated sibling bindings retain their existing fixes on older packages.");
        var missingAlias = page.Replace("BODY", "<local:Picker tx:TypeArguments='local:Supplier'/>");
        var missingSpan = new TextSpan(missingAlias.IndexOf("tx:TypeArguments", StringComparison.Ordinal), 2);
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(current, path, missingAlias, missingSpan, token) is
                { ImportsTypedNamespace: true } &&
            await XamlBindingQuickFixProvider.FindProjectFixAsync(previous, path, missingAlias, missingSpan, token) is null,
            "An import for an unbound tx:TypeArguments requires a supporting compiler package.");
        var sourceTypo = page.Replace("BODY", template.Replace("Suppliers", "Supplires"));
        var sourceCorrection = await XamlBindingQuickFixProvider.FindProjectFixAsync(current, path, sourceTypo,
            new TextSpan(sourceTypo.IndexOf("Supplires", StringComparison.Ordinal), 9), token);
        Require(sourceCorrection is not null && sourceCorrection.TryApply(sourceTypo, out var repaired) &&
            repaired == page.Replace("BODY", template), "Correct the source binding when a typo prevents Auto inference.");
        var broken = SourceText.From(page.Replace("BODY", "<local:Picker q:TypeArguments='Auto' />"));
        var analyzed = current.Solution.WithAdditionalDocumentText(current.AdditionalDocumentIds.Single(), broken)
            .GetProject(id)!.AddAnalyzerReference(analyzer);
        var diagnostics = await XamlEditorDiagnostics.AnalyzeAsync(new[] { analyzed }, owners, path, broken, token);
        Require(diagnostics.Any(d => d.Diagnostic.Id == "TX0249" &&
            broken.ToString(d.Diagnostic.Location.SourceSpan) == "Auto"),
            "Missing inference should highlight the authored value. " + string.Join(", ", diagnostics.Select(d => d.Message)));
    }
}
