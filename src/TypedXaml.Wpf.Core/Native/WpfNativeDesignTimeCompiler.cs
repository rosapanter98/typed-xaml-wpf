using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Diagnostics;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Produces in-memory view declarations for native WPF design-time C# compilation.</summary>
/// <remarks>No runtime object graph, constructor, binding implementation, file, or cache is produced.</remarks>
public sealed class WpfNativeDesignTimeCompiler
{
    internal bool ImplicitProperties { get; init; }
    internal bool ImplicitExtensions { get; init; }

    internal const string GeneratorName = "TypedXaml.Wpf.NativeDesignTime";

    /// <summary>Resolves XAML-declared view types and names against the supplied real compilation.</summary>
    /// <remarks>The caller must restrict publication to native C# design-time compilation.</remarks>
    public WpfNativeDesignTimeCompilation Prepare(XamlFileInput input, Compilation compilation,
        GeneratorOptions? options = null, CancellationToken cancellationToken = default,
        ImmutableArray<XamlDocumentModel> contextDocuments = default)
    {
        if (input is null) throw new ArgumentNullException(nameof(input));
        if (compilation is null) throw new ArgumentNullException(nameof(compilation));
        options ??= GeneratorOptions.From(EmptyOptions.Instance, compilation.AssemblyName);
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var profile = WpfFrameworkProfile.Instance;
        var parser = profile.CreateNativeParser(compilation, options);
        var parsed = parser.Parse(input);
        if (options.ImplicitProjectNamespacesEnabled)
            WpfCompactViewClass.AddParserDiagnostics(diagnostics, parsed.Diagnostics, parsed.Document);
        else
            diagnostics.AddRange(parsed.Diagnostics);
        if (parsed.Document is not { IsValid: true, IsClassBacked: true } document ||
            compilation.Language != LanguageNames.CSharp)
        {
            if (options.ImplicitProjectNamespacesEnabled && parsed.Document is { IsValid: true, IsClassBacked: false } unbound &&
                WpfCompactViewClass.Supports(unbound.RootObject))
                diagnostics.Add(WpfCompactViewClass.MissingClass(unbound));
            else
                Report(1, 1, "Native design-time declarations require valid class-backed C# XAML.");
            return Failure();
        }

        var root = document.RootObject;
        if (!IsIdentifier(document.ClassName) ||
            document.ClassNamespace.Split('.').Any(part => part.Length != 0 && !IsIdentifier(part)))
        {
            Report(root.Line, root.Column, "The native design-time view must have an ordinary namespace-qualified class name.");
            return Failure();
        }
        var existing = compilation.GetTypeByMetadataName(document.ClassFullName!);
        if (existing is not null && !SymbolEqualityComparer.Default.Equals(existing.ContainingAssembly, compilation.Assembly))
            existing = null;
        if (existing is not null && (existing.TypeKind != TypeKind.Class || existing.IsStatic ||
                existing.IsRecord || existing.ContainingType is not null || existing.Arity != 0))
        {
            Report(root.Line, root.Column, "Native design-time view declarations do not support nested, generic, static, or record classes.");
            return Failure();
        }
        if (existing is not null && existing.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(cancellationToken) is ClassDeclarationSyntax declaration &&
                !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            Report(root.Line, root.Column, "The XAML view's C# class must be partial.");
            return Failure();
        }

        var classModifier = existing?.DeclaredAccessibility == Accessibility.Internal ? "internal" : "public";
        if (!string.IsNullOrWhiteSpace(document.ClassModifier))
        {
            var authored = XamlAccessibilityModifierSemantics.NormalizeClassModifier(document.ClassModifier);
            if (authored is not ("public" or "internal") ||
                existing is not null && authored != classModifier)
            {
                Report(root.Line, root.Column, "x:ClassModifier must be public or internal and match the existing C# view.");
                return Failure();
            }
            classModifier = authored;
        }

        var documents = contextDocuments.IsDefaultOrEmpty ? ImmutableArray.Create(document) : contextDocuments.Add(document);
        var semanticCompilation = profile.PrepareCompilation(compilation, documents, cancellationToken);
        var context = new BindingContext(document, semanticCompilation,
            XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(semanticCompilation), diagnostics, true, false, false,
            implicitExtensions: ImplicitExtensions);
        var rootType = TypeResolver.ResolveTypeSymbol(root.XmlNamespace, root.XmlTypeName, root.TypeArguments,
            context.WithXmlNamespaces(root.XmlNamespaces));
        if (rootType is null || !IsClosedType(rootType))
        {
            Report(root.Line, root.Column, "Cannot resolve a closed native XAML root type for the design-time view.");
            return Failure();
        }
        if (existing?.BaseType is { SpecialType: not SpecialType.System_Object } &&
            !SymbolEqualityComparer.Default.Equals(semanticCompilation.GetTypeByMetadataName(document.ClassFullName!)?.BaseType, rootType))
        {
            Report(root.Line, root.Column, "The XAML root type does not match the existing C# view base type.");
            return Failure();
        }
        var viewType = semanticCompilation.GetTypeByMetadataName(document.ClassFullName!);
        if (viewType is null)
        {
            Report(root.Line, root.Column, "Cannot resolve the XAML-declared view class for design-time names.");
            return Failure();
        }

        var fields = new List<(string Name, INamedTypeSymbol Type, string Modifier)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Ordinary name discovery needs no binding scope. Auto can depend on
        // an ancestor's model, including a DataContext reset along the way.
        var mayUseGenericChildren = input.Text.IndexOf(":TypeArguments", StringComparison.Ordinal) >= 0;
        Walk(root, context, isRoot: true);
        var emitInitialize = true;
        if (existing is not null)
        {
            foreach (var member in existing.GetMembers("InitializeComponent"))
            {
                if (member is IMethodSymbol method)
                {
                    if (method.Arity != 0 || method.Parameters.Length != 0) continue;
                    if (!method.IsStatic && method.ReturnsVoid && method.MethodKind == MethodKind.Ordinary)
                        emitInitialize = false;
                    else
                        Report(root.Line, root.Column, "Existing InitializeComponent conflicts with the native design-time declaration.");
                }
                else
                    Report(root.Line, root.Column, "Existing InitializeComponent is not an instance method.");
            }
        }
        var emitMain = false;
        if (string.Equals(input.SourceItemGroup, "ApplicationDefinition", StringComparison.OrdinalIgnoreCase) &&
            compilation.Options.OutputKind is OutputKind.WindowsApplication or OutputKind.ConsoleApplication)
        {
            var applicationType = semanticCompilation.GetTypeByMetadataName("System.Windows.Application");
            if (applicationType is null || !TypeMemberFinder.IsSameOrDerivedFrom(rootType, applicationType))
                Report(root.Line, root.Column, "A native ApplicationDefinition must have an Application root type.");
            else if (compilation.GetEntryPoint(cancellationToken) is null)
            {
                emitMain = true;
                if (existing?.GetMembers("Main").Any(member => member is not IMethodSymbol ||
                        member is IMethodSymbol { Arity: 0, Parameters.Length: 0 }) == true)
                    Report(root.Line, root.Column, "Existing Main conflicts with the native design-time entry point.");
            }
        }
        if (HasErrors(diagnostics)) return Failure();

        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable disable");
        builder.AppendLine("#pragma warning disable CS0169, CS0649");
        var namespaceName = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        var indent = namespaceName.Length == 0 ? string.Empty : "    ";
        if (namespaceName.Length != 0)
        {
            builder.AppendLine("namespace " + namespaceName);
            builder.AppendLine("{");
        }
        builder.Append(indent).Append(classModifier).Append(" partial class ")
            .Append(CodeGenUtilities.EscapeIdentifier(document.ClassName));
        if (existing?.BaseType is null or { SpecialType: SpecialType.System_Object })
            builder.Append(" : ").Append(rootType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        builder.AppendLine();
        builder.AppendLine(indent + "{");
        foreach (var field in fields)
            builder.AppendLine(indent + "    " + field.Modifier + " " +
                field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " " +
                CodeGenUtilities.EscapeIdentifier(field.Name) + ";");
        if (emitInitialize)
        {
            builder.AppendLine(indent + "    [global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"" + GeneratorName +
                "\", \"" + typeof(WpfNativeDesignTimeCompiler).Assembly.GetName().Version + "\")]");
            builder.AppendLine(indent + "    public void InitializeComponent()");
            builder.AppendLine(indent + "    {");
            builder.AppendLine(indent + "        throw new global::System.InvalidOperationException(\"This view declaration is for design-time analysis only.\");");
            builder.AppendLine(indent + "    }");
        }
        if (emitMain)
        {
            builder.AppendLine(indent + "    [global::System.STAThreadAttribute]");
            builder.AppendLine(indent + "    public static void Main()");
            builder.AppendLine(indent + "    {");
            builder.AppendLine(indent + "        throw new global::System.InvalidOperationException(\"This entry point is for design-time analysis only.\");");
            builder.AppendLine(indent + "    }");
        }
        builder.AppendLine(indent + "}");
        if (namespaceName.Length != 0) builder.AppendLine("}");
        using var hash = SHA256.Create();
        var identity = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
            document.TargetPath.Replace('\\', '/') + "|" + document.ClassFullName))).Replace("-", "").Substring(0, 24);
        var hint = document.ClassFullName!.Replace('.', '_').Replace('+', '_') + "." + identity + ".native-design-time.g.cs";
        return new WpfNativeDesignTimeCompilation(true, builder.ToString(), hint, diagnostics.ToImmutable());

        void Walk(XamlObjectNode node, BindingContext inherited, bool isRoot = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = inherited.WithXmlNamespaces(node.XmlNamespaces);
            if (node.Condition is not null)
            {
                Report(node.Line, node.Column, "Conditional XAML declarations are not supported by native design-time view declarations.");
                return;
            }
            // Resolve compact declarations to the same WPF namescope as their expanded form.
            // Binding preparation validates directives that cannot themselves declare fields.
            var controlFlow = !isRoot && WpfNativeControlFlow.IsDeclaration(node);
            if (controlFlow)
            {
                // Only a generated control-flow host can declare a view field. Direct Load
                // moves the named element itself into the private template scope.
                if (!WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) || node.XmlTypeName is not ("If" or "For" or "Switch" or "Await" or "Match")) return;
                node = node with
                {
                    XmlNamespace = WpfXmlNamespaces.Presentation,
                    XmlTypeName = node.XmlTypeName == "For" ? "ItemsControl" : "ContentControl"
                };
            }
            else if (!isRoot)
            {
                if (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) && node.XmlTypeName is "Bind" or "When" or "Set" or "Column" or "Case" or "Default") return;
                node = WpfNativeCompactStyles.NormalizeOwner(node, ImplicitProperties);
            }

            var genericChild = mayUseGenericChildren && !isRoot && WpfNativeGenericTypes.HasDirective(node);
            // Expose the authored closed control type. The native build's
            // implementation subclass is not part of a design-time compilation.
            var type = genericChild ? WpfNativeGenericTypes.Resolve(node, current)
                : TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, current);
            // Keep sibling declarations available while the binding analyzer
            // reports TX0249 on the invalid directive.
            if (genericChild && type is null) return;
            if (!isRoot && type is null && ImplicitProperties && node.XmlNamespace == WpfXmlNamespaces.Presentation &&
                node.XmlTypeName is "Column" or "When") return;
            if (type is null || !IsClosedType(type))
            {
                if (HasNameCandidate(node) || node.XmlNamespace != WpfXmlNamespaces.Xaml)
                    Report(node.Line, node.Column, "Cannot resolve a closed XAML type for native design-time declarations.");
                return;
            }
            var named = WpfRuntimeNameSemantics.Resolve(node, type, current);
            if (named.Name is { } name)
            {
                var line = node.NameDeclaration?.Line ?? node.Line;
                var column = node.NameDeclaration?.Column ?? node.Column;
                if (!IsIdentifier(name) || name == document.ClassName)
                    Report(line, column, "The XAML runtime name cannot be represented as a C# view field: '" + name + "'.");
                else if (!seen.Add(name))
                    Report(line, column, "Duplicate native design-time runtime name '" + name + "'.");
                else
                {
                    var fieldType = isRoot ? viewType : type;
                    var modifier = named.FieldModifier ?? "internal";
                    var members = viewType.GetMembers(name);
                    if (members.Length == 0)
                        fields.Add((name, fieldType, modifier));
                    else if (members.Length != 1 || members[0] is not IFieldSymbol field ||
                        field.IsStatic || field.DeclaredAccessibility != FieldAccessibility(modifier) ||
                        !SymbolEqualityComparer.Default.Equals(field.Type, fieldType))
                        Report(line, column, "Existing view member '" + name + "' conflicts with its XAML field declaration.");
                }
            }
            // A template/style's descendants belong to that object's native namescope.
            if (controlFlow || WpfRuntimeNameSemantics.CreatesNameScope(type, semanticCompilation) ||
                semanticCompilation.GetTypeByMetadataName("System.Windows.Style") is { } style &&
                TypeMemberFinder.IsSameOrDerivedFrom(type, style)) return;
            var inheritedScope = current;
            if (mayUseGenericChildren)
            {
                if (WpfDataGridRowType.IsDataGridColumn(type, current))
                    current = current.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
                var scope = WpfSemanticBinder.ResolveObjectScope(node, current, nativeObjectType: type, nativeDesignTime: true,
                    cancellationToken: cancellationToken);
                current = scope.Context;
                inheritedScope = scope.InheritedContext;
            }
            foreach (var argument in named.ConstructorArguments) Walk(argument, current);
            var detail = node.XmlNamespace == WpfXmlNamespaces.Presentation && node.XmlTypeName == "ContentControl" &&
                node.PropertyAssignments.Any(a =>
                    a.PropertyName == "ContentControl.DetailOf" && WpfXmlNamespaces.IsTypedXaml(a.XmlNamespace) ||
                    ImplicitProperties && a.PropertyName == "DetailOf" && a.XmlNamespace.Length == 0);
            if (!detail)
                foreach (var child in named.ChildObjects) Walk(child, current);
            foreach (var property in named.PropertyElements)
            {
                if (property.Condition is not null)
                {
                    Report(property.Line, property.Column, "Conditional property declarations are not supported by native design-time view declarations.");
                    continue;
                }
                var propertyContext = current.WithXmlNamespaces(property.XmlNamespaces);
                if (mayUseGenericChildren)
                {
                    propertyContext = WpfSemanticBinder.ResolvePropertyValueContext(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, propertyContext, inheritedScope.WithXmlNamespaces(property.XmlNamespaces));
                    if (WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace, node.XmlNamespace,
                            type, propertyContext))
                        propertyContext = propertyContext.WithoutCompiledBindings().WithoutElementNames();
                }
                foreach (var value in property.ObjectValues) Walk(value, propertyContext);
            }
        }

        bool HasNameCandidate(XamlObjectNode node) =>
            node.NameDeclaration is not null || node.Name is not null ||
            node.ConstructorArguments.Any(HasNameCandidate) || node.ChildObjects.Any(HasNameCandidate) ||
            node.PropertyElements.Any(property => property.ObjectValues.Any(HasNameCandidate));

        void Report(int line, int column, string message) =>
            diagnostics.Add(new DiagnosticInfo("TX0218", message, input.FilePath, line, column, true));
        WpfNativeDesignTimeCompilation Failure() => new(false, string.Empty, string.Empty, diagnostics.ToImmutable());
    }

    private static bool IsIdentifier(string value)
    {
        var escaped = CodeGenUtilities.EscapeIdentifier(value);
        var token = SyntaxFactory.ParseToken(escaped);
        return token.IsKind(SyntaxKind.IdentifierToken) && token.Text == escaped && token.ValueText == value;
    }

    private static bool IsClosedType(INamedTypeSymbol type) =>
        type.TypeKind != TypeKind.Error && !type.IsUnboundGenericType &&
        !type.TypeArguments.Any(argument => argument.TypeKind == TypeKind.TypeParameter);

    private static Accessibility FieldAccessibility(string modifier) => modifier switch
    {
        "private" => Accessibility.Private,
        "protected" => Accessibility.Protected,
        "public" => Accessibility.Public,
        _ => Accessibility.Internal
    };
    private static bool HasErrors(ImmutableArray<DiagnosticInfo>.Builder diagnostics) =>
        diagnostics.Any(diagnostic => diagnostic.IsError ||
            WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error);

    private sealed class EmptyOptions : AnalyzerConfigOptions
    {
        internal static readonly EmptyOptions Instance = new();
        public override bool TryGetValue(string key, out string value) { value = string.Empty; return false; }
    }
}

/// <summary>The pure, non-runtime output of native WPF design-time declaration preparation.</summary>
/// <param name="Success">Whether all required view declarations were resolved without effective errors.</param>
/// <param name="GeneratedSource">Partial view declarations only; empty on failure.</param>
/// <param name="HintName">A stable source-generator hint name.</param>
/// <param name="Diagnostics">Diagnostics at the original XAML file and declaration locations.</param>
public sealed record WpfNativeDesignTimeCompilation(bool Success, string GeneratedSource,
    string HintName, ImmutableArray<DiagnosticInfo> Diagnostics);
