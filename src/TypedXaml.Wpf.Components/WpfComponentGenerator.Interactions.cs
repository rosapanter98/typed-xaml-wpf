using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static AttributeData? StateAttribute(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.VisualStateAttribute");

    private static void BindState(SourceProductionContext output, IPropertySymbol property, AttributeData state,
        List<(string Property, string WhenTrue, string WhenFalse, int Duration)> states)
    {
        var location = state.ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation() ?? property.Locations[0];
        if (property.IsStatic || property.Type.SpecialType != SpecialType.System_Boolean ||
            !property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.DependencyPropertyAttribute"))
            output.ReportDiagnostic(Diagnostic.Create(Template, location, "Use [VisualState] on a bool [DependencyProperty]."));
        else if (state.ConstructorArguments.Length != 2 ||
            state.ConstructorArguments[0].Value is not string whenTrue || !SyntaxFacts.IsValidIdentifier(whenTrue) ||
            state.ConstructorArguments[1].Value is not string whenFalse || !SyntaxFacts.IsValidIdentifier(whenFalse) ||
            whenTrue == whenFalse)
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                "Give [VisualState] distinct WPF state names for true and false."));
        else if (state.NamedArguments.Any(pair => pair.Key == "Duration" && pair.Value.Value is < 0))
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                "Use a nonnegative [VisualState] duration in milliseconds."));
        else if (!property.ContainingType.GetMembers($"__Update{property.Name}State").IsEmpty)
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                $"The generator owns the method '__Update{property.Name}State'."));
        else
        {
            var duration = state.NamedArguments.FirstOrDefault(pair => pair.Key == "Duration").Value.Value as int? ?? -1;
            states.Add((property.Name, whenTrue, whenFalse, duration));
        }
    }

    private static void BindInteractions(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner,
        List<ControlPart> parts, StringBuilder members)
    {
        var adapters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in owner.GetMembers().OfType<IMethodSymbol>())
        {
            foreach (var binding in method.GetAttributes())
            {
                var (eventName, handlerType) = binding.AttributeClass?.ToDisplayString() switch
                {
                    "TypedXaml.Wpf.OnClickAttribute" => ("Click", "System.Windows.RoutedEventHandler"),
                    "TypedXaml.Wpf.OnTextChangedAttribute" => ("TextChanged", "System.Windows.Controls.TextChangedEventHandler"),
                    "TypedXaml.Wpf.OnKeyDownAttribute" => ("KeyDown", "System.Windows.Input.KeyEventHandler"),
                    _ => (null, null)
                };
                if (eventName is null || handlerType is null || binding.ApplicationSyntaxReference is not { } syntax) continue;
                var location = syntax.GetSyntax(output.CancellationToken).GetLocation();
                var partName = binding.ConstructorArguments.FirstOrDefault().Value as string;
                var part = parts.FirstOrDefault(p => p.Property.Name == partName);
                if (part == null)
                {
                    output.ReportDiagnostic(Diagnostic.Create(Template, location,
                        $"'{partName}' must name a [Part] property on '{owner.Name}'."));
                    continue;
                }

                var model = compilation.GetSemanticModel(syntax.SyntaxTree);
                var eventType = PartEventType(compilation, model, syntax.Span.Start, owner, (INamedTypeSymbol)part.Property.Type, eventName);
                if (eventType is not INamedTypeSymbol { DelegateInvokeMethod: { Parameters.Length: 2 } invoke } ||
                    !SymbolEqualityComparer.Default.Equals(eventType, compilation.GetTypeByMetadataName(handlerType)))
                {
                    output.ReportDiagnostic(Diagnostic.Create(Template, location,
                        $"'{partName}' must expose an accessible {eventName} event of type {handlerType}."));
                    continue;
                }

                var args = invoke.Parameters[1].Type;
                var noArgs = method.Parameters.IsEmpty;
                if (method.DeclaredAccessibility != Accessibility.Private || !method.ReturnsVoid ||
                    !(noArgs ? Matches(method, false) : Matches(method, false, invoke.Parameters[0].Type, args)))
                {
                    output.ReportDiagnostic(Diagnostic.Create(Template, location,
                        $"Use [On{eventName}] on a private instance void method with no parameters or (object sender, {args.Name} args)."));
                    continue;
                }

                string? key = null;
                if (eventName == "KeyDown")
                {
                    key = KeyName(binding);
                    if (key is null)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(Template, location,
                            "Use a defined WPF key other than Key.None for [OnKeyDown]."));
                        continue;
                    }
                }

                var handler = key != null ? $"__KeyDown_{key}_{method.Parameters.Length}_{method.Name}" :
                    noArgs ? $"__{eventName}_{method.Name}" : method.Name;
                var adapt = noArgs || key != null;
                if (adapt && !owner.GetMembers(handler).IsEmpty)
                    output.ReportDiagnostic(Diagnostic.Create(Template, location, $"The generator owns the method '{handler}'."));
                else if (part.Events.Contains((eventName, handler)) ||
                    key != null && !noArgs && part.Events.Contains((eventName, method.Name)))
                    output.ReportDiagnostic(Diagnostic.Create(Template, location,
                        $"'{method.Name}' is already registered for '{eventName}' on '{partName}'."));
                else
                {
                    part.Events.Add((eventName, handler));
                    // Share the adapter across parts. A named method also detaches on template replacement.
                    if (!adapt || !adapters.Add(handler)) continue;
                    members.AppendLine($"    private void {handler}(object sender, {TypeName(args)} args)")
                        .AppendLine("    {");
                    if (key != null)
                        members.AppendLine($"        if (args.Key != global::System.Windows.Input.Key.@{key}) return;");
                    members.AppendLine($"        this.@{method.Name}({(noArgs ? "" : "sender, args")});")
                        .AppendLine("    }");
                }
            }
        }
    }

    private static string? KeyName(AttributeData binding)
    {
        if (binding.ConstructorArguments.Length != 2 ||
            binding.ConstructorArguments[1] is not { Type: INamedTypeSymbol type, Value: int value } || value == 0) return null;
        // Enter and Return (and other aliases) should count as the same registration.
        return type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.ConstantValue is int key && key == value)?.Name;
    }
}
