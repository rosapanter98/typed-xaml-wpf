using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace XamlToCSharpGenerator.WPF.Components;

public sealed partial class WpfComponentGenerator
{
    private const string ViewUsage =
        "Use [TypedView(typeof(Model))] on a concrete FrameworkElement with a public parameterless constructor and a closed model type.";

    private static string? ViewError(Compilation compilation, INamedTypeSymbol view, INamedTypeSymbol model)
    {
        if (model.SpecialType == SpecialType.System_Object)
            return "WPF cannot use System.Object as DataTemplate.DataType. Specify the model type in [TypedView].";
        if (Inherits(view, compilation.GetTypeByMetadataName("System.Windows.Window")))
            return $"'{view}' is a Window. Put [TypedView] on a view that WPF can embed in a template, such as a UserControl.";
        if (view.IsAbstract || view.IsGenericType || view.IsFileLocal ||
            model.IsUnboundGenericType || model.IsFileLocal || model.SpecialType == SpecialType.System_Void ||
            !compilation.IsSymbolAccessibleWithin(view, compilation.Assembly) ||
            !compilation.IsSymbolAccessibleWithin(model, compilation.Assembly) ||
            !view.InstanceConstructors.Any(constructor => constructor.DeclaredAccessibility == Accessibility.Public && constructor.Parameters.IsEmpty) ||
            !Inherits(view, compilation.GetTypeByMetadataName("System.Windows.FrameworkElement")))
            return ViewUsage;
        return null;
    }

    private static void EmitViews(SourceProductionContext output, Compilation compilation,
        List<(INamedTypeSymbol Model, INamedTypeSymbol View, Location Location)> views, bool autoRegister)
    {
        var source = new StringBuilder(Header).AppendLine("""
            namespace TypedXaml.Wpf
            {
                internal static class TypedViews
                {
                    internal static void Register(global::System.Windows.ResourceDictionary resources)
                    {
            """);
        foreach (var group in views.GroupBy(entry => TypeName(entry.Model)).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            if (group.Count() > 1)
            {
                foreach (var entry in group)
                    output.ReportDiagnostic(Diagnostic.Create(Duplicate, entry.Location,
                        $"More than one view maps to '{entry.Model}'. Keep one [TypedView] per model in this project."));
                continue;
            }

            source.Append("            Add(resources, typeof(").Append(group.Key).Append("), typeof(")
                .Append(TypeName(group.Single().View)).AppendLine("));");
        }
        source.AppendLine("""
                    }

                    private static void Add(global::System.Windows.ResourceDictionary resources,
                        global::System.Type model, global::System.Type view)
                    {
                        var key = new global::System.Windows.DataTemplateKey(model);
                        if (resources.Contains(key)) return;
                        var template = new global::System.Windows.DataTemplate(model)
                        {
                            VisualTree = new global::System.Windows.FrameworkElementFactory(view)
                        };
                        template.Seal();
                        resources.Add(key, template);
                    }
                }
            }
            """);
        output.AddSource("TypedXaml.Views.g.cs", SourceText.From(source.ToString(), Encoding.UTF8));

        if (!autoRegister || compilation.Options.OutputKind is not (OutputKind.WindowsApplication or OutputKind.ConsoleApplication) ||
            compilation.GetTypeByMetadataName("System.Windows.Application") is not { } application) return;
        // Existing startup code owns registration order. Never replace a hand-written override.
        var apps = compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type, output.CancellationToken)
            .OfType<INamedTypeSymbol>()
            .Where(type => SymbolEqualityComparer.Default.Equals(type.BaseType, application) &&
                type.ContainingType is null && !type.IsAbstract && !type.IsFileLocal && !type.IsGenericType)
            .Take(2).ToArray();
        if (apps.Length != 1 || !apps[0].GetMembers("OnStartup").IsEmpty ||
            !apps[0].DeclaringSyntaxReferences.All(reference =>
                reference.GetSyntax(output.CancellationToken) is ClassDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword))) return;

        EmitPartial(output, apps[0], "Startup", """
                protected override void OnStartup(global::System.Windows.StartupEventArgs e)
                {
                    global::TypedXaml.Wpf.TypedViews.Register(Resources);
                    base.OnStartup(e);
                }
            """);
    }
}
