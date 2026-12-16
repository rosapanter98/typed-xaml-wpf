using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XamlToCSharpGenerator.WPF.Components;

public sealed partial class WpfComponentGenerator
{
    // Roslyn can see CLR events from referenced controls, but sibling generated sources
    // are unavailable. Read their declarations independently of source order.
    private static IEnumerable<string> LocalRoutedEvents(Compilation compilation, INamedTypeSymbol? type)
    {
        var marker = compilation.GetTypeByMetadataName("TypedXaml.Wpf.RoutedEventAttribute");
        for (; type != null && SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
            type = type.BaseType)
        {
            foreach (var attribute in type.GetAttributes())
                if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker) &&
                    attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string name)
                    yield return name;
        }
    }

    private static void AddRoutedEvent(SourceProductionContext output, Compilation compilation,
        INamedTypeSymbol owner, AttributeSyntax attribute, HashSet<string> names)
    {
        var location = attribute.GetLocation();
        if (attribute.Parent?.Parent is not ClassDeclarationSyntax declaration ||
            !declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || owner.IsFileLocal ||
            owner.IsGenericType || owner.ContainingType is not null ||
            !(Inherits(owner, compilation.GetTypeByMetadataName("System.Windows.UIElement")) ||
              Inherits(owner, compilation.GetTypeByMetadataName("System.Windows.ContentElement")) ||
              Inherits(owner, compilation.GetTypeByMetadataName("System.Windows.UIElement3D"))))
        {
            output.ReportDiagnostic(Diagnostic.Create(EventRule, location,
                "Declare routed events on a top-level, non-generic partial UIElement, ContentElement or UIElement3D class."));
            return;
        }

        var data = owner.GetAttributes().FirstOrDefault(item =>
            item.ApplicationSyntaxReference is { } syntax && syntax.SyntaxTree == attribute.SyntaxTree && syntax.Span == attribute.Span);
        if (data is null || data.ConstructorArguments.Length != 1 || data.ConstructorArguments[0].Value is not string name ||
            !SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
        {
            output.ReportDiagnostic(Diagnostic.Create(EventRule, location,
                "Give the routed event a valid C# identifier, for example [RoutedEvent(\"Dismissed\")]."));
            return;
        }

        var strategy = "Bubble";
        foreach (var argument in data.NamedArguments)
        {
            if (argument.Key != "Strategy") continue;
            var field = argument.Value.Type?.GetMembers().OfType<IFieldSymbol>()
                .FirstOrDefault(member => member.HasConstantValue && Equals(member.ConstantValue, argument.Value.Value));
            if (field is null)
            {
                output.ReportDiagnostic(Diagnostic.Create(EventRule, location,
                    "Choose RoutingStrategy.Bubble, RoutingStrategy.Tunnel or RoutingStrategy.Direct."));
                return;
            }
            strategy = field.Name;
        }

        var members = new[] { name, name + "Event", "Raise" + name };
        var model = compilation.GetSemanticModel(attribute.SyntaxTree);
        foreach (var member in members)
        {
            if (member != owner.Name && !names.Contains(member) && model.LookupSymbols(attribute.SpanStart, owner, member).IsEmpty)
                continue;
            output.ReportDiagnostic(Diagnostic.Create(Collision, location,
                $"'{owner.Name}' already has a member named '{member}'. Choose another routed event name or remove the existing member."));
            return;
        }
        names.UnionWith(members);
        EmitPartial(output, owner, "Event." + name, $$"""
                public static readonly global::System.Windows.RoutedEvent {{name}}Event =
                    global::System.Windows.EventManager.RegisterRoutedEvent("{{name}}", global::System.Windows.RoutingStrategy.{{strategy}},
                        typeof(global::System.Windows.RoutedEventHandler), typeof({{TypeName(owner)}}));

                public event global::System.Windows.RoutedEventHandler {{name}}
                {
                    add => AddHandler({{name}}Event, value);
                    remove => RemoveHandler({{name}}Event, value);
                }

                private void Raise{{name}}() => RaiseEvent(new global::System.Windows.RoutedEventArgs({{name}}Event, this));
            """);
    }
}
