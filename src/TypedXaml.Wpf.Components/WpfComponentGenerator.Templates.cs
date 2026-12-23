using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static void AddTemplate(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner, Location location,
        Dictionary<INamedTypeSymbol, HashSet<string>> acceptedStates)
    {
        var token = output.CancellationToken;
        if (owner.ContainingType != null || owner.IsGenericType || owner.IsFileLocal ||
            !owner.DeclaringSyntaxReferences.All(reference => reference.GetSyntax(token) is ClassDeclarationSyntax declaration &&
                declaration.Modifiers.Any(SyntaxKind.PartialKeyword)) ||
            !Inherits(owner, compilation.GetTypeByMetadataName("System.Windows.Controls.Control")))
        {
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                "Use [TemplatedControl] on a top-level, non-generic partial WPF Control class."));
            return;
        }

        if (owner.StaticConstructors.Any(constructor => !constructor.IsImplicitlyDeclared) ||
            HookConflict(owner, "OnStyleInitialized", isStatic: true))
        {
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                "The generator owns the static constructor. Move additional metadata to static partial void OnStyleInitialized()."));
            return;
        }

        var partAttribute = compilation.GetTypeByMetadataName("TypedXaml.Wpf.PartAttribute");
        var eventAttribute = compilation.GetTypeByMetadataName("TypedXaml.Wpf.PartEventAttribute");
        var dependencyObject = compilation.GetTypeByMetadataName("System.Windows.DependencyObject");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in owner.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == "System.Windows.TemplatePartAttribute" &&
                attribute.NamedArguments.FirstOrDefault(pair => pair.Key == "Name").Value.Value is string existing)
                names.Add(existing);

        var parts = new List<ControlPart>();
        var states = new List<(string Property, string WhenTrue, string WhenFalse, int Duration)>();
        foreach (var property in owner.GetMembers().OfType<IPropertySymbol>())
        {
            token.ThrowIfCancellationRequested();
            if (StateAttribute(property) is { } state)
                BindState(output, property, state, states);

            var attributes = property.GetAttributes();
            var part = attributes.FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, partAttribute));
            var events = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, eventAttribute)).ToArray();
            if (part == null && events.Length == 0) continue;
            var member = property.Locations[0];
            if (part == null || property.DeclaredAccessibility != Accessibility.Private ||
                property.IsStatic || property.IsVirtual || property.IsOverride || property.IsAbstract ||
                property.ReturnsByRef || property.ReturnsByRefReadonly || property.GetMethod == null || property.SetMethod != null ||
                property.NullableAnnotation != NullableAnnotation.Annotated ||
                property.Type is not INamedTypeSymbol type || type.IsFileLocal || !Inherits(type, dependencyObject) ||
                property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(token) is not PropertyDeclarationSyntax syntax ||
                !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) || !syntax.Modifiers.Any(SyntaxKind.PrivateKeyword) ||
                syntax.Initializer != null ||
                syntax.AccessorList is not { Accessors.Count: 1 } list || list.Accessors[0] is not { Body: null, ExpressionBody: null })
            {
                output.ReportDiagnostic(Diagnostic.Create(Template, member,
                    "Declare [Part] private partial Button? Name { get; } using a nullable WPF DependencyObject type. [PartEvent] requires [Part]."));
                continue;
            }

            var name = part.ConstructorArguments.FirstOrDefault().Value as string ?? "PART_" + property.Name;
            var field = "__part_" + property.Name;
            if (!SyntaxFacts.IsValidIdentifier(name) || !names.Add(name))
            {
                output.ReportDiagnostic(Diagnostic.Create(Template, member,
                    $"Use a unique WPF part name for '{property.Name}'. '{name}' is invalid or already declared."));
                continue;
            }
            if (!owner.GetMembers(field).IsEmpty)
            {
                output.ReportDiagnostic(Diagnostic.Create(Template, member, $"'{owner.Name}' already declares the generated field '{field}'."));
                continue;
            }

            var bindings = BindPartEvents(output, compilation, syntax, owner, type, events);
            var required = part.NamedArguments.Any(pair => pair.Key == "Required" && pair.Value.Value is true);
            parts.Add(new ControlPart(property, name, field, required, bindings));
        }

        var hasLifecycle = parts.Count != 0 || states.Count != 0;
        var sealedLifecycle = false;
        if (hasLifecycle)
            for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
                if (cur.GetMembers("OnApplyTemplate").OfType<IMethodSymbol>().Any(m => m.IsSealed && m.Parameters.Length == 0) ||
                    cur.GetMembers("OnTemplateChanged").OfType<IMethodSymbol>().Any(m => m.IsSealed && m.Parameters.Length == 2))
                {
                    sealedLifecycle = true;
                    break;
                }
        if (hasLifecycle && (sealedLifecycle || !owner.GetMembers("OnApplyTemplate").IsEmpty || !owner.GetMembers("OnTemplateChanged").IsEmpty ||
            !owner.GetMembers("__DetachParts").IsEmpty || !owner.GetMembers("__partsApplied").IsEmpty ||
            HookConflict(owner, "OnPartsDetaching", isStatic: false) || HookConflict(owner, "OnPartsApplied", isStatic: false)))
        {
            output.ReportDiagnostic(Diagnostic.Create(Template, location,
                "The generator owns OnApplyTemplate, OnTemplateChanged, __DetachParts and __partsApplied. Use partial void OnPartsDetaching() and OnPartsApplied() for custom behavior."));
            return;
        }
        if (states.Count != 0)
        {
            if (!acceptedStates.TryGetValue(owner, out var ownerStates))
                acceptedStates.Add(owner, ownerStates = new HashSet<string>(StringComparer.Ordinal));
            foreach (var state in states)
                ownerStates.Add(state.Property);
        }

        var members = new StringBuilder().AppendLine($$"""
                static @{{owner.Name}}()
                {
                    DefaultStyleKeyProperty.OverrideMetadata(typeof({{TypeName(owner)}}),
                        new global::System.Windows.FrameworkPropertyMetadata(typeof({{TypeName(owner)}})));
                    OnStyleInitialized();
                }

                static partial void OnStyleInitialized();
            """);
        var metadata = new StringBuilder();
        BindInteractions(output, compilation, owner, parts, members);
        if (hasLifecycle) EmitParts(parts, states, metadata, members);
        EmitPartial(output, owner, "Template", members.ToString(), metadata.ToString());
    }

    private static List<(string Event, string Handler)> BindPartEvents(SourceProductionContext output,
        Compilation compilation, PropertyDeclarationSyntax syntax, INamedTypeSymbol owner, INamedTypeSymbol type,
        AttributeData[] events)
    {
        var model = compilation.GetSemanticModel(syntax.SyntaxTree);
        var position = syntax.Identifier.SpanStart;
        var bindings = new List<(string Event, string Handler)>();
        foreach (var binding in events)
        {
            var where = binding.ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation() ?? syntax.Identifier.GetLocation();
            if (binding.ConstructorArguments.Length != 2 || binding.ConstructorArguments[0].Value is not string eventName ||
                binding.ConstructorArguments[1].Value is not string handler ||
                !SyntaxFacts.IsValidIdentifier(eventName) || !SyntaxFacts.IsValidIdentifier(handler))
            {
                output.ReportDiagnostic(Diagnostic.Create(Template, where, "Use [PartEvent(\"Click\", nameof(Handler))] with simple member names."));
                continue;
            }

            var delegateType = PartEventType(compilation, model, position, owner, type, eventName);
            if (delegateType == null)
                output.ReportDiagnostic(Diagnostic.Create(Template, where, $"'{type.Name}' has no accessible instance event '{eventName}'."));
            else if (!model.ClassifyConversion(position, SyntaxFactory.ParseExpression("@" + handler), delegateType).IsMethodGroup)
                output.ReportDiagnostic(Diagnostic.Create(Template, where, $"'{handler}' must match the '{eventName}' event delegate '{delegateType}'."));
            else if (bindings.Contains((eventName, handler)))
                output.ReportDiagnostic(Diagnostic.Create(Template, where, $"'{handler}' is already registered for '{eventName}' on '{syntax.Identifier.ValueText}'."));
            else
                bindings.Add((eventName, handler));
        }
        return bindings;
    }

    private static ITypeSymbol? PartEventType(Compilation compilation, SemanticModel model, int position,
        INamedTypeSymbol owner, INamedTypeSymbol type, string eventName) =>
        model.LookupSymbols(position, type, eventName).FirstOrDefault() switch
        {
            IEventSymbol { IsStatic: false } e when compilation.IsSymbolAccessibleWithin(e, owner, type) => e.Type,
            null when LocalRoutedEvents(compilation, type).Contains(eventName) =>
                compilation.GetTypeByMetadataName("System.Windows.RoutedEventHandler"),
            _ => null
        };

    private static bool HookConflict(INamedTypeSymbol owner, string name, bool isStatic) =>
        owner.GetMembers(name).Any(member =>
            member is not IMethodSymbol { Parameters.IsEmpty: true, ReturnsVoid: true, IsGenericMethod: false } method ||
            method.IsStatic != isStatic || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not MethodDeclarationSyntax syntax ||
            !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) || method.DeclaredAccessibility != Accessibility.Private ||
            syntax.Modifiers.Any(SyntaxKind.PrivateKeyword) || syntax.Body == null && syntax.ExpressionBody == null);

    private sealed class ControlPart(IPropertySymbol property, string name, string field, bool required, List<(string Event, string Handler)> events)
    {
        internal readonly IPropertySymbol Property = property;
        internal readonly string Name = name;
        internal readonly string Field = field;
        internal readonly bool Required = required;
        internal readonly List<(string Event, string Handler)> Events = events;
    }

    private static void EmitParts(List<ControlPart> parts, List<(string Property, string WhenTrue, string WhenFalse, int Duration)> states,
        StringBuilder metadata, StringBuilder members)
    {
        foreach (var part in parts)
        {
            var type = part.Property.Type.ToDisplayString(Signature);
            metadata.AppendLine($"[global::System.Windows.TemplatePartAttribute(Name = \"{part.Name}\", Type = typeof({TypeName(part.Property.Type)}))]");
            if (part.Required)
                metadata.AppendLine($"[global::TypedXaml.Wpf.RequiredPartAttribute(\"{part.Name}\")]");
            members.AppendLine($$"""

                    private {{type}} {{part.Field}};
                    private partial {{type}} @{{part.Property.Name}} => {{part.Field}};
                """);
        }

        foreach (var state in states)
        {
            var duration = state.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture);
            metadata.AppendLine($"[global::TypedXaml.Wpf.VisualStatePairAttribute(\"{state.WhenTrue}\", \"{state.WhenFalse}\", {duration})]");
            members.AppendLine($$"""

                    private void __Update{{state.Property}}State(bool useTransitions)
                    {
                        if (__partsApplied)
                            global::System.Windows.VisualStateManager.GoToState(this,
                                this.@{{state.Property}} ? "{{state.WhenTrue}}" : "{{state.WhenFalse}}", useTransitions);
                    }
                """);
        }

        members.AppendLine("""

                private bool __partsApplied;
                partial void OnPartsDetaching();
                partial void OnPartsApplied();

                protected override void OnTemplateChanged(global::System.Windows.Controls.ControlTemplate oldTemplate,
                    global::System.Windows.Controls.ControlTemplate newTemplate)
                {
                    __DetachParts();
                    base.OnTemplateChanged(oldTemplate, newTemplate);
                }

                private void __DetachParts()
                {
                    if (!__partsApplied) return;
                    __partsApplied = false;
                    OnPartsDetaching();
            """);
        foreach (var part in parts)
        {
            WriteEvents(members, part, "-=");
            members.AppendLine($"        {part.Field} = null;");
        }

        members.AppendLine("""
                }

                public override void OnApplyTemplate()
                {
                    __DetachParts();
                    base.OnApplyTemplate();
            """);
        foreach (var part in parts)
            members.AppendLine($"        {part.Field} = GetTemplateChild(\"{part.Name}\") as {TypeName(part.Property.Type)};");
        foreach (var part in parts)
            WriteEvents(members, part, "+=");
        members.AppendLine("        __partsApplied = true;");
        foreach (var state in states)
            members.AppendLine($"        __Update{state.Property}State(false);");
        members.AppendLine("""
                    OnPartsApplied();
                }
            """);
    }

    private static void WriteEvents(StringBuilder members, ControlPart part, string operation)
    {
        if (part.Events.Count == 0) return;
        members.AppendLine($"        if ({part.Field} is not null)").AppendLine("        {");
        foreach (var binding in part.Events)
            members.AppendLine($"            {part.Field}.@{binding.Event} {operation} @{binding.Handler};");
        members.AppendLine("        }");
    }
}
