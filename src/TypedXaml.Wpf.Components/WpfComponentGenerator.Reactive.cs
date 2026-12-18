using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static void EmitReactiveComponent(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner)
    {
        var token = output.CancellationToken;
        if (!IsPartialClass(owner))
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"'{owner.Name}' must be declared partial to use [Component], [Observable], [State], or [Prop]."));
            return;
        }

        var isComponent = owner.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute");
        var inpcSymbol = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
        var feSymbol = compilation.GetTypeByMetadataName("System.Windows.FrameworkElement");
        var dpObjectSymbol = compilation.GetTypeByMetadataName("System.Windows.DependencyObject");

        var implementsInpc = inpcSymbol is not null && (
            SymbolEqualityComparer.Default.Equals(owner, inpcSymbol) ||
            owner.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inpcSymbol)));
        var hasPropertyChangedEvent = HasMemberInHierarchy(owner, "PropertyChanged");
        var hasOnPropertyChanged = HasMethodInHierarchy(owner, "OnPropertyChanged", 1);

        // Collect [Observable] / [State] fields
        var stateFields = new List<(IFieldSymbol Field, string PropertyName)>();
        var fieldToProp = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in owner.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst) continue;
            var isReactiveField = field.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute");
            if (!isReactiveField) continue;

            var propName = DerivePropertyName(field.Name);
            if (string.IsNullOrEmpty(propName) || propName == field.Name)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' must be lowercase or underscore-prefixed so a distinct PascalCase property can be generated."));
                continue;
            }
            stateFields.Add((field, propName));
            fieldToProp[field.Name] = propName;
        }

        // Collect [Prop] partial properties
        var propSymbols = new List<(IPropertySymbol Property, AttributeData Attr)>();
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            var attr = prop.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.PropAttribute");
            if (attr is null) continue;
            if (!Inherits(owner, dpObjectSymbol))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' requires a DependencyObject owner."));
                continue;
            }
            propSymbols.Add((prop, attr));
        }

        // Build static dependency graph for get-only / expression-bodied computed properties
        var knownSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (f, p) in stateFields) { knownSources.Add(f.Name); knownSources.Add(p); }
        foreach (var (p, _) in propSymbols) knownSources.Add(p.Name);

        var computedDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            if (prop.IsStatic || prop.IsIndexer || prop.SetMethod is not null || prop.GetMethod is null) continue;
            if (propSymbols.Any(p => p.Property.Name == prop.Name)) continue;

            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax(token) is not PropertyDeclarationSyntax pds) continue;
                SyntaxNode? body = pds.ExpressionBody is not null
                    ? pds.ExpressionBody.Expression
                    : pds.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
                if (body is null) continue;
                foreach (var id in body.DescendantNodes().OfType<IdentifierNameSyntax>())
                    refs.Add(id.Identifier.ValueText);
            }
            if (refs.Count > 0)
                computedDeps[prop.Name] = refs;
        }

        // Compute transitive reverse dependencies: sourceProp -> ordered list of computed properties to notify
        Dictionary<string, List<string>> dependents = new(StringComparer.Ordinal);
        foreach (var sourceName in stateFields.Select(s => s.PropertyName).Concat(propSymbols.Select(p => p.Property.Name)))
        {
            var seedNames = new HashSet<string>(StringComparer.Ordinal) { sourceName };
            foreach (var (f, p) in stateFields)
                if (p == sourceName) seedNames.Add(f.Name);

            var visited = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>();
            var queue = new Queue<string>(seedNames);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var kv in computedDeps)
                {
                    if (kv.Value.Contains(current) && visited.Add(kv.Key))
                    {
                        ordered.Add(kv.Key);
                        queue.Enqueue(kv.Key);
                    }
                }
            }
            dependents[sourceName] = ordered;
        }

        var sb = new StringBuilder(1024);
        sb.Append(Header);
        var ns = owner.ContainingNamespace.IsGlobalNamespace ? "" : owner.ContainingNamespace.ToDisplayString();
        if (ns.Length != 0) sb.Append("namespace ").Append(ns).Append("\n{\n");

        var baseClause = !implementsInpc ? " : global::System.ComponentModel.INotifyPropertyChanged" : "";
        sb.Append("partial class @").Append(owner.Name).Append(baseClause).Append("\n{\n");

        if (!hasPropertyChangedEvent)
            sb.AppendLine("    public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;");
        if (!hasOnPropertyChanged)
        {
            sb.AppendLine("    protected void OnPropertyChanged(string? propertyName) =>");
            sb.AppendLine("        PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(propertyName));");
        }

        // Auto-wire DataContext = this on [Component] FrameworkElements if OnInitialized isn't already overridden
        if (isComponent && Inherits(owner, feSymbol) &&
            !owner.GetMembers("OnInitialized").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.Parameters.Length == 1))
        {
            sb.AppendLine("    protected override void OnInitialized(global::System.EventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        base.OnInitialized(e);");
            sb.AppendLine("        if (DataContext is null) DataContext = this;");
            sb.AppendLine("    }");
        }

        // Emit [Observable] / [State] properties
        foreach (var (field, propName) in stateFields)
        {
            var typeName = TypeName(field.Type);
            sb.Append("    public ").Append(typeName).Append(" @").Append(propName).AppendLine();
            sb.AppendLine("    {");
            sb.Append("        get => this.@").Append(field.Name).AppendLine(";");
            sb.AppendLine("        set");
            sb.AppendLine("        {");
            sb.Append("            if (global::System.Collections.Generic.EqualityComparer<").Append(typeName)
                .Append(">.Default.Equals(this.@").Append(field.Name).AppendLine(", value)) return;");
            sb.Append("            On").Append(propName).AppendLine("Changing(value);");
            sb.Append("            this.@").Append(field.Name).AppendLine(" = value;");
            sb.Append("            On").Append(propName).AppendLine("Changed(value);");
            sb.Append("            OnPropertyChanged(nameof(@").Append(propName).AppendLine("));");
            foreach (var dep in dependents[propName])
                sb.Append("            OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(propName).Append("Changing(").Append(typeName).AppendLine(" value);");
            sb.Append("    partial void On").Append(propName).Append("Changed(").Append(typeName).AppendLine(" value);");
        }

        // Emit [Prop] DependencyProperties that also notify computed properties
        foreach (var (prop, attr) in propSymbols)
        {
            var typeName = TypeName(prop.Type);
            var defaultExpr = $"default({typeName})";
            if (attr.ConstructorArguments.Length == 1 && !attr.ConstructorArguments[0].IsNull)
                defaultExpr = FormatTypedConstant(attr.ConstructorArguments[0]);
            else if (attr.NamedArguments.FirstOrDefault(kv => kv.Key == "Default") is { Key: "Default", Value.IsNull: false } namedDefault)
                defaultExpr = FormatTypedConstant(namedDefault.Value);
            var twoWay = attr.NamedArguments.Any(kv => kv.Key == "TwoWay" && kv.Value.Value is true);

            var metadataExpr = twoWay
                ? $"new global::System.Windows.FrameworkPropertyMetadata({defaultExpr}, global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, __On{prop.Name}PropChanged)"
                : $"new global::System.Windows.PropertyMetadata({defaultExpr}, __On{prop.Name}PropChanged)";

            sb.Append("    public static readonly global::System.Windows.DependencyProperty @").Append(prop.Name).AppendLine("Property =");
            sb.Append("        global::System.Windows.DependencyProperty.Register(nameof(@").Append(prop.Name).Append("), typeof(")
                .Append(typeName.TrimEnd('?')).Append("), typeof(@").Append(owner.Name).Append("), ").Append(metadataExpr).AppendLine(");");
            sb.Append("    public partial ").Append(typeName).Append(" @").Append(prop.Name).AppendLine();
            sb.AppendLine("    {");
            sb.Append("        get => (").Append(typeName).Append(")GetValue(@").Append(prop.Name).AppendLine("Property);");
            sb.Append("        set => SetValue(@").Append(prop.Name).AppendLine("Property, value);");
            sb.AppendLine("    }");
            sb.Append("    private static void __On").Append(prop.Name)
                .AppendLine("PropChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)");
            sb.AppendLine("    {");
            sb.Append("        if (d is not @").Append(owner.Name).AppendLine(" owner) return;");
            sb.Append("        owner.On").Append(prop.Name).Append("Changed((").Append(typeName).AppendLine(")e.NewValue);");
            sb.Append("        owner.OnPropertyChanged(nameof(@").Append(prop.Name).AppendLine("));");
            foreach (var dep in dependents[prop.Name])
                sb.Append("        owner.OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(prop.Name).Append("Changed(").Append(typeName).AppendLine(" value);");
        }

        sb.AppendLine("}");
        if (ns.Length != 0) sb.AppendLine("}");

        output.AddSource("TypedXaml.Reactive." + owner.ToDisplayString() + ".g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static bool IsPartialClass(INamedTypeSymbol owner) =>
        owner.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax c &&
            c.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)));

    private static bool HasMemberInHierarchy(INamedTypeSymbol type, string name)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
            if (cur.GetMembers(name).Length > 0) return true;
        return false;
    }

    private static bool HasMethodInHierarchy(INamedTypeSymbol type, string name, int paramCount)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
            if (cur.GetMembers(name).OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.Parameters.Length == paramCount &&
                    (paramCount != 1 || m.Parameters[0].Type.SpecialType == SpecialType.System_String)))
                return true;
        return false;
    }

    private static string DerivePropertyName(string fieldName)
    {
        var s = fieldName;
        if (s.StartsWith("m_", StringComparison.Ordinal)) s = s.Substring(2);
        else if (s.StartsWith("s_", StringComparison.Ordinal)) s = s.Substring(2);
        else s = s.TrimStart('_');
        if (s.Length == 0) return string.Empty;
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }

    private static string FormatTypedConstant(TypedConstant constant) => constant.Kind switch
    {
        TypedConstantKind.Primitive when constant.Value is string text => SymbolDisplay.FormatLiteral(text, true),
        TypedConstantKind.Primitive when constant.Value is bool b => b ? "true" : "false",
        TypedConstantKind.Primitive when constant.Value is char c => SymbolDisplay.FormatLiteral(c, true),
        TypedConstantKind.Primitive when constant.Value is float f => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
        TypedConstantKind.Primitive when constant.Value is double d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "d",
        TypedConstantKind.Primitive when constant.Value is decimal m => m.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m",
        TypedConstantKind.Primitive when constant.Value is not null => Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture)!,
        TypedConstantKind.Enum when constant.Type is not null => $"({TypeName(constant.Type)}){Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture)}",
        _ => "default!"
    };
}
