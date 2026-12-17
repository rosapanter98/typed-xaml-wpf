using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

// Track a single ControlTemplate namescope during native binding. Nested
// templates create their own scope; resources and styles never supply parts.
internal sealed class WpfNativeTemplateParts
{
    internal readonly record struct Part(string Name, INamedTypeSymbol Type, bool Required);

    private readonly Dictionary<string, Part> remaining = new(StringComparer.Ordinal);
    private readonly INamedTypeSymbol owner;

    private WpfNativeTemplateParts(INamedTypeSymbol owner) => this.owner = owner;

    internal static WpfNativeTemplateParts? Create(INamedTypeSymbol owner)
    {
        WpfNativeTemplateParts? scope = null;
        foreach (var part in GetParts(owner))
        {
            scope ??= new WpfNativeTemplateParts(owner);
            scope.remaining.Add(part.Name, part);
        }
        return scope;
    }

    internal static IEnumerable<Part> GetParts(INamedTypeSymbol owner)
    {
        HashSet<string>? seen = null;
        for (var type = owner; type is not null; type = type.BaseType)
        {
            var attributes = type.GetAttributes();
            HashSet<string>? required = null;
            var templated = false;
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass is { Name: "RequiredPartAttribute" } marker &&
                    marker.ToDisplayString() == "TypedXaml.Wpf.RequiredPartAttribute" &&
                    attribute.ConstructorArguments.FirstOrDefault().Value is string name)
                    (required ??= new(StringComparer.Ordinal)).Add(name);
                else if (attribute.AttributeClass is { Name: "TemplatedControlAttribute" } control &&
                    control.ToDisplayString() == "TypedXaml.Wpf.TemplatedControlAttribute")
                    templated = true;
            }
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass is not { Name: "TemplatePartAttribute" } marker ||
                    marker.ToDisplayString() != "System.Windows.TemplatePartAttribute" ||
                    attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Name").Value.Value is not string { Length: > 0 } name ||
                    attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Type").Value.Value is not INamedTypeSymbol { TypeKind: not TypeKind.Error } expected ||
                    !(seen ??= new(StringComparer.Ordinal)).Add(name)) continue;

                yield return new Part(name, expected, required?.Contains(name) == true);
            }

            // Editor compilations can contain source declarations before the
            // component generator has published TemplatePart metadata.
            if (!templated || type.DeclaringSyntaxReferences.IsDefaultOrEmpty) continue;
            foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.Type is not INamedTypeSymbol { TypeKind: not TypeKind.Error } expected ||
                    property.GetAttributes().FirstOrDefault(a =>
                        a.AttributeClass is { Name: "PartAttribute" } partMarker &&
                        partMarker.ToDisplayString() == "TypedXaml.Wpf.PartAttribute") is not { } part) continue;
                var name = part.ConstructorArguments.FirstOrDefault().Value as string ?? "PART_" + property.Name;
                if ((seen ??= new(StringComparer.Ordinal)).Add(name))
                    yield return new Part(name, expected, part.NamedArguments.Any(pair => pair.Key == "Required" && pair.Value.Value is true));
            }
        }
    }

    internal static bool Accepts(Compilation compilation, INamedTypeSymbol type, Part part)
    {
        var conversion = compilation.ClassifyCommonConversion(type, part.Type);
        return conversion.IsIdentity || conversion.IsImplicit && conversion.IsReference;
    }

    internal void Observe(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context)
    {
        if (node.NameDeclaration is not { } declaration || node.Name is not { } name ||
            !remaining.TryGetValue(name, out var part)) return;
        remaining.Remove(name);
        if (type is null || type.TypeKind == TypeKind.Error || node.FactoryMethod is not null || node.Condition is not null) return;

        if (Accepts(context.Compilation, type, part)) return;
        var diagnostic = new DiagnosticInfo("TX0238",
            $"Template part '{name}' on '{owner.Name}' requires '{part.Type.ToDisplayString()}' but is '{type.ToDisplayString()}'.",
            context.Document.FilePath, declaration.Line, declaration.Column, true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, new XamlPropertyAssignment("Name",
            declaration.IsDirective ? WpfXmlNamespaces.Xaml : "", name, false, declaration.Line, declaration.Column),
            new TextSpan(0, name.Length));
    }

    internal void Complete(XamlObjectNode template, BindingContext context)
    {
        foreach (var part in remaining.Values)
            if (part.Required)
                context.Diagnostics.Add(new DiagnosticInfo("TX0238",
                    $"The ControlTemplate for '{owner.Name}' requires a part named '{part.Name}' of type '{part.Type.ToDisplayString()}'.",
                    context.Document.FilePath, template.Line, template.Column, true));
    }
}
