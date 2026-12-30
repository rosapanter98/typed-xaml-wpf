using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private sealed class ToolkitLoader : IAnalyzerAssemblyLoader
    {
        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
        public void AddDependencyLocation(string fullPath) { }
    }

    private static async Task VerifyNotificationsAsync(AnalyzerReference analyzer)
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.Combine(AppContext.BaseDirectory, "Notifications.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "Notifications.csproj");
        var owners = new[] { owner };
        var token = CancellationToken.None;
        var page = EditorXaml.Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"",
                "xmlns:tx=\"urn:typed-xaml\" tx:Scope.DataType=\"local:ViewModel\"")
            .Replace("{Binding Name}", "{tx:Bind Total}");
        var model = """
            using System.Windows.Controls;
            using CommunityToolkit.Mvvm.ComponentModel;
            namespace QuickFixFixture
            {
                public partial class View : UserControl { }
                public partial class ViewModel : ObservableObject
                {
                    // Keep this explanation.
                    [ObservableProperty]
                    private int quantity;
                    [ObservableProperty]
                    private int unitPrice;
                    public int Total => Quantity * UnitPrice;
                }
            }
            """.Replace("\r\n", "\n");
        var generator = new AnalyzerFileReference(Path.Combine(AppContext.BaseDirectory,
            "CommunityToolkit.Mvvm.SourceGenerators.dll"), new ToolkitLoader());
        generator.AnalyzerLoadFailed += (_, failure) => throw new InvalidOperationException(failure.Message, failure.Exception);
        Require(generator.GetGenerators(LanguageNames.CSharp).Length > 0, "The Toolkit generator failed to load.");
        var toolkit = MetadataReference.CreateFromFile(typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).Assembly.Location);
        var standard = MetadataReference.CreateFromFile(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "netstandard.dll"));
        var first = AddProject(workspace.CurrentSolution, owner, path, page, Options("net48"));
        var second = AddProject(first.Solution, owner, path, page, Options("net481"));
        var both = second.Solution;
        foreach (var project in both.Projects)
            both = both.AddAnalyzerReference(project.Id, generator).AddMetadataReferences(project.Id, new[] { toolkit, standard });
        var current = WithModel(model);
        var compilation = (await current.GetProject(first.ProjectId)!.GetCompilationAsync(token))!;
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Require(errors.Length == 0, "Expected real Toolkit setters. " + string.Join(", ", errors.Select(e => e.ToString())));
        var repairs = await Find(current);
        Require(repairs.Count == 2 && repairs.Any(edit => edit.Member == "quantity") &&
            repairs.Any(edit => edit.Member == "unitPrice"), "Expected a separate fix for each missing notification.");
        var inferredBase = model.Replace("partial class View : UserControl", "partial class View");
        Require((await Find(WithModel(inferredBase))).Count == 2,
            "An inferred view base can augment the compilation without changing the authored model.");
        var fix = repairs.Single(edit => edit.Member == "quantity");
        Require(fix.Label.Contains("Total") && fix.Preview.Contains("ViewModel.cs") &&
            fix.Preview.Contains("[NotifyPropertyChangedFor(nameof(Total))]") &&
            fix.Before == model && fix.Start == model.IndexOf("[ObservableProperty]", StringComparison.Ordinal) &&
            fix.Insertion == "[NotifyPropertyChangedFor(nameof(Total))]\n        ",
            "Expected one previewed C# insertion preserving comments and whitespace.");
        var updated = model.Insert(fix.Start, fix.Insertion);
        var remaining = (await Find(WithModel(updated))).Single();
        Require(remaining.Member == "unitPrice" && !repairs.Contains(remaining), "A stale preview must not match the new source.");
        var fixedProject = WithModel(updated.Insert(remaining.Start, remaining.Insertion));
        Require((await Find(fixedProject)).Count == 0, "A generated setter that already notifies must not be offered twice.");
        using (var image = new MemoryStream())
        {
            var repaired = (await fixedProject.GetProject(first.ProjectId)!.GetCompilationAsync(token))!;
            var result = repaired.Emit(image, cancellationToken: token);
            Require(result.Success, "The corrected model must compile. " + string.Join(", ", result.Diagnostics));
            var type = Assembly.Load(image.ToArray()).GetType("QuickFixFixture.ViewModel", throwOnError: true)!;
            var instance = (INotifyPropertyChanged)Activator.CreateInstance(type)!;
            var totals = new List<int>();
            instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == "Total") totals.Add((int)type.GetProperty("Total")!.GetValue(instance));
            };
            type.GetProperty("Quantity")!.SetValue(instance, 3);
            type.GetProperty("UnitPrice")!.SetValue(instance, 7);
            Require(totals.SequenceEqual(new[] { 0, 21 }), "Both generated setters must notify Total exactly once.");
        }
        Require((await Find(current.WithAnalyzerConfigDocumentText(second.ConfigId,
                SourceText.From(Options("net481", false))))).Count == 0 &&
            (await Find(current.RemoveProject(second.ProjectId))).Count == 0 &&
            (await Find(current.WithDocumentText(second.SourceId, SourceText.From(model + " ")))).Count == 0,
            "An older, missing or divergent target must block the C# edit.");
        var unsafeFields = model.Replace("private int quantity;\n        [ObservableProperty]\n        private int unitPrice;",
            "private int quantity, unitPrice;");
        Require(unsafeFields != model && (await Find(WithModel(unsafeFields))).Count == 0,
            "Never attach an attribute to a shared declaration.");
        Require((await Find(WithModel("// <auto-generated/>\n" + model))).Count == 0,
            "Never patch generated C# even when the project lists it as a regular document.");
        Require((await Find(WithModel(model.Replace("\n", "\r\n")))).Count(edit => edit.Insertion.EndsWith("\r\n        ",
            StringComparison.Ordinal)) == 2, "Preserve CRLF and the member's indentation in the C# file.");
        var linked = AddProject(current, Path.Combine(AppContext.BaseDirectory, "Other.csproj"),
            Path.Combine(AppContext.BaseDirectory, "Other.xaml"), page, Options("net48"));
        Require((await Find(linked.Solution)).Count == 0, "An additional owner of the C# file must block apply.");
        var qualified = model.Replace("using CommunityToolkit.Mvvm.ComponentModel;", "")
            .Replace("ObservableObject", "CommunityToolkit.Mvvm.ComponentModel.ObservableObject")
            .Replace("[ObservableProperty]", "[CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]");
        Require((await Find(WithModel(qualified))).Count(edit => edit.Insertion.StartsWith(
            "[global::CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedForAttribute(", StringComparison.Ordinal)) == 2,
            "Use a qualified attribute when the short spelling would not resolve.");
        var diagnostics = await XamlEditorDiagnostics.AnalyzeAsync(current.Projects.Select(p => p.AddAnalyzerReference(analyzer)).ToArray(),
            owners, path, SourceText.From(page), token);
        Require(diagnostics.Count(d => d.Diagnostic.Id == "TX0247") == 2,
            "The editor should merge matching targets while retaining both dependency warnings. " +
            string.Join(", ", diagnostics.Select(d => d.Message)));

        // Quantity is always observed. Only UnitPrice could stop waking Total
        // if its arm became inactive. The analyzer and Quick Action must agree.
        var choice = page.Replace("{tx:Bind Total}", "{= Quantity > 0 ? Total : UnitPrice}");
        var choiceText = SourceText.From(choice);
        foreach (var mode in new[] { "ordinary", "selective", "watch" })
        {
            var symbols = mode switch
            {
                "selective" => new[] { "TYPEDXAML_WPF_ACTIVE_BRANCHES" },
                "watch" => new[] { "TYPEDXAML_WPF_ACTIVE_BRANCHES", "DEBUG", "TYPED_XAML_EXPRESSION_HOT_RELOAD" },
                _ => Array.Empty<string>()
            };
            var configured = current;
            foreach (var project in current.Projects)
            {
                var settings = Options(project.Id == first.ProjectId ? "net48" : "net481")
                    .Replace("is_global = true", "is_global = true\nbuild_property.TypedXamlDirectBindings = true");
                configured = configured.WithProjectParseOptions(project.Id,
                        ((CSharpParseOptions)project.ParseOptions!).WithPreprocessorSymbols(symbols))
                    .WithAnalyzerConfigDocumentText(project.AnalyzerConfigDocuments.Single().Id, SourceText.From(settings))
                    .WithAdditionalDocumentText(project.AdditionalDocumentIds.Single(), choiceText);
            }
            var warnings = await XamlEditorDiagnostics.AnalyzeAsync(configured.Projects.Select(p => p.AddAnalyzerReference(analyzer)).ToArray(),
                owners, path, choiceText, token);
            var fixes = await Find(configured, choice);
            Require(mode == "selective"
                    ? warnings.Length == 1 && warnings[0].Diagnostic.Id == "TX0247" &&
                      warnings[0].Message.Contains("UnitPrice") && fixes.Count == 1 && fixes[0].Member == "unitPrice"
                    : warnings.IsEmpty && fixes.Count == 0,
                $"Unexpected {mode} notification analysis. " + string.Join(", ", warnings.Select(w => w.Message)));
        }

        string Options(string framework, bool enabled = true) =>
            CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: framework, targetFrameworks: "net48,net481")
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor310 = " + enabled);
        Solution WithModel(string text) => both.WithDocumentText(first.SourceId, SourceText.From(text))
            .WithDocumentText(second.SourceId, SourceText.From(text));

        async Task<List<WpfNotificationCorrection.Edit>> Find(Solution solution, string? text = null)
        {
            text ??= page;
            var edits = new List<WpfNotificationCorrection.Edit>();
            var target = await XamlBindingNavigation.FindDefinitionAsync(XamlProjectOwnership.Contexts(solution, owners, token),
                owners, path, text, new TextSpan(text.IndexOf("Total", StringComparison.Ordinal), 0), token, edits);
            Require(target is not null || edits.Count == 0, "A missing definition cannot offer an edit.");
            return edits;
        }
    }
}
