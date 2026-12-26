using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeResourceLookup
{
    internal void ValidateKeys(CancellationToken cancellationToken)
    {
        new ResourceKeyAudit(this, cancellationToken).Run();
        foreach (var diagnostic in WpfNativeThemeParity.Analyze(
            documents, referencedResources, context.Compilation, resourceConstants, cancellationToken))
            context.Diagnostics.Add(diagnostic);
    }

    private sealed class ResourceKeyAudit(WpfNativeResourceLookup lookup, CancellationToken cancellationToken)
    {
        private static readonly Dictionary<string, DictionaryKey> EmptyKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<DictionaryScope, Dictionary<string, DictionaryKey>> completed = new();
        private readonly HashSet<DictionaryScope> active = new();
        private readonly HashSet<DiagnosticInfo> reported = new();

        internal void Run()
        {
            foreach (var document in lookup.documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (document.IsValid) Visit(document, document.RootObject);
            }
        }

        private void Visit(XamlDocumentModel document, XamlObjectNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Condition is not null) return;
            var type = lookup.ResolveType(node);
            switch (lookup.GetDictionaryKind(type))
            {
                case DictionaryKind.Stock when IsPlainDictionary(document, node):
                    ReadDictionary(new DictionaryScope(document, node, null), out _);
                    break;
                case DictionaryKind.None when type is not null && node.FactoryMethod is null:
                    ValidateOwnerResources(document, node, type);
                    break;
            }

            foreach (var child in node.ChildObjects) Visit(document, child);
            foreach (var child in node.ConstructorArguments) Visit(document, child);
            foreach (var property in node.PropertyElements)
            {
                if (property.Condition is not null) continue;
                foreach (var child in property.ObjectValues) Visit(document, child);
            }
        }

        private void ValidateOwnerResources(XamlDocumentModel document, XamlObjectNode node, INamedTypeSymbol type)
        {
            if (node.PropertyAssignments.Any(value => lookup.IsResources(node, type, value.PropertyName,
                    value.XmlNamespace, node.XmlNamespaces)))
                return;
            var resources = node.PropertyElements.Where(value => lookup.IsResources(node, type, value.PropertyName,
                value.XmlNamespace, value.XmlNamespaces)).ToArray();
            if (resources.Length != 1 || resources[0].Condition is not null) return;
            var entries = resources[0].ObjectValues;
            // When a Resources property contains explicit duplicate keys, its object
            // values are dictionary entries. A sole value may instead supply the
            // complete dictionary and is visited separately.
            if (entries.Length > 1) ReadLocalKeys(document, null, entries);
        }

        private Dictionary<string, DictionaryKey> ReadDictionary(DictionaryScope scope, out bool encounteredCycle)
        {
            cancellationToken.ThrowIfCancellationRequested();
            encounteredCycle = false;
            if (completed.TryGetValue(scope, out var cached)) return cached;
            if (!IsPlainDictionary(scope.Document, scope.Node) || !lookup.IsResourceDictionary(scope.Node) ||
                !lookup.TryGetDictionaryLinks(scope.Node, out var merged, out var source))
                return EmptyKeys;
            if (!active.Add(scope))
            {
                encounteredCycle = true;
                return EmptyKeys;
            }
            try
            {
                var inherited = EmptyKeys;
                if (source is not null)
                {
                    // A Source wrapper cannot also supply primary entries.
                    if (!scope.Node.ChildObjects.IsEmpty ||
                        !lookup.TryResolveDictionary(scope.Document, scope.AssemblyName, source, out var target, out var targetAssembly) ||
                        !IsPlainDictionary(target, target.RootObject))
                        return EmptyKeys;
                    inherited = ReadDictionary(new DictionaryScope(target, target.RootObject, targetAssembly), out encounteredCycle);
                }

                var keys = inherited;
                if (source is null || !merged.IsEmpty)
                {
                    keys = new Dictionary<string, DictionaryKey>(StringComparer.Ordinal);
                    // Appended merges follow the sourced merges, but the sourced primary remains local.
                    foreach (var key in inherited)
                        if (!key.Value.IsPrimary) keys.Add(key.Key, key.Value);
                    foreach (var child in merged)
                    {
                        var childKeys = ReadDictionary(new DictionaryScope(scope.Document, child, scope.AssemblyName), out var childCycle);
                        encounteredCycle |= childCycle;
                        OverlayKeys(scope, child, keys, childKeys);
                    }

                    var primary = source is null ? ReadLocalKeys(scope.Document, scope.AssemblyName, scope.Node.ChildObjects) :
                        inherited.Where(key => key.Value.IsPrimary)
                            .Select(key => new KeyValuePair<string, KeyDeclaration>(key.Key, key.Value.Declaration));
                    foreach (var local in primary)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (keys.TryGetValue(local.Key, out var shadowed))
                            ReportShadow(scope, source is null ? local.Value.Entry : scope.Node, local.Key,
                                local.Value, shadowed.Declaration, localOverride: true);
                        keys[local.Key] = new DictionaryKey(local.Value, IsPrimary: true);
                    }
                }
                // A cached graph summary must be independent of its caller's active
                // traversal. An edge cut because of a cycle depends on that caller.
                if (!encounteredCycle) completed.Add(scope, keys);
                return keys;
            }
            finally
            {
                active.Remove(scope);
            }
        }

        private Dictionary<string, KeyDeclaration> ReadLocalKeys(XamlDocumentModel document, string? assemblyName,
            ImmutableArray<XamlObjectNode> entries)
        {
            var keys = new Dictionary<string, KeyDeclaration>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Condition is not null || entry.Key is not { } raw ||
                    lookup.ReadStringKey(raw, entry.XmlNamespaces, assemblyName).Text is not { } key)
                    continue;

                var declaration = new KeyDeclaration(document, entry, assemblyName);
                if (keys.TryGetValue(key, out var first))
                {
                    if (assemblyName is null)
                        Report("TX0232", document, entry, "Duplicate resource key '" + OnOneLine(key) +
                            "' in one dictionary. The first declaration is " + DisplayLocation(first) + ".", isError: true);
                }
                else
                    keys.Add(key, declaration);
            }
            return keys;
        }

        private void OverlayKeys(DictionaryScope scope, XamlObjectNode merge, Dictionary<string, DictionaryKey> accumulated,
            Dictionary<string, DictionaryKey> incoming)
        {
            foreach (var entry in incoming)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (accumulated.TryGetValue(entry.Key, out var previous))
                    ReportShadow(scope, merge, entry.Key, entry.Value.Declaration, previous.Declaration, localOverride: false);
                accumulated[entry.Key] = new DictionaryKey(entry.Value.Declaration, IsPrimary: false);
            }
        }

        private void ReportShadow(DictionaryScope scope, XamlObjectNode location, string key, KeyDeclaration nearer,
            KeyDeclaration farther, bool localOverride)
        {
            // The same source may be reached through multiple branches. That is
            // one declaration even though WPF loads each branch independently.
            if (scope.AssemblyName is not null || nearer == farther) return;
            var precedence = localOverride ? "Local entries take precedence over merged dictionaries." :
                "WPF checks merged dictionaries in reverse order.";
            Report("TX0231", scope.Document, location, "Resource key '" + OnOneLine(key) +
                "' is declared in both " + DisplayLocation(nearer) + " and " + DisplayLocation(farther) +
                ". " + precedence, isError: false);
        }

        private void Report(string id, XamlDocumentModel document, XamlObjectNode node, string message, bool isError)
        {
            var diagnostic = new DiagnosticInfo(id, message, document.FilePath, node.Line, node.Column, isError);
            if (reported.Add(diagnostic)) lookup.context.Diagnostics.Add(diagnostic);
        }

        private static bool IsPlainDictionary(XamlDocumentModel document, XamlObjectNode node) =>
            node.Condition is null && node.FactoryMethod is null && node.ConstructorArguments.IsEmpty &&
            (!ReferenceEquals(document.RootObject, node) || !document.IsClassBacked);

        private static string DisplayLocation(KeyDeclaration declaration) =>
            declaration.AssemblyName is { } assembly
                ? "'" + OnOneLine(assembly + ";component/" + declaration.Document.TargetPath) + "'"
                : "'" + OnOneLine(declaration.Document.FilePath) + "' (line " +
                    declaration.Entry.Line.ToString(CultureInfo.InvariantCulture) + ")";

        private static string OnOneLine(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");

        private readonly record struct DictionaryScope(XamlDocumentModel Document, XamlObjectNode Node, string? AssemblyName);
        private readonly record struct KeyDeclaration(XamlDocumentModel Document, XamlObjectNode Entry, string? AssemblyName);
        private readonly record struct DictionaryKey(KeyDeclaration Declaration, bool IsPrimary);
    }
}
