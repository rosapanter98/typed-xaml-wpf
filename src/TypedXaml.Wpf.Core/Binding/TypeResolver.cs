using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace TypedXaml.Wpf.Core.Binding;

internal static class TypeResolver
{
    // A missing metadata type is a stable result for an immutable compilation too.
    // Exact compilation identity keeps pre/post-generator and edited inputs separate.
    private static readonly ConditionalWeakTable<Compilation, MetadataTypeCache> MetadataTypes = new();

    private sealed class MetadataTypeCache
    {
        private readonly ConcurrentDictionary<string, INamedTypeSymbol?> types = new(StringComparer.Ordinal);
        private readonly Func<string, INamedTypeSymbol?> lookup;

        internal MetadataTypeCache(Compilation compilation) => lookup = compilation.GetTypeByMetadataName;

        internal INamedTypeSymbol? Resolve(string metadataName) => types.GetOrAdd(metadataName, lookup);
    }

    private static readonly ConditionalWeakTable<Compilation, NativeDefinitionCache> NativeDefinitions = new();

    private sealed class NativeDefinitionCache
    {
        private readonly Compilation compilation;
        private readonly ConcurrentDictionary<(XmlnsDefinitionCacheEntry Map, string Uri, string Name), INamedTypeSymbol?> types = new();
        private readonly Func<(XmlnsDefinitionCacheEntry Map, string Uri, string Name), INamedTypeSymbol?> lookup;

        internal NativeDefinitionCache(Compilation compilation) { this.compilation = compilation; lookup = Lookup; }
        internal INamedTypeSymbol? Resolve(XmlnsDefinitionCacheEntry map, string uri, string name) =>
            types.GetOrAdd((map, uri, name), lookup);
        private INamedTypeSymbol? Lookup((XmlnsDefinitionCacheEntry Map, string Uri, string Name) key) =>
            ResolveDefinition(key.Uri, key.Name, compilation, key.Map);
    }

    internal static INamedTypeSymbol? ResolveTypeSymbol(
        string xmlNamespace,
        string xmlTypeName,
        ImmutableArray<string> typeArguments,
        BindingContext context) =>
        ResolveTypeSymbol(xmlNamespace, xmlTypeName, typeArguments, context, out _);

    internal static INamedTypeSymbol? ResolveTypeSymbolInMap(
        string xmlNamespace,
        string xmlTypeName,
        ImmutableArray<string> typeArguments,
        BindingContext context,
        XmlnsDefinitionCacheEntry map) =>
        ResolveTypeSymbol(xmlNamespace, xmlTypeName, typeArguments, context, out _, map);

    internal static INamedTypeSymbol? ResolveTypeSymbol(
        string xmlNamespace,
        string xmlTypeName,
        ImmutableArray<string> typeArguments,
        BindingContext context,
        out string? unresolvedTypeArgument,
        XmlnsDefinitionCacheEntry? map = null)
    {
        unresolvedTypeArgument = null;
        map ??= context.XmlnsMap;
        var genericArity = typeArguments.IsDefaultOrEmpty ? (int?)null : typeArguments.Length;
        var metadataTypeName = AppendGenericArity(xmlTypeName, genericArity);
        var symbol = map.ReferencesOnly
            ? NativeDefinitions.GetValue(context.Compilation, static c => new NativeDefinitionCache(c)).Resolve(map, xmlNamespace, metadataTypeName)
            : ResolveDefinition(xmlNamespace, metadataTypeName, context.Compilation, map);

        if (symbol is null)
        {
            return null;
        }

        if (typeArguments.IsDefaultOrEmpty)
        {
            return symbol;
        }

        var resolvedTypeArguments = new List<ITypeSymbol>(typeArguments.Length);
        foreach (var typeArgument in typeArguments)
        {
            var resolvedTypeArgument = ResolveTypeToken(typeArgument, context);
            if (resolvedTypeArgument is null)
            {
                unresolvedTypeArgument = typeArgument;
                return null;
            }

            resolvedTypeArguments.Add(resolvedTypeArgument);
        }

        if (symbol.TypeParameters.Length == resolvedTypeArguments.Count)
        {
            return symbol.Construct(resolvedTypeArguments.ToArray());
        }

        if (symbol.OriginalDefinition.TypeParameters.Length == resolvedTypeArguments.Count)
        {
            return symbol.OriginalDefinition.Construct(resolvedTypeArguments.ToArray());
        }

        return symbol;
    }

