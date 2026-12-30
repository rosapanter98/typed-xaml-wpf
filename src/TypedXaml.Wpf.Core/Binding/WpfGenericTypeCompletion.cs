using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace TypedXaml.Wpf.Core.Binding;

internal static class WpfGenericTypeCompletion
{
    internal static Func<WpfCompiledBinding.BoundValueType, bool>? Filter(INamedTypeSymbol owner,
        string name, ITypeSymbol? registeredTarget, BindingContext context, bool requiresNotifications)
    {
        if (TypeMemberFinder.FindProperty(owner, name) is not { } property ||
            WpfBindingTargetCompatibility.HasConverter(property)) return null;
        var argument = owner.TypeArguments[0];
        var collection = name == "ItemsSource" && property.ContainingType.ToDisplayString() == "System.Windows.Controls.ItemsControl" ||
            TypeMemberFinder.FindProperty(owner.OriginalDefinition, name) is { } original &&
            WpfNativeGenericInference.IsCollectionOf(original.Type, owner.TypeParameters[0]);
        if (!collection && !SymbolEqualityComparer.Default.Equals(registeredTarget, argument)) return null;

        return candidate =>
        {
            if (WpfBindingTargetCompatibility.HasConverter(candidate.Property) ||
                WpfBindingTargetCompatibility.HasRuntimeConversion(candidate.Type) ||
                !WpfValidationTargetTypes.TryMap(argument, context.Compilation, candidate.Compilation, out var expected) ||
                WpfBindingTargetCompatibility.HasRuntimeConversion(expected)) return true;
            if (collection)
            {
                if (WpfNativeItemsSourceType.GetItemType(candidate.Type, candidate.Compilation) is { } item)
                    return !WpfNativeGenericInference.Disjoint(item, expected, candidate.Compilation);
                if (candidate.Type.TypeKind is TypeKind.Interface or TypeKind.Dynamic ||
                    candidate.Type.SpecialType == SpecialType.System_Object) return true;
            }
            else if (!WpfBindingTargetCompatibility.Disjoint(candidate.Type, expected, candidate.Compilation)) return true;
            // An intermediate receiver need not have the final type. Retain paths
            // through readable models, including deeper chains and cycles.
            return HasPath(candidate, requiresNotifications, value => collection
                ? WpfNativeItemsSourceType.GetItemType(value, candidate.Compilation) is { } row &&
                    !WpfNativeGenericInference.Disjoint(row, expected, candidate.Compilation)
                : candidate.Compilation.ClassifyConversion(value, expected).IsImplicit);
        };
    }

    internal static bool HasPath(WpfCompiledBinding.BoundValueType candidate, bool requiresNotifications,
        Func<ITypeSymbol, bool> compatible) =>
        candidate.Type is INamedTypeSymbol receiver && WpfCompiledBinding.IsReadSource(receiver, requiresNotifications, false) &&
        TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver).Any(type => type.GetMembers().OfType<IPropertySymbol>()
            .Any(p => WpfCompiledBinding.IsSupportedPathProperty(p, false) && (compatible(p.Type) ||
                p.Type is INamedTypeSymbol next && WpfCompiledBinding.IsReadSource(next, requiresNotifications, false))));

    // A partially typed directive may not parse yet. Resolve the tag using its actual
    // lexical namespace and check whether any arity could be used as a control.
    internal static bool HasGenericControl(string xmlNamespace, string name, Compilation compilation)
    {
        var map = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        return Namespaces(xmlNamespace, compilation, map).Any(ns => ns.GetTypeMembers(name).Any(candidate =>
            candidate.Arity != 0 && WpfNativeGenericTypes.CanConstruct(candidate, compilation) &&
            SymbolEqualityComparer.Default.Equals(candidate,
                TypeResolver.ResolveDefinition(xmlNamespace, candidate.MetadataName, compilation, map))));
    }

    // Value completion runs during the normal editor probe, after the compiler has
    // resolved the enclosing template scope and any local prefix shadowing.
    internal static void Collect(XamlObjectNode node, string value, BindingContext context)
    {
        if (context.NativePathQuery is not { ProbeMember: { } marker, Members: { } members } query) return;
        var tokens = value.Split(',');
        var active = Array.FindIndex(tokens, token => token.Contains(marker));
        if (active < 0) return;
        var definition = TypeResolver.ResolveTypeSymbol(node.XmlNamespace,
            TypeResolver.AppendGenericArity(node.XmlTypeName, tokens.Length), ImmutableArray<string>.Empty, context);
        if (definition is null || definition.Arity != tokens.Length ||
            !WpfNativeGenericTypes.CanConstruct(definition, context.Compilation)) return;

        var token = tokens[active].Trim();
        if (token == marker)
        {
            if (tokens.Length == 1 && "Auto".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                WpfNativeGenericInference.TryInfer(node, definition, context, out var inferred, out _) &&
                inferred is not null && WpfNativeGenericTypes.ValidationError(inferred, context) is null)
                members.Add("Auto");
            return;
        }

        var colon = token.IndexOf(':');
        if (colon <= 0 || token.Substring(colon + 1) != marker ||
            !context.XmlNamespaces.TryGetValue(token.Substring(0, colon), out var xmlNamespace)) return;
        var arguments = new ITypeSymbol[tokens.Length];
        var supplied = tokens.Length == 1 && WpfNativeGenericInference.TryInfer(node, definition, context, out var inferredControl, out _)
            ? inferredControl?.TypeArguments[0] : null;
        for (var i = 0; i < tokens.Length; i++)
        {
            if (i == active) continue;
            if (TypeResolver.ResolveTypeToken(tokens[i], context) is not { } argument) return;
            arguments[i] = argument;
        }
        foreach (var ns in Namespaces(xmlNamespace, context.Compilation, context.XmlnsMap))
        foreach (var candidate in ns.GetTypeMembers())
        {
            if (candidate.Arity != 0 || candidate.DeclaredAccessibility != Accessibility.Public ||
                !candidate.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) ||
                supplied is not null && WpfNativeGenericInference.Disjoint(supplied, candidate, context.Compilation) ||
                !SymbolEqualityComparer.Default.Equals(candidate,
                    TypeResolver.ResolveTypeSymbol(xmlNamespace, candidate.Name, ImmutableArray<string>.Empty, context))) continue;
            arguments[active] = candidate;
            if (WpfNativeGenericTypes.ValidationError(definition.Construct(arguments), context) is null)
                members.Add(candidate.Name);
        }
    }

    private static IEnumerable<INamespaceSymbol> Namespaces(string xmlNamespace, Compilation compilation,
        XmlnsDefinitionCacheEntry map)
    {
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out _))
        {
            if (Find(clrNamespace) is { } direct) yield return direct;
        }
        else if (map.TryGetNamespaces(xmlNamespace, out var mappings))
        {
            foreach (var name in mappings.Select(m => m.ClrNamespace).Distinct(StringComparer.Ordinal))
                if (Find(name) is { } mapped) yield return mapped;
        }

        INamespaceSymbol? Find(string name)
        {
            var scope = compilation.GlobalNamespace;
            if (name.Length == 0) return scope;
            foreach (var part in name.Split('.'))
            {
                if (scope.GetMembers(part).OfType<INamespaceSymbol>().FirstOrDefault() is not { } next) return null;
                scope = next;
            }
            return scope;
        }
    }
}
