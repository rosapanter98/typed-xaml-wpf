using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

// The snapshot owns the notification. Its Current value supplies the
// descendant contract, while DataContext itself still reads the parent.
internal static class WpfNativeSnapshotScope
{
    internal static INamedTypeSymbol? Infer(XamlObjectNode node, INamedTypeSymbol? owner, BindingContext context)
    {
        if (context.NativePathQuery?.SupportsEditor310 == false || context.DataType is not { } source ||
            owner is null || !string.IsNullOrWhiteSpace(node.DataType) ||
            WpfBindingSourceContext.IsContentPresenter(owner, context.Compilation)) return null;
        XamlPropertyAssignment? assignment = null;
        foreach (var attr in node.PropertyAssignments)
        {
            if (!WpfSemanticBinder.IsDataContextProperty(attr.PropertyName, attr.XmlNamespace,
                    node.XmlNamespace, owner, context)) continue;
            if (assignment is not null || attr is not { PropertyName: "DataContext", XmlNamespace.Length: 0, IsAttached: false })
                return null;
            assignment = attr;
        }
        if (assignment is null || node.PropertyElements.Any(p => WpfSemanticBinder.IsDataContextProperty(
                p.PropertyName, p.XmlNamespace, node.XmlNamespace, owner, context)) ||
            WpfNativeItemsSourceType.ReadAttributePath(assignment, context, out var stock) is not { } path || stock)
            return null;
        const string suffix = ".Current";
        var feed = path == "Current" ? source : path.EndsWith(suffix, StringComparison.Ordinal)
            ? WpfNativeItemsSourceType.ResolvePath(source, path.Substring(0, path.Length - suffix.Length), false)
            : null;
        return SnapshotItem(feed, context);
    }

    private static INamedTypeSymbol? SnapshotItem(ITypeSymbol? feed, BindingContext context)
    {
        if (feed is not INamedTypeSymbol { IsSealed: true, Arity: 1, Name: "LatestSnapshot",
                ContainingAssembly.Name: "TypedXaml.Wpf.Controls" } snapshot ||
            !SymbolEqualityComparer.Default.Equals(snapshot.OriginalDefinition,
                context.Compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.LatestSnapshot`1")) ||
            !WpfCompiledBinding.IsReadSource(snapshot, requiresNotifications: true, explicitSource: false) ||
            snapshot.TypeArguments[0] is not INamedTypeSymbol { IsReferenceType: true, TypeKind: not TypeKind.Error } item ||
            WpfBindingPathValidator.IsRuntimeShaped(item) ||
            TypeMemberFinder.FindProperty(snapshot, "Current") is not
                { IsStatic: false, GetMethod.DeclaredAccessibility: Accessibility.Public } current ||
            !SymbolEqualityComparer.Default.Equals(current.Type, item)) return null;
        return item;
    }

    // A getter-only auto-property cannot replace its feed. A computed getter
    // or a setter still needs ordinary notification from the view model.
    internal static bool IsFixedFeed(INamedTypeSymbol source, string path, BindingContext context)
    {
        var dot = path.IndexOf('.');
        if (dot <= 0) return false;
        var leaf = path.Substring(dot + 1);
        return (leaf == "Current" || leaf == context.NativePathQuery?.ProbeMember) &&
            context.NativePathQuery?.SupportsEditor310 != false &&
            TypeMemberFinder.FindProperty(source, path.Substring(0, dot)) is
                { IsStatic: false, IsVirtual: false, IsOverride: false, IsAbstract: false, SetMethod: null,
                    GetMethod.DeclaredAccessibility: Accessibility.Public } feed &&
            SnapshotItem(feed.Type, context) is not null && feed.DeclaringSyntaxReferences.Length == 1 &&
            feed.DeclaringSyntaxReferences[0].GetSyntax() is PropertyDeclarationSyntax
                { AccessorList.Accessors.Count: 1 } declaration &&
            declaration.AccessorList!.Accessors[0] is { Body: null, ExpressionBody: null } getter &&
            getter.SemicolonToken.IsKind(SyntaxKind.SemicolonToken);
    }

    // WPF applies OneTime on each new DataContext. Restrict the implicit
    // choice to one display property on a non-notifying snapshot.
    internal static bool IsSnapshotRead(string path, BindingContext context) =>
        context.SnapshotSource && context.DataType is { } item && path.IndexOf('.') < 0 && path.IndexOf('[') < 0 &&
        !WpfCompiledBinding.IsReadSource(item, requiresNotifications: true, explicitSource: false) &&
        (TypeMemberFinder.FindProperty(item, path) is not { } member ||
            member.SetMethod is not { IsInitOnly: false } && !WpfCompiledBinding.HasNativeSignal(item, member, context.Compilation));

    // A stock panel in the view namescope can host a session just like the
    // visual root of a DataTemplate. Never cross a template or a custom control.
    internal static XElement? DirectRoot(XElement element)
    {
        XElement? root = null;
        for (var current = element; current.Parent is not null; current = current.Parent)
        {
            if (current != element || current.Attribute("DataContext") is not null)
            {
                if (current.Name.NamespaceName != WpfXmlNamespaces.Presentation ||
                    current.Name.LocalName is not ("StackPanel" or "Grid" or "DockPanel" or "WrapPanel" or "Border"))
                    return null;
                if (current.Attribute("DataContext") is not null) root ??= current;
            }
        }
        return root;
    }
}
