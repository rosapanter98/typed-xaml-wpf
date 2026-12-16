using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfKnownTypeResolver
{
    private static readonly ConditionalWeakTable<Compilation, KnownTypes> Types = new();

    // DatePicker is a PresentationFramework control outside the BAML known-type
    // table. Verify its identity without changing ordinary XML namespace lookup.
    internal static bool TryResolveControl(string clrNamespace, string name, Compilation compilation,
        out INamedTypeSymbol? symbol)
    {
        if (name != "DatePicker" || clrNamespace != "System.Windows.Controls")
            return TryResolve(clrNamespace, name, compilation, out symbol);

        symbol = null;
        if (!TryResolve("System.Windows", "FrameworkElement", compilation, out var element) || element is null)
            return false;
        const string metadataName = "System.Windows.Controls.DatePicker";
        var assembly = element.ContainingAssembly;
        symbol = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
        return symbol is not null;
    }

    internal static bool TryResolve(
        string clrNamespace, string metadataTypeName, Compilation compilation, out INamedTypeSymbol? symbol)
    {
        symbol = null;
        if (!WpfKnownTypeCatalog.Entries.TryGetValue(metadataTypeName, out var known) ||
            !string.Equals(clrNamespace, known.ClrNamespace, StringComparison.Ordinal))
        {
            return false;
        }

        return Types.GetValue(compilation, static c => new KnownTypes(c)).TryResolve(metadataTypeName, out symbol);
    }

    internal static bool TryResolve(
        IReadOnlyList<XmlnsDefinitionMapping> mappings, string metadataTypeName, Compilation compilation,
        out INamedTypeSymbol? symbol)
    {
        symbol = null;
        if (!WpfKnownTypeCatalog.Entries.TryGetValue(metadataTypeName, out var known))
        {
            return false;
        }

        // WPF's markup compiler checks all mapped namespaces for a BAML known type
        // before ordinary reflection lookup. Its known pass compares namespace and
        // name, deliberately omitting the mapping's assembly under PBTCOMPILER.
        foreach (var mapping in mappings)
        {
            if (string.Equals(mapping.ClrNamespace, known.ClrNamespace, StringComparison.Ordinal))
            {
                return Types.GetValue(compilation, static c => new KnownTypes(c)).TryResolve(metadataTypeName, out symbol);
            }
        }

        return false;
    }

    // An ambiguous canonical type must not fall through to a custom mapping.
    private readonly struct Resolution
    {
        internal Resolution(INamedTypeSymbol? symbol, bool ambiguous = false)
        {
            Symbol = symbol;
            Ambiguous = ambiguous;
        }

        internal INamedTypeSymbol? Symbol { get; }
        internal bool Ambiguous { get; }
    }

    private sealed class KnownTypes
    {
        private readonly Compilation compilation;
        private readonly ConcurrentDictionary<string, Resolution> types = new(StringComparer.Ordinal);
        private readonly Func<string, Resolution> lookup;

        internal KnownTypes(Compilation compilation)
        {
            this.compilation = compilation;
            lookup = Lookup;
        }

        internal bool TryResolve(string shortName, out INamedTypeSymbol? symbol)
        {
            var resolution = types.GetOrAdd(shortName, lookup);
            symbol = resolution.Symbol;
            return symbol is not null || resolution.Ambiguous;
        }

        private Resolution Lookup(string shortName)
        {
            var known = WpfKnownTypeCatalog.Entries[shortName];
            var metadataName = known.ClrNamespace + "." + shortName;
            if (known.AssemblyBucket == "PresentationBuildTasks")
            {
                // These ten table entries belong to the stock markup compiler,
                // not an application's target references. Never load BuildTasks.
                return default;
            }

            if (known.AssemblyBucket == "CoreLibrary")
            {
                var coreType = compilation.GetSpecialType(SpecialType.System_Object);
                return new Resolution(coreType.TypeKind == TypeKind.Error ? null : Find(coreType.ContainingAssembly, metadataName));
            }

            INamedTypeSymbol? result = null;
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                if (!MatchesAssembly(known.AssemblyBucket, assembly.Identity.Name))
                {
                    continue;
                }

                var candidate = Find(assembly, metadataName);
                if (candidate is null)
                {
                    continue;
                }

                // Facades may forward to the same symbol. Distinct definitions
                // are ambiguous; reference order must not choose a new identity.
                if (result is not null && !SymbolEqualityComparer.Default.Equals(result, candidate))
                {
                    return new Resolution(null, ambiguous: true);
                }

                result = candidate;
            }

            return new Resolution(result);
        }

        private static INamedTypeSymbol? Find(IAssemblySymbol assembly, string metadataName) =>
            assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);

        private static bool MatchesAssembly(string bucket, string name)
        {
            // typeof-backed BCL entries live in System on .NET Framework, and
            // in split reference assemblies or their facades on modern .NET.
            // Search canonical target references per type; UriTypeConverter and
            // Uri need not have the same declaring assembly. Extern aliases do
            // not change identity and are intentionally included in this scan.
            if (bucket == "SystemComponentModel" || bucket == "SystemUri")
            {
                return name.Equals("System", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("System.ComponentModel.TypeConverter", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("System.ComponentModel", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("System.Private.Uri", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("netstandard", StringComparison.OrdinalIgnoreCase);
            }

            return name.Equals(bucket, StringComparison.OrdinalIgnoreCase);
        }
    }
}
