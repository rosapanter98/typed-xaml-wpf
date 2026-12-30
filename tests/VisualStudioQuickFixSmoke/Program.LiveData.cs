using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyLiveDataAsync()
    {
        using var workspace = new AdhocWorkspace();
        var token = CancellationToken.None;
        var path = Path.Combine(AppContext.BaseDirectory, "LiveData.xaml");
        var owner = Path.ChangeExtension(path, ".csproj");
        var owners = new[] { owner };
        var (solution, id, source, config) = AddProject(workspace.CurrentSolution, owner, path, EditorXaml, CreateConfig(path));
        const string controls = """
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Windows.Controls;
            using System.Windows.Data;
            using System.Windows;
            namespace TypedXaml.Wpf.Controls
            {
                public sealed class LatestSnapshot<T> : INotifyPropertyChanged where T : class
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public T Current { get; }
                }
                public sealed class PagedRows<T,K> : CollectionView, IReadOnlyList<PagedRow<T>>
                {
                    public PagedRows() : base(new object[0]) {}
                    public PagedRow<T> this[int index] => null;
                    IEnumerator<PagedRow<T>> IEnumerable<PagedRow<T>>.GetEnumerator() => null;
                }
                public sealed class PagedRow<T> : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public T Value { get; }
                    public int Index { get; }
                    public bool IsLoading { get; }
                }
                public static class GridPaste
                {
                    public static void SetFillDown(DataGrid grid, bool value) {}
                }
                public static class Paging
                {
                    public static readonly DependencyProperty SearchProperty =
                        DependencyProperty.RegisterAttached("Search", typeof(string), typeof(Paging));
                    public static string GetSearch(DataGrid grid) => "";
                    public static void SetSearch(DataGrid grid, string value) {}
                    public static readonly DependencyProperty FindProperty =
                        DependencyProperty.RegisterAttached("Find", typeof(string), typeof(Paging));
                    public static string GetFind(DataGrid grid) => "";
                    public static void SetFind(DataGrid grid, string value) {}
                    public static readonly DependencyProperty EnabledProperty =
                        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(Paging));
                    public static bool GetEnabled(DataGrid grid) => false;
                    public static void SetEnabled(DataGrid grid, bool value) {}
                }
            }
            """;
        const string model = """
            using System.ComponentModel;
            using TypedXaml.Wpf.Controls;
            namespace QuickFixFixture
            {
                public sealed class ViewModel : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler PropertyChanged;
                    public LatestSnapshot<Reading> Feed { get; }
                    public string FilterText => "";
                    public PagedRows<Loan,int> Loans { get; }
                    public Loan[] Ordinary { get; }
                }
                public sealed class Loan
                {
                    public string Name => "";
                    public string Index => "";
                    public Loan Child => null;
                    public string Mutable { get; set; }
                }
                public sealed class Reading { public string Label => ""; public bool Connected => false; }
            }
            """;
        const string page = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:QuickFixFixture"
                         xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                         x:Class="QuickFixFixture.View" x:DataType="local:ViewModel">
                BODY
            </UserControl>
            """;
        solution = solution.WithDocumentText(source, SourceText.From(model));
        var references = solution.GetProject(id)!.MetadataReferences;
        Project Target(bool enabled, string schema = controls)
        {
            var assembly = CSharpCompilation.Create("TypedXaml.Wpf.Controls", new[] { CSharpSyntaxTree.ParseText(schema) },
                references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var image = new MemoryStream();
            var emit = assembly.Emit(image, cancellationToken: token);
            Require(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            var options = CreateConfig(path, itemGroup: "WxsgNativePage", grid38: true, grid39: true,
                implicitExtensions: true, implicitProperties: true)
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor310 = " + enabled);
            return solution.WithAnalyzerConfigDocumentText(config, SourceText.From(options)).GetProject(id)!
                .AddMetadataReference(MetadataReference.CreateFromImage(image.ToArray()));
        }
        var current = Target(true);
        var older = Target(false);
        var oldControls = Target(true, controls.Replace("class Paging", "class OlderPaging").Replace("typeof(Paging)", "typeof(OlderPaging)"));
        var wrongGetter = Target(true, controls.Replace("string GetSearch(DataGrid", "string GetSearch(ListBox"));
        async Task Check(Project project, string body, params string[] expected)
        {
            var text = page.Replace("BODY", body);
            var at = text.IndexOf('|');
            var tag = text.Substring(text.LastIndexOf('<', at) + 1);
            Require(XamlBindingMemberCompletionProvider.TryGetTrigger(tag.Substring(0, tag.IndexOf('|')), false, out var attr),
                "Failed to trigger live data completion in " + body);
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { project }, owners, path,
                text.Remove(at, 1), at, token, attr);
            var names = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(names.SequenceEqual(expected), "Unexpected live data members in " + body + " [" + string.Join(", ", names) + "]");
        }
        const string panel = """<StackPanel DataContext="{Bind Feed.Current}"><TextBlock Text="{Bind Label}"/></StackPanel>""";
        await Check(current, panel.Replace("Label", "La|"), "Label");
        await Check(current, panel.Replace("Label", "Fil|"));
        await Check(older, panel.Replace("Label", "La|"));
        await Check(current, panel.Replace("Feed.Current", "Feed.Cu|"), "Current");
        var fixedFeed = current.Solution.WithDocumentText(source,
            SourceText.From(model.Replace("ViewModel : INotifyPropertyChanged", "ViewModel"))).GetProject(id)!;
        await Check(fixedFeed, panel.Replace("Feed.Current", "Feed.Cu|"), "Current");
        await Check(fixedFeed, panel.Replace("Label", "La|"), "Label");
        const string grid = """<DataGrid ItemsSource="{Bind Loans}" IsReadOnly="True" ui:Paging.Enabled="True"><Column Bind="Value.Name"/></DataGrid>""";
        await Check(current, grid.Replace("Value.Name", "Val|"), "Value");
        await Check(current, grid.Replace("Value.Name", "Na|"), "Name");
        await Check(current, grid.Replace("Value.Name", "I|"), "Index", "IsLoading");
        await Check(current, grid.Replace("Value.Name", "Value.I|"), "Index");
        await Check(current, grid.Replace("Value.Name", "Child.Na|"), "Name");
        await Check(current, grid.Replace("Value.Name", "Mu|"));
        await Check(older, grid.Replace("Value.Name", "Na|"));
        await Check(current, grid.Replace("Value.Name", "Value.Na|"), "Name");
        await Check(older, grid.Replace("Value.Name", "Value.Na|"));
        await Check(current, grid.Replace("Enabled=\"True\"", "|"), "Enabled", "Find", "Search");
        await Check(current, grid.Replace("Enabled=\"True\"", "Enabled=\"True\" ui:Paging.|"), "Find", "Search");
        await Check(current, grid.Replace("Enabled=\"True\"", "Enabled=\"False\" ui:Paging.|"));
        await Check(older, grid.Replace("Enabled=\"True\"", "|"));
        await Check(oldControls, grid.Replace("Enabled=\"True\"", "|"));
        await Check(wrongGetter, grid.Replace("Enabled=\"True\"", "S|"));
        await Check(current, grid.Replace("Enabled=\"True\"", "|").Replace("Loans", "Ordinary"));
        await Check(current, grid.Replace("ui:Paging.Enabled=\"True\"", "Sea|"));
        await Check(current, grid.Replace("ui:Paging.Enabled=\"True\"", "Sor|"));
        await Check(current, grid.Replace("ui:Paging.Enabled=\"True\"", "Fil|"));
        await Check(current, grid.Replace("Bind=\"Value.Name\"", "Bind=\"Value.Name\" Ed|"));
        await Check(current, grid.Replace("Bind=\"Value.Name\"", "Bind=\"Value.Name\" Sum|"));
        await Check(current, grid.Replace("ui:Paging.Enabled=\"True\"", "ui:GridPaste.Handler='{Binding Handler}' ui:GridPaste.Fi|"));
        await Check(current, grid.Replace("Loans", "Ordinary")
            .Replace("ui:Paging.Enabled=\"True\"", "ui:GridPaste.Handler='{Binding Handler}' ui:GridPaste.Fi|"), "FillDown");
        await Check(current, grid.Replace("ui:Paging.Enabled=\"True\"", "ui:Paging.Search='{Bind Fil|}'"), "FilterText");
        await Check(older, grid.Replace("ui:Paging.Enabled=\"True\"", "ui:Paging.Search='{Bind Fil|}'"));
        var typo = page.Replace("BODY", grid.Replace("Value.Name", "Child.Nmae"));
        var typoSpan = new TextSpan(typo.IndexOf("Nmae", StringComparison.Ordinal), "Nmae".Length);
        var correction = await XamlBindingQuickFixProvider.FindProjectFixAsync(current, path, typo, typoSpan, token);
        Require(correction is not null && correction.TryApply(typo, out var repaired) && repaired == typo.Replace("Nmae", "Name"),
            "The paged row repair must change only the authored member.");
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(older, path, typo, typoSpan, token) is null,
            "Older packages cannot compile the implicit paged row path.");
        Require(XamlBindingMemberCompletionProvider.TryGetTrigger("DataGrid ui:Paging.", true, out var property) && property,
            "Typing a dot after Paging should offer provider attributes.");
        foreach (var (body, word, description) in new[]
        {
            (panel, "Label", "Reading.Label"), (grid, "Name", "Loan.Name"),
            (grid.Replace("Value.Name", "Name"), "Name", "Loan.Name"),
            (grid.Replace("Value.Name", "Child.Name"), "Child", "Loan.Child"),
            (grid.Replace("Value.Name", "Child.Name"), "Name", "Loan.Name"),
            (grid.Replace("Value.Name", "Value.Index"), "Index", "Loan.Index"),
            (grid, "ui:Paging.Enabled", "provider"),
            (grid.Replace("ui:Paging.Enabled", "ui:Paging.Search='{Bind FilterText}' ui:Paging.Enabled"),
                "FilterText", "ViewModel.FilterText")
        })
        {
            var text = page.Replace("BODY", body);
            var span = new TextSpan(text.LastIndexOf(word, StringComparison.Ordinal), word.Length);
            var tip = await XamlPropertyQuickInfoProvider.FindAsync(new[] { current }, owners, path, text, span.Start + 1, token);
            Require(tip is { } info && info.Span == span && info.Content.Contains(description),
                "Expected " + description + " on " + word + " but got " + tip?.Content);
            Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { older }, owners, path, text, span.Start + 1, token) is null,
                "An older package cannot infer live data members.");
            if (word.StartsWith("ui:", StringComparison.Ordinal)) continue;
            var definition = await XamlBindingNavigation.FindDefinitionAsync(new[] { current }, owners, path, text, span, token);
            Require(definition is not null && definition.Text.ToString(definition.Span) == word,
                "Expected the declaration of " + word + " in the live view model.");
        }
    }
}
