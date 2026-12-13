using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Resolved receiver evidence for one surviving ordinary authored event attribute.</summary>
public sealed record WpfNativeEventReceiver(string ReceiverType, string ReceiverAssemblyIdentity,
    string EventName, string EventDeclaringType, string EventDeclaringAssemblyIdentity,
    string DelegateType, string DelegateAssemblyIdentity, string Handler, int OriginalLine, int OriginalColumn);

internal sealed class WpfNativeEventReceiverCollector
{
    private readonly XDocument document;
    private readonly Dictionary<(int Line, int Column), XElement[]> elements;
    private readonly Dictionary<(int Line, int Column), XAttribute[]> attributes;
    private readonly HashSet<(int Line, int Column)> modeledLocations;
    private readonly List<Candidate> candidates = new();

    internal WpfNativeEventReceiverCollector(XamlDocumentModel model, XDocument document)
    {
        this.document = document;
        elements = document.Root!.DescendantsAndSelf().GroupBy(Location)
            .ToDictionary(group => group.Key, group => group.ToArray());
        attributes = document.Root.DescendantsAndSelf().Attributes().Where(attribute => !attribute.IsNamespaceDeclaration)
            .GroupBy(Location).ToDictionary(group => group.Key, group => group.ToArray());
        modeledLocations = new HashSet<(int Line, int Column)>(Objects(model.RootObject)
            .GroupBy(node => (node.Line, node.Column)).Where(group => group.Count() == 1).Select(group => group.Key));
    }

    internal void Collect(XamlObjectNode node, INamedTypeSymbol? receiver, BindingContext context,
        CancellationToken cancellationToken)
    {
        if (node.Line <= 0 || node.Column <= 0 || receiver is null || receiver.TypeKind != TypeKind.Class || receiver.IsGenericType || receiver.IsStatic
            || !modeledLocations.Contains((node.Line, node.Column))
            || !elements.TryGetValue((node.Line, node.Column), out var owners) || owners.Length != 1
            || owners[0].Name.LocalName != node.XmlTypeName) return;
        var caller = (ISymbol?)(context.Document.ClassFullName is { } name
            ? context.Compilation.GetTypeByMetadataName(name) : null) ?? context.Compilation.Assembly;
        if (!context.Compilation.IsSymbolAccessibleWithin(receiver, caller)) return;
        foreach (var assignment in node.PropertyAssignments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (assignment.Line <= 0 || assignment.Column <= 0 || assignment.IsAttached || assignment.Condition is not null || !SimpleIdentifier(assignment.PropertyName)
                || !SimpleIdentifier(assignment.Value)
                || !attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1) continue;
            var attribute = matches[0];
            if (!ReferenceEquals(attribute.Parent, owners[0]) || attribute.Name.NamespaceName.Length != 0
                || attribute.Name.LocalName != assignment.PropertyName || attribute.Value != assignment.Value) continue;
            var member = FindEvent(receiver, assignment.PropertyName);
            var add = member?.AddMethod;
            if (member is null || member.IsStatic || member.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateType
                || add is null || add.IsStatic || add.Parameters.Length != 1 || add.Parameters[0].RefKind != RefKind.None
                || !SymbolEqualityComparer.Default.Equals(add.Parameters[0].Type, delegateType)
                || !context.Compilation.IsSymbolAccessibleWithin(member, caller, receiver)
                || !context.Compilation.IsSymbolAccessibleWithin(add, caller, receiver)) continue;
            var descriptor = new WpfNativeEventReceiver(receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                receiver.ContainingAssembly.Identity.ToString(), member.Name,
                member.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                member.ContainingAssembly.Identity.ToString(), delegateType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                delegateType.ContainingAssembly.Identity.ToString(), assignment.Value, assignment.Line, assignment.Column);
            candidates.Add(new Candidate(attribute, owners[0], attribute.Name, attribute.Value, descriptor));
        }
    }

    internal ImmutableArray<WpfNativeEventReceiver> Surviving() => candidates
        .Where(candidate => ReferenceEquals(candidate.Attribute.Document, document)
            && ReferenceEquals(candidate.Attribute.Parent, candidate.Owner)
            && candidate.Attribute.Name == candidate.Name && candidate.Attribute.Value == candidate.Value)
        .Select(candidate => candidate.Descriptor).OrderBy(descriptor => descriptor.OriginalLine)
        .ThenBy(descriptor => descriptor.OriginalColumn).ToImmutableArray();

    // The line mapper can only match a cast with receiver evidence, the root
    // ("this"), or an x:Name field. Keep ambiguous attributes and missing
    // handlers eligible for diagnostics even if no event symbol was proved.
    internal bool MayMapDirectHook(INamedTypeSymbol? rootType)
    {
        var root = document.Root!;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element != root && element.Attribute(XName.Get("Name", WpfXmlNamespaces.Xaml)) is null) continue;
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None ||
                    !SimpleIdentifier(attribute.Name.LocalName) || !SimpleIdentifier(attribute.Value)) continue;
                if (element != root || rootType is null ||
                    FindMember(rootType, attribute.Name.LocalName) is not IPropertySymbol) return true;
            }
        }
        return false;
    }

    internal static IEventSymbol? FindEvent(INamedTypeSymbol receiver, string name) =>
        FindMember(receiver, name) as IEventSymbol;

    private static ISymbol? FindMember(INamedTypeSymbol receiver, string name)
    {
        for (var current = receiver; current is not null; current = current.BaseType)
        {
            var members = current.GetMembers(name);
            if (members.IsEmpty) continue;
            // A nearer non-event or ambiguous declaration hides any base event.
            return members.Length == 1 ? members[0] : null;
        }
        return null;
    }

    private static bool SimpleIdentifier(string value) => value.Length != 0 && value[0] != '@'
        && value.IndexOf('\\') < 0 && SyntaxFacts.IsValidIdentifier(value);

    private static (int Line, int Column) Location(XObject item) => item is IXmlLineInfo location && location.HasLineInfo()
        ? (location.LineNumber, location.LinePosition) : (0, 0);

    private static IEnumerable<XamlObjectNode> Objects(XamlObjectNode node)
    {
        yield return node;
        foreach (var child in node.ConstructorArguments.Concat(node.ChildObjects)
                     .Concat(node.PropertyElements.SelectMany(property => property.ObjectValues)))
            foreach (var descendant in Objects(child)) yield return descendant;
    }

    private sealed record Candidate(XAttribute Attribute, XElement Owner, XName Name, string Value,
        WpfNativeEventReceiver Descriptor);
}
