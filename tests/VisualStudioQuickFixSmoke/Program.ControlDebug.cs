using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyControlDebugAsync()
    {
        using var workspace = new AdhocWorkspace();
        var token = CancellationToken.None;
        var path = Path.Combine(AppContext.BaseDirectory, "ControlDebug.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "ControlDebug.csproj");
        var owners = new[] { owner };
        const string model = """
            using CommunityToolkit.Mvvm.Input;
            using CommunityToolkit.Mvvm.ComponentModel;
            namespace QuickFixFixture
            {
                public partial class View : System.Windows.Controls.UserControl { }
                public partial class ViewModel : ObservableObject
                {
                    public string Name => "private data";
                    [RelayCommand(CanExecute = nameof(Allowed))]
                    private void OnSave() { }
                    public void Save() { }
                    private bool Allowed() => Name.Length != 0;
                    [RelayCommand(CanExecute = nameof(Ready))]
                    private void Reset() { }
                    public bool Ready => true;
                    [RelayCommand]
                    private void Clear() { }
                }
            }
            """;
        const string button = """<Button x:Name="Save" Content="private label" Command="{tx:Bind SaveCommand}"/>""";
        var page = EditorXaml.Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"",
                "xmlns:tx=\"urn:typed-xaml\" tx:Scope.DataType=\"local:ViewModel\"")
            .Replace("<TextBlock Text=\"{Binding Name}\" />", button);
        var setup = CreateConfig(path, itemGroup: "WxsgNativePage")
            .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor310 = true");
        var metadata = new[]
        {
            MetadataReference.CreateFromFile(typeof(CommunityToolkit.Mvvm.Input.RelayCommandAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "netstandard.dll"))
        };
        var generator = new AnalyzerFileReference(Path.Combine(AppContext.BaseDirectory,
            "CommunityToolkit.Mvvm.SourceGenerators.dll"), new ToolkitLoader());
        var fixture = AddProject(workspace.CurrentSolution, owner, path, page, setup);
        var original = fixture.Solution.WithDocumentText(fixture.SourceId, SourceText.From(model))
            .AddMetadataReferences(fixture.ProjectId, metadata).AddAnalyzerReference(fixture.ProjectId, generator)
            .GetProject(fixture.ProjectId)!;
        var project = original.WithParseOptions(((CSharpParseOptions)original.ParseOptions!)
            .WithPreprocessorSymbols("DEBUG", "TYPEDXAML_WPF_BINDING_PROFILER"));
        var compilation = (await project.GetCompilationAsync(token))!;
        var errors = compilation.GetDiagnostics().Where(e => e.Severity == DiagnosticSeverity.Error).ToArray();
        Require(errors.Length == 0, "Expected generated Toolkit commands. " + string.Join(", ", errors.Select(e => e.ToString())));
        var action = await Find(page);
        Require(action?.Expression == "global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Describe(this.Save, global::System.Windows.UIElement.IsEnabledProperty),nq" &&
            action.Preview.Contains("QuickFixFixture.View") && !action.Preview.Contains("private") &&
            action.Label == "Copy Watch expression for 'Save.IsEnabled'", "Expected a value-free debugger action for Save.");
        Require(action!.Links.Any(l => l.Role == "CanExecute" && l.Target.Text.ToString(l.Target.Span) == "Allowed") &&
            action.Links.Any(l => l.Role == "command handler" && l.Target.Text.ToString(l.Target.Span) == "OnSave"),
            "The generated command must go to its actual guard and handler. " + action.Preview);
        var target = await XamlBindingNavigation.FindDefinitionAsync(new[] { original }, owners, path, page,
            Position(page, "SaveCommand"), token, navigateCommands: true);
        Require(target?.Text.ToString(target.Span) == "OnSave", "F12 must prefer the Toolkit handler even without profiling.");
        var reset = await Find(page.Replace("SaveCommand", "ResetCommand"));
        Require(reset!.Links.Any(l => l.Role == "CanExecute" && l.Target.Text.ToString(l.Target.Span) == "Ready"),
            "A generated command can check a Boolean property.");
        var observable = project.Solution.WithDocumentText(fixture.SourceId, SourceText.From(model.Replace(
            "public bool Ready => true;", "[ObservableProperty] private bool _ready;"))).GetProject(project.Id)!;
        var observableGuard = await Find(page.Replace("SaveCommand", "ResetCommand"), context: observable);
        Require(observableGuard!.Links.Any(l => l.Role == "CanExecute" && l.Target.Text.ToString(l.Target.Span) == "_ready"),
            "A generated Boolean guard must open its actual observable field. " + observableGuard.Preview);
        var clear = await Find(page.Replace("SaveCommand", "ClearCommand"));
        Require(clear!.Links.Length == 1 && clear.Links[0].Role == "command handler",
            "A command without CanExecute must not imply a guard.");
        var guard = await Find(page.Replace("{tx:Bind SaveCommand}", "{tx:Call Save(), When='Ready'}"));
        Require(guard!.Links.Any(l => l.Target.Text.ToString(l.Target.Span) == "Ready"),
            "A typed command guard must link to its Boolean source.");

        var sharedId = ProjectId.CreateNewId();
        var sharedPath = Path.Combine(AppContext.BaseDirectory, "SharedModel.cs");
        const string view = "public partial class View : System.Windows.Controls.UserControl { }";
        var shared = project.Solution.AddProject(sharedId, "Shared", "Shared", LanguageNames.CSharp)
            .WithProjectCompilationOptions(sharedId, project.CompilationOptions!)
            .AddAnalyzerReference(sharedId, generator).AddMetadataReferences(sharedId, project.MetadataReferences)
            .AddDocument(DocumentId.CreateNewId(sharedId), "SharedModel.cs", SourceText.From(model.Replace(view, "")), filePath: sharedPath)
            .WithDocumentText(fixture.SourceId, SourceText.From("namespace QuickFixFixture { " + view + " }"))
            .AddProjectReference(project.Id, new ProjectReference(sharedId)).GetProject(project.Id)!;
        var referenced = await Find(page.Replace("clr-namespace:QuickFixFixture", "clr-namespace:QuickFixFixture;assembly=Shared"), context: shared);
        Require(referenced?.Links.Length == 2 && referenced.Links.All(l => l.Target.Path == sharedPath),
            "Cross-project commands require the exact owning model compilation. " + referenced?.Preview);
        foreach (var declaration in new[] { "public object Save => throw new System.Exception();", "private int Save;",
            "private dynamic Save;", "private System.Windows.Controls.Button Save;" })
            Require(await Find(page, context: WithMember("View.xaml.cs", declaration)) is null,
                "An unsaved name must not reference an authored code-behind member. " + declaration);
        Require(await Find(page, context: WithMember("View.g.i.cs", "internal System.Windows.Controls.TextBlock Save;")) is null,
            "An old generated field of a different type must not be used.");
        Require(await Find(page, context: WithMember("View.g.i.cs", "internal System.Windows.Controls.Button Save;")) is not null,
            "A generated WPF field with the correct type should be accepted.");

        var changed = page.Replace(button, """<TextBlock Name="Save" Text="{tx:Bind Name}" Visibility="Hidden"/>""");
        var label = await Find(changed);
        Require(label?.Subject == "Save.Text" && label.Expression.Contains("global::System.Windows.Controls.TextBlock.TextProperty") &&
            label.Links.Single().Target.Text.ToString(label.Links.Single().Target.Span) == "Name" && !label.Agrees(action),
            "An unsaved control change must resolve its new owner and model source.");
        Require((await Find(changed, "Visibility"))?.Subject == "Save.Visibility", "The selected property wins over the default.");
        foreach (var invalid in new[]
        {
            page.Replace(button, $"<StackPanel>{button}{button}</StackPanel>"),
            page.Replace(button, $"<ItemsControl><ItemsControl.ItemTemplate><DataTemplate>{button}</DataTemplate></ItemsControl.ItemTemplate></ItemsControl>"),
            page.Replace(button, "<UserControl.Resources>" + button + "</UserControl.Resources>"),
            page.Replace("x:Name=\"Save\"", "x:Name=\"Save.ToString()\""),
            page.Replace("x:Name=\"Save\"", "x:Name=\"Save\u202e\""),
            page.Replace("x:Name=\"Save\"", "d:Name=\"Save\""),
            page.Replace("x:Name=\"Save\"", "x:Name=\"Save\" Name=\"Other\""),
            page.Replace("x:Class=\"QuickFixFixture.View\"", "")
        }) Require(await Find(invalid) is null, "A non-field must never become a Watch expression. " + invalid);
        Require(await Find(page, context: original) is null, "A disabled profiler must not offer a debugger expression.");
        foreach (var settings in new[] { setup.Replace("Editor310 = true", "Editor310 = false"),
            setup.Replace("WxsgNativePage", "TypedXamlMigrationPage") })
        {
            var unavailable = project.Solution.WithAnalyzerConfigDocumentText(fixture.ConfigId, SourceText.From(settings))
                .GetProject(project.Id)!;
            Require(await Find(page, context: unavailable) is null, "The debugger command needs a selected 3.10 page.");
        }
        static TextSpan Position(string text, string marker) => new(text.IndexOf(marker, StringComparison.Ordinal) + 1, 0);
        Project WithMember(string fileName, string declaration) => project.AddDocument(fileName,
            "namespace QuickFixFixture { public partial class View { " + declaration + " } }",
            filePath: Path.Combine(AppContext.BaseDirectory, fileName)).Project;
        Task<XamlControlDebug.Plan?> Find(string text, string marker = "Save", Project? context = null) =>
            XamlControlDebug.FindAsync(new[] { context ?? project }, owners, path, text, Position(text, marker), token);
    }
}
