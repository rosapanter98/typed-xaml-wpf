using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

// Resolve bindings against the actual constructed type. WPF gets a concrete
// public subclass because compiled XAML supports x:TypeArguments only at the root.
internal sealed class WpfNativeGenericTypes
{
    private const string GeneratedNamespace = "TypedXaml.Wpf.Generated";
    private static readonly XName Directive = XName.Get("TypeArguments", WpfXmlNamespaces.TypedXaml);
    private readonly Dictionary<(int Line, int Column), XAttribute> pending = new();
    private readonly List<(XAttribute Attribute, string Name)> sites = new();
    private readonly SortedDictionary<string, string> bases = new(StringComparer.Ordinal);

    internal WpfNativeGenericTypes(XElement root, ImmutableHashSet<string> ignored, XamlDocumentModel document,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics, CancellationToken cancellationToken)
    {
        if (ignored.Contains(WpfXmlNamespaces.TypedXaml)) return;
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attribute = element.Attribute(Directive);
            if (attribute is null && element.Name != Directive) continue;
            if (element.AncestorsAndSelf().Any(e => e.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
                ignored.Contains(e.Name.NamespaceName))) continue;
            var location = (IXmlLineInfo?)attribute ?? element;
            string? error = null;
            if (!document.IsClassBacked) error = "tx:TypeArguments requires a class-backed WPF page.";
            else if (element == root) error = "Use x:TypeArguments on a generic root. tx:TypeArguments is for child controls.";
            else if (attribute is null || element.Name.LocalName.Contains("."))
                error = "Apply tx:TypeArguments as an attribute on the child control.";
            else if (element.Attribute(XName.Get("TypeArguments", WpfXmlNamespaces.Xaml)) is not null)
                error = "A child control cannot combine x:TypeArguments and tx:TypeArguments.";
            else pending.Add((location.LineNumber, location.LinePosition), attribute);
            if (error is not null)
                diagnostics.Add(new DiagnosticInfo("TX0249", error, document.FilePath, location.LineNumber, location.LinePosition, true));
        }
    }

    internal INamedTypeSymbol? Bind(XamlObjectNode node, XamlPropertyAssignment assignment, BindingContext context,
        WpfNativeResourceLookup? resources)
    {
        if (context.NativePathQuery?.SupportsEditor310 == false) return null;
        if (context.NativePathQuery?.ProbeMember is { } probe && assignment.Value.Contains(probe))
            WpfGenericTypeCompletion.Collect(node, assignment.Value, context);
        var position = (assignment.Line, assignment.Column);
        if (!pending.TryGetValue(position, out var attribute)) return null;
        pending.Remove(position);
        var before = context.Diagnostics.Count;
        var type = Resolve(node, assignment, context, out var error, validateSource: true, resources);
        if (type is null)
        {
            if (context.Diagnostics.Skip(before).Any(issue => issue.Id == "TX0215")) return null;
            var diagnostic = new DiagnosticInfo("TX0249", error ?? "Cannot determine the generic type arguments.",
                context.Document.FilePath, assignment.Line, assignment.Column, true);
            context.Diagnostics.Add(diagnostic);
            context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, new TextSpan(0, assignment.Value.Length));
            return null;
        }
        context.NativePathQuery?.RecordGenericType?.Invoke(assignment.Line, assignment.Column, type);
        WpfNativeGenericInference.Validate(node, type, context, resources);
        if (context.NativePathQuery is not null) return type;

        var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        // A referenced library can use the same control as the app. WPF emits
        // public field types using the wrapper name, so scope it to the output assembly.
        var identity = context.Compilation.AssemblyName + "|" + typeName;
        using var hash = SHA256.Create();
        var name = "__WXSG_Generic_" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity)))
            .Replace("-", "").Substring(0, 24);
        bases[name] = typeName;
        sites.Add((attribute, name));
        return type;
    }

    internal string Apply(XElement root, IEnumerable<string> globals, BindingContext context, CancellationToken cancellationToken)
    {
        foreach (var position in pending.Keys)
            context.Diagnostics.Add(new DiagnosticInfo("TX0249", "tx:TypeArguments requires a supported child control.",
                context.Document.FilePath, position.Line, position.Column, true));
        if (bases.Count == 0) return string.Empty;
        var generatedXml = (XNamespace)("clr-namespace:" + GeneratedNamespace);
        root.SetAttributeValue(XNamespace.Xmlns + WpfNativeBindingCompiler.FindUnusedPrefix(root, globals), generatedXml.NamespaceName);
        foreach (var (attribute, name) in sites)
        {
            var element = attribute.Parent!;
            var owner = element.Name.LocalName + ".";
            foreach (var property in element.Elements())
                if (property.Name.Namespace == element.Name.Namespace && property.Name.LocalName.StartsWith(owner, StringComparison.Ordinal))
                    property.Name = generatedXml + (name + property.Name.LocalName.Substring(owner.Length - 1));
            element.Name = generatedXml + name;
            attribute.Remove();
        }

        // Repeated declarations across pages intentionally have the same base
        // and no members. The compiler merges them into one CLR type per closed control.
        var source = new StringBuilder().AppendLine().Append("namespace ").AppendLine(GeneratedNamespace).AppendLine("{");
        var locations = new List<(int Start, string Name)>();
        foreach (var entry in bases)
        {
            locations.Add((source.Length, entry.Key));
            source.Append("    public sealed partial class ").Append(entry.Key).Append(" : ").Append(entry.Value).AppendLine(" { }");
        }
        var text = source.AppendLine("}").ToString();
        // Roslyn is authoritative for complex substituted constraints, type
        // ambiguity and base-constructor errors. Validate all wrappers in one tree.
        var options = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var tree = CSharpSyntaxTree.ParseText(text, options, cancellationToken: cancellationToken);
        var model = context.Compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
        foreach (var diagnostic in model.GetDiagnostics(cancellationToken: cancellationToken))
        {
            if (diagnostic.Severity != DiagnosticSeverity.Error) continue;
            var (_, name) = locations.LastOrDefault(item => item.Start <= diagnostic.Location.SourceSpan.Start);
            var site = name is null ? sites[0] : sites.First(s => s.Name == name);
            var position = (IXmlLineInfo)site.Attribute;
            context.Diagnostics.Add(new DiagnosticInfo("TX0249", $"Cannot construct '{bases[site.Name]}'. {diagnostic.GetMessage()}",
                context.Document.FilePath, position.LineNumber, position.LinePosition, true));
        }
        return text;
    }

    internal static bool IsDirective(XamlPropertyAssignment assignment) =>
        assignment.PropertyName == "TypeArguments" && assignment.XmlNamespace == WpfXmlNamespaces.TypedXaml;

    internal static bool HasDirective(XamlObjectNode node) => node.PropertyAssignments.Any(IsDirective);

    internal static INamedTypeSymbol? Resolve(XamlObjectNode node, BindingContext context) =>
        node.PropertyAssignments.FirstOrDefault(IsDirective) is { } assignment
            ? Resolve(node, assignment, context, out _) : null;

    private static INamedTypeSymbol? Resolve(XamlObjectNode node, XamlPropertyAssignment assignment,
        BindingContext context, out string? error, bool validateSource = false, WpfNativeResourceLookup? resources = null)
    {
        error = "Use tx:TypeArguments on an unconditional child control with a parameterless constructor.";
        if (assignment.Condition is not null || node.Condition is not null || node.FactoryMethod is not null ||
            !node.ConstructorArguments.IsDefaultOrEmpty || !node.TypeArguments.IsDefaultOrEmpty)
            return null;

        var tokens = assignment.Value.Split(',').Select(token => token.Trim()).ToArray();
        if (tokens.Any(string.IsNullOrEmpty))
        {
            error = "Specify a type name for each generic parameter, for example tx:TypeArguments=\"local:Customer\".";
            return null;
        }
        var metadataName = TypeResolver.AppendGenericArity(node.XmlTypeName, tokens.Length);
        var definition = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, metadataName, ImmutableArray<string>.Empty, context);
        if (definition is null || definition.Arity != tokens.Length)
        {
            error = $"Cannot resolve a generic '{node.XmlTypeName}' with {tokens.Length} type argument(s) in '{node.XmlNamespace}'.";
            return null;
        }
        INamedTypeSymbol? type;
        if (tokens.Length == 1 && tokens[0] == "Auto")
        {
            if (!WpfNativeGenericInference.TryInfer(node, definition, context, out type, out error, validateSource, resources) || type is null)
                return null;
        }
        else
        {
            var arguments = new ITypeSymbol[tokens.Length];
            for (var i = 0; i < tokens.Length; i++)
            {
                if (TypeResolver.ResolveTypeToken(tokens[i], context) is not { } argument)
                {
                    error = $"Cannot resolve type argument '{tokens[i]}'. Use a type name in scope, for example 'local:Customer'.";
                    return null;
                }
                arguments[i] = argument;
            }
            type = definition.Construct(arguments);
        }
        error = ValidationError(type, context);
        return error is null ? type : null;
    }

    internal static bool CanConstruct(INamedTypeSymbol definition, Compilation compilation) =>
        definition is { TypeKind: TypeKind.Class, IsAbstract: false, IsSealed: false, Arity: > 0,
            DeclaredAccessibility: Accessibility.Public, ContainingType: null } &&
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var element) &&
        element is not null && TypeMemberFinder.IsSameOrDerivedFrom(definition, element) &&
        definition.InstanceConstructors.Any(ctor => ctor.Parameters.Length == 0 &&
            ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal);

    internal static string? ValidationError(INamedTypeSymbol type, BindingContext context)
    {
        if (!CanConstruct(type, context.Compilation))
            return $"'{type.Name}' must be a public, non-abstract, unsealed FrameworkElement with a public or protected parameterless constructor.";
        for (var i = 0; i < type.Arity; i++)
        {
            var argument = type.TypeArguments[i];
            var parameter = type.TypeParameters[i];
            if (!IsPublicArgument(argument))
                return $"'{argument}' must be a public, closed type usable as a generic argument.";
            if (parameter.HasReferenceTypeConstraint && !argument.IsReferenceType ||
                parameter.HasValueTypeConstraint && (!argument.IsValueType || argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T) ||
                parameter.HasUnmanagedTypeConstraint && !argument.IsUnmanagedType ||
                parameter.HasConstructorConstraint && !argument.IsValueType &&
                (argument is not INamedTypeSymbol { IsAbstract: false } named ||
                    !named.InstanceConstructors.Any(ctor => ctor.Parameters.Length == 0 && ctor.DeclaredAccessibility == Accessibility.Public)))
                return $"'{argument}' does not satisfy the constraints on '{parameter.Name}' of '{type.Name}'.";

            foreach (var constraint in parameter.ConstraintTypes)
            {
                var required = Substitute(constraint);
                var conversion = context.Compilation.ClassifyConversion(argument, required);
                if (!conversion.IsIdentity && !conversion.IsBoxing && !(conversion.IsReference && conversion.IsImplicit))
                    return $"'{argument}' must satisfy the '{required}' constraint on '{parameter.Name}' of '{type.Name}'.";
            }
        }
        return null;

        ITypeSymbol Substitute(ITypeSymbol constraint)
        {
            switch (constraint)
            {
                case ITypeParameterSymbol parameter when SymbolEqualityComparer.Default.Equals(parameter.ContainingType, type.OriginalDefinition):
                    return type.TypeArguments[parameter.Ordinal];
                case INamedTypeSymbol named:
                {
                    var target = named.ConstructedFrom;
                    if (named.ContainingType is { } containing && Substitute(containing) is INamedTypeSymbol substitutedParent &&
                        !SymbolEqualityComparer.Default.Equals(substitutedParent, containing))
                    {
                        var nested = substitutedParent.GetTypeMembers(named.Name, named.Arity).FirstOrDefault();
                        if (nested is not null) target = nested;
                    }
                    return target.Arity > 0
                        ? target.Construct(named.TypeArguments.Select(Substitute).ToArray())
                        : target;
                }
                case IArrayTypeSymbol array:
                    return context.Compilation.CreateArrayTypeSymbol(Substitute(array.ElementType), array.Rank);
                default:
                    return constraint;
            }
        }
    }

    private static bool IsPublicArgument(ITypeSymbol symbol) => symbol switch
    {
        IArrayTypeSymbol array => IsPublicArgument(array.ElementType),
        INamedTypeSymbol { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsRefLikeType: false,
            IsUnboundGenericType: false, TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_Void } type =>
            (type.ContainingType is null || IsPublicArgument(type.ContainingType)) && type.TypeArguments.All(IsPublicArgument),
        _ => false
    };
}
