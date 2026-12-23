using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private sealed class ComponentLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }
        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }

    private static async Task VerifyBindingHoverAsync(string directory)
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.Combine(AppContext.BaseDirectory, "Report.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "Report.csproj");
        var (solution, id, model, config) = AddProject(workspace.CurrentSolution, owner, path, EditorXaml, CreateConfig(path));
        var xaml = EditorXaml.Replace("xmlns:x=", "xmlns:tx=\"urn:typed-xaml\" xmlns:x=")
            .Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"", "x:DataType=\"local:ViewModel\"")
            .Replace("{Binding Name}", "{tx:Bind Owner.Name, Mode=OneWay}");
        Project Options(bool direct = true, bool report = true, bool edits = false)
        {
            var options = CreateConfig(path, itemGroup: "WxsgNativePage").Replace("is_global = true", $"""
                is_global = true
                build_property.TypedXamlDirectBindings = {direct}
                build_property.TypedXamlDirectBindingsReport = {report}
                build_property.TypedXamlDirectTwoWayBindings = {edits}
                """);
            return solution.WithAnalyzerConfigDocumentText(config, SourceText.From(options)).GetProject(id)!;
        }

        Task<(TextSpan Span, string Content)?> Hover(Project project, string page, string token) =>
            XamlPropertyQuickInfoProvider.FindAsync(new[] { project }, new[] { owner }, path, page,
                page.LastIndexOf(token, StringComparison.Ordinal), CancellationToken.None);

        var project = Options();
        var direct = await Hover(project, xaml, "Name");
        Require(direct is { } info && xaml.Substring(info.Span.Start, info.Span.Length) == "Name" &&
            info.Content.Contains("Equipment display name.") && info.Content.Contains("[direct-one-way]"),
            "Missing direct route or property details in Quick Info. " + direct?.Content);
        var fallback = xaml.Replace("TextBlock", "TextBox").Replace("Owner.Name, Mode=OneWay", "Name, Mode=TwoWay");
        var option = await Hover(project, fallback, "Mode");
        Require(option is { } choice && fallback.Substring(choice.Span.Start, choice.Span.Length) == "{tx:Bind Name, Mode=TwoWay}" &&
            choice.Content.Contains("[two-way-disabled]") && choice.Content.Contains("TypedXamlDirectTwoWayBindings"),
            "Unsaved edits must update the authored span, WPF reason and suggestion. " + option?.Content);
        Require((await Hover(Options(edits: true), fallback, "Name"))?.Content.Contains("[direct-two-way]") == true &&
            await Hover(Options(report: false), fallback, "Mode") is null &&
            await Hover(Options(direct: false), fallback, "Mode") is null,
            "Quick Info must respect both report flags and the current two-way opt-in.");

        const string source = """
            using TypedXaml.Wpf;
            namespace QuickFixFixture
            {
                public partial class View : System.Windows.Controls.UserControl { }
                public partial class ViewModel
                {
                    [State] private int _count;
                    [State] private bool _ready;
                    public bool HasItems => Count > 0;
                    public string Label => HasItems ? "Items" : "Empty";
                    private bool CanSave() => HasItems && Ready;
                    [Command(CanExecute = nameof(CanSave))] private void Save() { }
                }
            }
            """;
        var components = new AnalyzerFileReference(Path.Combine(directory, "TypedXaml.Wpf.Components.dll"), new ComponentLoader());
        var reactive = project.AddAnalyzerReference(components)
            .Solution.WithDocumentText(model, SourceText.From(source)).GetProject(id)!;
        var markup = xaml.Replace("<TextBlock Text=\"{tx:Bind Owner.Name, Mode=OneWay}\" />",
            "<Button Content=\"{tx:Bind Label}\" Command=\"{tx:Bind SaveCommand}\" />");
        var label = await Hover(reactive, markup, "Label");
        var guard = await Hover(reactive, markup, "SaveCommand");
        Require(label?.Content.Contains("Label refreshes on changes to Count.") == true &&
            guard?.Content.Contains("SaveCommand.CanExecute refreshes on changes to Count, Ready.") == true,
            "Expected transitive computed and command guard dependencies. " + label?.Content + " / " + guard?.Content);
        var formatted = xaml.Replace("Owner.Name, Mode=OneWay", "Label, StringFormat='Item {0}'");
        var reason = await Hover(reactive, formatted, "StringFormat");
        Require(reason?.Content.Contains("WPF") == true && reason.Value.Content.Contains("Label refreshes on changes to Count."),
            "The WPF fallback report must retain the computed dependency graph. " + reason?.Content);
        var changed = reactive.Solution.WithDocumentText(model, SourceText.From(source.Replace("HasItems && Ready", "Ready")))
            .GetProject(id)!;
        Require((await Hover(changed, markup, "SaveCommand"))?.Content.Contains("CanExecute refreshes on changes to Ready.") == true,
            "A C# guard edit must invalidate Quick Info even if the XAML did not change.");
    }
}
