using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static readonly SymbolDisplayFormat Signature = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static void AddProperty(SourceProductionContext output, Compilation compilation,
        Dictionary<INamedTypeSymbol, Dictionary<string, string>> properties,
        Dictionary<INamedTypeSymbol, HashSet<string>> generatedMembers,
        PropertyDeclarationSyntax syntax, IPropertySymbol symbol, bool hasAcceptedState)
    {
        var owner = symbol.ContainingType;
        if (!PartialOwner(syntax) || !Inherits(owner, compilation.GetTypeByMetadataName("System.Windows.DependencyObject")) ||
            !syntax.Modifiers.Any(SyntaxKind.PartialKeyword) || syntax.Initializer is not null ||
            syntax.AccessorList is not { } list || list.Accessors.Any(accessor => accessor.Body != null || accessor.ExpressionBody != null) ||
            symbol.IsStatic || symbol.IsVirtual || symbol.IsOverride || symbol.IsAbstract || symbol.IsRequired || symbol.ReturnsByRef ||
            symbol.DeclaredAccessibility != Accessibility.Public || symbol.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
            symbol.SetMethod is not { DeclaredAccessibility: Accessibility.Public or Accessibility.Private, IsInitOnly: false } || !ValidType(symbol.Type))
        {
            output.ReportDiagnostic(Diagnostic.Create(Dependency, syntax.Identifier.GetLocation(),
                "Declare a public partial instance property with get; set; or get; private set; on a top-level, non-generic partial DependencyObject class."));
            return;
        }

        var readOnly = symbol.SetMethod.DeclaredAccessibility == Accessibility.Private;
        if (MetadataError(compilation, symbol, readOnly, hasAcceptedState, out var metadata, out var hook) is { } error)
        {
            output.ReportDiagnostic(Diagnostic.Create(Dependency, syntax.Identifier.GetLocation(), error));
            return;
        }

        var name = symbol.Name;
        var setter = readOnly ? "private set" : "set";
        var key = readOnly ? name + "PropertyKey" : name + "Property";
        var members = $$"""
                public partial {{symbol.Type.ToDisplayString(Signature)}} @{{name}}
                {
                    get => ({{symbol.Type.ToDisplayString(Signature)}})GetValue({{name}}Property);
                    {{setter}} => SetValue({{key}}, value);
                }
            """;
        AddMembers(output, properties, generatedMembers, owner, name, symbol.Type, syntax.Identifier.GetLocation(), members + hook,
            attached: false, readOnly: readOnly, metadata: metadata);
    }

    private static void AddAttached(SourceProductionContext output, Compilation compilation,
        Dictionary<INamedTypeSymbol, Dictionary<string, string>> properties,
        Dictionary<INamedTypeSymbol, HashSet<string>> generatedMembers,
        MethodDeclarationSyntax syntax, IMethodSymbol symbol)
    {
        if (!PartialOwner(syntax) || !symbol.IsStatic || !symbol.IsPartialDefinition || symbol.IsGenericMethod ||
            symbol.DeclaredAccessibility != Accessibility.Public || symbol.Parameters.Length != 1 ||
            symbol.Parameters[0].RefKind != RefKind.None || symbol.Parameters[0].IsOptional || symbol.IsExtensionMethod ||
            !SymbolEqualityComparer.Default.Equals(symbol.Parameters[0].Type, compilation.GetTypeByMetadataName("System.Windows.DependencyObject")) ||
            !symbol.Name.StartsWith("Get", StringComparison.Ordinal) || symbol.Name.Length == 3 ||
            !SyntaxFacts.IsValidIdentifier(symbol.Name.Substring(3) + "Property") ||
            symbol.ReturnsByRef || symbol.ReturnsByRefReadonly || symbol.ReturnsVoid || !ValidType(symbol.ReturnType))
        {
            output.ReportDiagnostic(Diagnostic.Create(Attached, syntax.Identifier.GetLocation(),
                "Use public static partial T GetName(DependencyObject target); on a top-level, non-generic partial class."));
            return;
        }

        var name = symbol.Name.Substring(3);
        var target = "@" + symbol.Parameters[0].Name;
        var type = symbol.ReturnType.ToDisplayString(Signature);
        var members = $$"""
                public static partial {{type}} Get{{name}}(global::System.Windows.DependencyObject {{target}})
                    => ({{type}}){{target}}.GetValue({{name}}Property);

                public static void Set{{name}}(global::System.Windows.DependencyObject target, {{type}} value)
                    => target.SetValue({{name}}Property, value);
            """;
        AddMembers(output, properties, generatedMembers, symbol.ContainingType, name, symbol.ReturnType, syntax.Identifier.GetLocation(), members, attached: true);
    }

    private static bool PartialOwner(MemberDeclarationSyntax syntax) =>
        syntax.Parent is ClassDeclarationSyntax owner && owner.TypeParameterList is null &&
        owner.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax &&
        owner.Modifiers.Any(SyntaxKind.PartialKeyword) && !owner.Modifiers.Any(SyntaxKind.FileKeyword);

    private static bool ValidType(ITypeSymbol type) =>
        type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic or TypeKind.Error) && !type.IsRefLikeType;

    private static void AddMembers(SourceProductionContext output, Dictionary<INamedTypeSymbol, Dictionary<string, string>> properties,
        Dictionary<INamedTypeSymbol, HashSet<string>> generatedMembers,
        INamedTypeSymbol owner, string name, ITypeSymbol type, Location location, string accessors, bool attached,
        bool readOnly = false, string metadata = "")
    {
        if (!properties.TryGetValue(owner, out var members)) properties.Add(owner, members = new Dictionary<string, string>());
        if (members.ContainsKey(name) || owner.GetMembers(name + "Property").Length != 0 ||
            readOnly && owner.GetMembers(name + "PropertyKey").Length != 0 ||
            attached && owner.GetMembers("Set" + name).Length != 0)
        {
            output.ReportDiagnostic(Diagnostic.Create(Collision, location,
                $"'{owner.Name}' already declares members for '{name}'. Keep either the generated or the manual registration."));
            return;
        }
        if (!generatedMembers.TryGetValue(owner, out var generated))
            generatedMembers.Add(owner, generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        generated.Add(name + "Property");
        if (readOnly) generated.Add(name + "PropertyKey");
        if (attached) generated.Add("Set" + name);

        var register = attached ? "RegisterAttached" : readOnly ? "RegisterReadOnly" : "Register";
        var registration = $"global::System.Windows.DependencyProperty.{register}(\"{name}\", typeof({TypeName(type)}), typeof({TypeName(owner)}){metadata})";
        var fields = readOnly ? $$"""
                private static readonly global::System.Windows.DependencyPropertyKey {{name}}PropertyKey =
                    {{registration}};
                public static readonly global::System.Windows.DependencyProperty {{name}}Property = {{name}}PropertyKey.DependencyProperty;
            """ : $$"""
                public static readonly global::System.Windows.DependencyProperty {{name}}Property =
                    {{registration}};
            """;
        members.Add(name, $$"""
            {{fields}}

            {{accessors}}
            """);
    }
}
