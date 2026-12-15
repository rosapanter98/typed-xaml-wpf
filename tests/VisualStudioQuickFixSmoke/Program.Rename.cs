using System;
using System.Collections.Generic;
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
    private static async Task VerifyCrossProjectRenameAsync(Project project, string path, CancellationToken token)
    {
        const string model = """
            namespace Checkout
            {
                public sealed class Draft : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Borrower { get; set; }
                    public string Equipment { get; set; }
                    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                }
            }
            """;
        const string view = """
            namespace QuickFixFixture
            {
                public class View : System.Windows.Controls.UserControl { }
                public sealed class ViewModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public Checkout.Draft Draft { get; } = new Checkout.Draft();
                    public string Caption => Draft.Borrower;
                    public string Borrower => "Unrelated";
                    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                }
            }
            """;
        const string markup = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:QuickFixFixture" xmlns:tx="urn:typed-xaml"
                         x:Class="QuickFixFixture.View" tx:Scope.DataType="local:ViewModel">
                <StackPanel>
                    <TextBlock Text="{tx:Bind Draft.Borrower}" />
                    <TextBlock Text="{= Draft.Borrower + ' ready'}" />
                    <TextBlock Text="{Binding Draft.Borrower}" />
                    <TextBlock Text="Borrower" />
                </StackPanel>
            </UserControl>
            """;
        var id = ProjectId.CreateNewId();
        var root = Path.GetDirectoryName(path)!;
        var modelPath = Path.Combine(root, "Draft.cs");
        var solution = project.Solution.WithDocumentText(project.DocumentIds.Single(), SourceText.From(view))
            .AddProject(id, "CheckoutModel", "CheckoutModel", LanguageNames.CSharp)
            .WithProjectFilePath(id, Path.Combine(root, "CheckoutModel.csproj"))
            .WithProjectCompilationOptions(id, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(id, project.MetadataReferences)
            .AddDocument(DocumentId.CreateNewId(id), "Draft.cs", SourceText.From(model), filePath: modelPath)
            .AddProjectReference(project.Id, new ProjectReference(id));
        var target = await XamlBindingNavigation.FindDefinitionAsync(new[] { solution.GetProject(project.Id)! },
            new[] { project.FilePath! }, path, markup, new TextSpan(markup.IndexOf("Borrower", StringComparison.Ordinal), 0), token);
        Require(target?.Path == modelPath, "The XAML path must resolve to the referenced library's property.");
        var declarations = await XamlBindingNavigation.FindPropertiesAsync(solution, modelPath,
            () => SourceText.From(model), target!.Span, token);
        var consumers = await XamlBindingNavigation.FindConsumersAsync(declarations, token);
        var open = new Dictionary<string, SourceText?> { [path] = SourceText.From(markup) };
        var plan = await XamlRenamePlan.CreateAsync(declarations, consumers, open, "BorrowerName", token);
        Require(plan.CanApply && plan.Files.Length == 3 &&
            plan.Files.Single(f => f.Path == modelPath).After.ToString() == model.Replace("Borrower", "BorrowerName") &&
            plan.Files.Single(f => f.Path == path).After.ToString() == markup.Replace("Draft.Borrower", "Draft.BorrowerName") &&
            plan.Files.Single(f => f.Path.EndsWith("ViewModel.cs")).After.ToString() == view.Replace("Draft.Borrower", "Draft.BorrowerName"),
            "Expected one preview with the declaration, C# use and three XAML paths. " + plan.Preview);
        Require(!(await XamlRenamePlan.CreateAsync(declarations, consumers, open, "Equipment", token)).CanApply,
            "A conflicting name must prevent the entire rename.");
        var otherRoot = Path.Combine(root, "Other");
        var otherPath = Path.Combine(otherRoot, "Editor.xaml");
        var second = AddProject(solution, Path.Combine(otherRoot, "Other.csproj"), otherPath, markup,
            CreateConfig(otherPath, itemGroup: "WxsgNativePage", implicitExtensions: true));
        solution = second.Solution.WithProjectAssemblyName(second.ProjectId, "Other")
            .WithDocumentText(second.SourceId, SourceText.From(view))
            .AddProjectReference(second.ProjectId, new ProjectReference(id));
        open[otherPath] = SourceText.From(markup);
        var usage = await XamlBindingNavigation.FindPropertiesAsync(solution, Path.Combine(root, "ViewModel.cs"),
            () => SourceText.From(view), new TextSpan(view.IndexOf("Borrower", StringComparison.Ordinal), 0), token);
        var siblings = await XamlBindingNavigation.FindConsumersAsync(usage, token);
        var both = await XamlRenamePlan.CreateAsync(usage, siblings, open, "BorrowerName", token);
        Require(both.CanApply && both.Files.Length == 5 && both.Files.Any(f => f.Path == otherPath),
            "Starting at a C# use must include both apps sharing the library. " + both.Preview);
        open[path] = SourceText.From(markup.Replace("Text=\"Borrower\"", "Text=\"{tx:Bind Drafts[0].Borrower}\""));
        Require(!(await XamlRenamePlan.CreateAsync(declarations, consumers, open, "BorrowerName", token)).CanApply,
            "An unresolved indexed path must prevent partial application.");
        open[path] = null;
        Require(!(await XamlRenamePlan.CreateAsync(declarations, consumers, open, "BorrowerName", token)).CanApply,
            "An unavailable buffer must prevent the entire rename.");
    }
}