    internal static INamedTypeSymbol? ResolveDefinition(string xmlNamespace, string metadataTypeName,
        Compilation compilation, XmlnsDefinitionCacheEntry map)
    {
        INamedTypeSymbol? symbol;
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly))
        {
            if (WpfKnownTypeResolver.TryResolve(clrNamespace, metadataTypeName, compilation, out symbol)) return symbol;
            return map.ReferencesOnly
                ? ResolveReferenceClrType(clrNamespace, metadataTypeName, assembly, compilation, map, out _)
                : ResolveClrNamespaceType(clrNamespace, metadataTypeName, assembly, compilation);
        }
        if (!map.TryGetNamespaces(xmlNamespace, out var mappings)) return null;
        if (WpfKnownTypeResolver.TryResolve(mappings, metadataTypeName, compilation, out symbol)) return symbol;

        symbol = null;
        foreach (var mapping in mappings)
        {
            if (!map.ReferencesOnly)
            {
                // Preserve the full semantic policy and its unqualified metadata
                // memoization. Native visibility must not change that policy.
                symbol = ResolveClrNamespaceType(mapping.ClrNamespace, metadataTypeName, mapping.AssemblyName, compilation);
                if (symbol is not null) return symbol;
                continue;
            }
            var candidate = ResolveReferenceClrType(mapping.ClrNamespace, metadataTypeName,
                mapping.AssemblyName ?? mapping.DeclaringAssemblyName, compilation, map, out var ambiguous);
            if (ambiguous) return null;
            if (candidate is null) continue;
            // WPF's reference registration order need not match Roslyn's. Multiple
            // distinct candidates cannot prove equivalence; require qualification.
            if (symbol is not null && !SymbolEqualityComparer.Default.Equals(symbol, candidate)) return null;
            symbol = candidate;
        }
        return symbol;
    }

    private static INamedTypeSymbol? ResolveReferenceClrType(string clrNamespace, string metadataTypeName,
        string? assemblyName, Compilation compilation, XmlnsDefinitionCacheEntry map, out bool ambiguous)
    {
        ambiguous = false;
        var metadataName = string.IsNullOrEmpty(clrNamespace) ? metadataTypeName : clrNamespace + "." + metadataTypeName;
        INamedTypeSymbol? result = null;
        foreach (var assembly in map.EnumerateAssemblies(compilation))
        {
            if (!string.IsNullOrWhiteSpace(assemblyName) &&
                !string.Equals(assembly.Name, assemblyName, StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
            if (candidate is null) continue;
            if (result is not null && !SymbolEqualityComparer.Default.Equals(result, candidate))
            { ambiguous = true; return null; }
            result = candidate;
        }
        return result;
    }

    internal static ITypeSymbol? ResolveTypeToken(string typeToken, BindingContext context)
    {
        var trimmedToken = XamlTypeTokenSemantics.TrimGlobalQualifier(typeToken.Trim());
        if (trimmedToken.Length == 0)
        {
            return null;
        }

        // Prefix-qualified XML type token (for example "local:MyType").
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(trimmedToken, ':', out var prefix, out var xmlTypeName) &&
            context.XmlNamespaces.TryGetValue(prefix, out var prefixXmlNamespace))
        {
            return ResolveTypeSymbol(prefixXmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
        }

        // Default XML namespace lookup. For unqualified XAML names (e.g. "Path") this
        // must run BEFORE GetTypeByMetadataName, otherwise tokens like "Path" can match
        // System.IO.Path or other unrelated BCL types via the global namespace and
        // shadow the WPF presentation namespace registration (System.Windows.Shapes.Path).
        if (context.XmlNamespaces.TryGetValue(string.Empty, out var defaultXmlNamespace))
        {
            var defaultResolved = ResolveTypeSymbol(defaultXmlNamespace, trimmedToken, ImmutableArray<string>.Empty, context);
            if (defaultResolved is not null)
            {
                return defaultResolved;
            }
        }

        // CLR metadata token (for example "System.String").
        var metadataSymbol = context.Compilation.GetTypeByMetadataName(trimmedToken);
        if (metadataSymbol is not null)
        {
            return metadataSymbol;
        }

        return null;
    }

    internal static INamedTypeSymbol? ResolveClrNamespaceType(
        string clrNamespace,
        string metadataTypeName,
        string? assemblySimpleName,
        Compilation compilation)
    {
        var metadataName = string.IsNullOrEmpty(clrNamespace) ? metadataTypeName : clrNamespace + "." + metadataTypeName;

        if (!string.IsNullOrWhiteSpace(assemblySimpleName))
        {
            foreach (var assembly in XmlnsDefinitionCache.EnumerateAssemblies(compilation))
            {
                if (!string.Equals(assembly.Identity.Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Facade assemblies such as mscorlib forward core types on modern .NET.
                var assemblyType = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
                if (assemblyType is not null)
                {
                    return assemblyType;
                }
            }

            return null;
        }

        return MetadataTypes.GetValue(compilation, static c => new MetadataTypeCache(c)).Resolve(metadataName);
    }

    internal static INamedTypeSymbol? ResolveOwnerQualifiedTypeSymbol(
        string ownerToken,
        string? explicitXmlNamespace,
        string? ownerObjectXmlNamespace,
        BindingContext context) =>
        ResolveOwnerQualifiedTypeSymbolWithNamespace(ownerToken, explicitXmlNamespace, ownerObjectXmlNamespace,
            context, out _, out _);

    // Native projection needs the authored owner's winning namespace as well as
    // its symbol. Keep the ordinary binder's lexical fallback policy in one place.
    internal static INamedTypeSymbol? ResolveOwnerQualifiedTypeSymbolWithNamespace(
        string ownerToken,
        string? explicitXmlNamespace,
        string? ownerObjectXmlNamespace,
        BindingContext context,
        out string xmlNamespace,
        out string xmlTypeName)
    {
        xmlNamespace = string.Empty;
        xmlTypeName = ownerToken;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(ownerToken, ':', out var prefix, out var localName) &&
            context.XmlNamespaces.TryGetValue(prefix, out var prefixXmlNamespace))
        {
            xmlNamespace = prefixXmlNamespace;
            xmlTypeName = localName;
            return ResolveTypeSymbol(xmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
        }

        if (!string.IsNullOrWhiteSpace(explicitXmlNamespace))
        {
            var resolved = ResolveTypeSymbol(explicitXmlNamespace!, xmlTypeName, ImmutableArray<string>.Empty, context);
            if (resolved is not null)
            {
                xmlNamespace = explicitXmlNamespace!;
                return resolved;
            }
        }

        if (context.XmlNamespaces.TryGetValue(string.Empty, out var defaultXmlNamespace))
        {
            var resolved = ResolveTypeSymbol(defaultXmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
            if (resolved is not null)
            {
                xmlNamespace = defaultXmlNamespace;
                return resolved;
            }
        }

        if (!string.IsNullOrWhiteSpace(ownerObjectXmlNamespace))
        {
            xmlNamespace = ownerObjectXmlNamespace!;
            return ResolveTypeSymbol(xmlNamespace, xmlTypeName, ImmutableArray<string>.Empty, context);
        }

        return null;
    }

    internal static ITypeSymbol? ResolveAttachedPropertyType(INamedTypeSymbol ownerType, string propertyName, BindingContext context)
    {
        foreach (var lookupType in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(ownerType))
        {
            foreach (var method in lookupType.GetMembers("Set" + propertyName).OfType<IMethodSymbol>())
            {
                if (method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Parameters.Length == 2)
                {
                    return method.Parameters[1].Type;
                }
            }

            foreach (var method in lookupType.GetMembers("Get" + propertyName).OfType<IMethodSymbol>())
            {
                if (method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Parameters.Length == 1)
                {
                    return method.ReturnType;
                }
            }

            var staticProperty = lookupType.GetMembers(propertyName)
                .OfType<IPropertySymbol>()
                .FirstOrDefault(property => property.IsStatic && property.DeclaredAccessibility == Accessibility.Public);
            if (staticProperty is not null)
            {
                return staticProperty.Type;
            }

            var propertyField = lookupType.GetMembers(propertyName + "Property")
                .OfType<IFieldSymbol>()
                .FirstOrDefault(field => field.IsStatic && field.DeclaredAccessibility == Accessibility.Public);
            if (propertyField is not null)
            {
                if (propertyField.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) != "global::System.Windows.DependencyProperty")
                {
                    return propertyField.Type;
                }

                var reflectedType = ResolveAttachedPropertyTypeFromRuntime(ownerType, propertyName, context);
                if (reflectedType is not null)
                {
                    return reflectedType;
                }
            }
        }

        return null;
    }

    internal static ITypeSymbol? ResolveAttachedPropertyTypeFromRuntime(
        INamedTypeSymbol ownerType,
        string propertyName,
        BindingContext context)
    {
        var runtimeType = ResolveRuntimeType(ownerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        if (runtimeType is null)
        {
            return null;
        }

        var flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        foreach (var current in EnumerateRuntimeMemberLookupTypes(runtimeType))
        {
            var setter = current.GetMethod("Set" + propertyName, flags);
            var setterParameters = setter?.GetParameters();
            if (setterParameters is not null && setterParameters.Length >= 2)
            {
                return ResolveRuntimeTypeSymbol(setterParameters[1].ParameterType, context);
            }

            var getter = current.GetMethod("Get" + propertyName, flags);
            if (getter is not null)
            {
                return ResolveRuntimeTypeSymbol(getter.ReturnType, context);
            }

            var staticProperty = current.GetProperty(propertyName, flags);
            if (staticProperty is not null)
            {
                return ResolveRuntimeTypeSymbol(staticProperty.PropertyType, context);
            }
        }

        return null;
    }

    internal static Type? ResolveRuntimeType(string metadataName)
    {
        if (string.IsNullOrWhiteSpace(metadataName))
        {
            return null;
        }

        var normalizedName = metadataName.Replace("global::", string.Empty);
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        foreach (var assembly in assemblies)
        {
            var direct = assembly.GetType(normalizedName, throwOnError: false);
            if (direct is not null)
            {
                return direct;
            }
        }

        // Exact qualified-name lookups above already searched these assemblies.
        // A qualified name cannot match Type.Name in the short-name fallback.
        // Avoid enumerating every type for WPF types absent from the compiler host.
        if (normalizedName.IndexOf('.') >= 0)
        {
            return null;
        }

        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException rtl)
            {
                types = rtl.Types;
            }

            foreach (var candidate in types)
            {
                if (candidate is null)
                {
                    continue;
                }

                if (string.Equals(candidate.FullName, normalizedName, StringComparison.Ordinal) ||
                    string.Equals(candidate.Name, normalizedName, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    internal static ITypeSymbol? ResolveRuntimeTypeSymbol(Type runtimeType, BindingContext context)
    {
        if (runtimeType == typeof(bool))
        {
            return context.Compilation.GetSpecialType(SpecialType.System_Boolean);
        }

        if (runtimeType == typeof(int))
        {
            return context.Compilation.GetSpecialType(SpecialType.System_Int32);
        }

        if (runtimeType == typeof(double))
        {
            return context.Compilation.GetSpecialType(SpecialType.System_Double);
        }

        if (runtimeType == typeof(string))
        {
            return context.Compilation.GetSpecialType(SpecialType.System_String);
        }

        var metadataName = runtimeType.FullName?.Replace('+', '.') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(metadataName))
        {
            return null;
        }

        return context.Compilation.GetTypeByMetadataName(metadataName);
    }

    internal static IEnumerable<Type> EnumerateRuntimeMemberLookupTypes(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    internal static string AppendGenericArity(string xmlTypeName, int? genericArity)
    {
        if (genericArity is null || genericArity.Value <= 0)
        {
            return xmlTypeName;
        }

        return xmlTypeName + "`" + genericArity.Value.ToString(CultureInfo.InvariantCulture);
    }
}
