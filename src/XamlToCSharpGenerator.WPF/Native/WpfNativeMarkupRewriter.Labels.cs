using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    // Resolve against the page's lexical namescope, then leave access-key routing
    // and forward references to WPF's ordinary Label.Target binding.
    internal string? RewriteLabelTarget(XamlObjectNode node, INamedTypeSymbol? receiver,
        XamlPropertyAssignment assignment, BindingContext context, bool deferred)
    {
        if (deferred || assignment.Condition is not null || !context.NativeElementNamesAllowed ||
            !IsTarget("Target", "", context))
            return Fail("requires a WPF Label in the namescope of a class-backed view.");

        if (node.PropertyAssignments.Any(p => IsTarget(p.PropertyName, p.XmlNamespace, context)) ||
            node.PropertyElements.Any(p => IsTarget(p.PropertyName, p.XmlNamespace, context.WithXmlNamespaces(p.XmlNamespaces))))
            return Fail("already sets Label.Target. Specify the target only once.");

        var name = assignment.Value.Trim();
        if (!SyntaxFacts.IsValidIdentifier(name))
            return Fail("requires a single literal element name.");
        if (context.NativePathQuery is { ProbeMember: { } marker } query && name == marker &&
            context.NativeElementNames is { } scope &&
            WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", context.Compilation, out var ui) && ui is not null)
        {
            foreach (var candidate in scope.Names)
                if (candidate.StartsWith(query.Prefix, System.StringComparison.OrdinalIgnoreCase) &&
                    SyntaxFacts.IsValidIdentifier(candidate) &&
                    WpfElementSource.Resolve(candidate, context, out _) is { } control &&
                    TypeMemberFinder.IsSameOrDerivedFrom(control, ui))
                    query.Members!.Add(candidate);
            return null;
        }
        var target = WpfElementSource.Resolve(name, context, out var error);
        if (target is null) return Fail(error!);
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", context.Compilation, out var element) ||
            element is null || !TypeMemberFinder.IsSameOrDerivedFrom(target, element))
            return Fail("requires a UIElement target. '" + name + "' is not a UIElement.");

        QueuePropertyAttribute(assignment, context, "Target");
        var prefix = context.XmlNamespaces.TryGetValue(string.Empty, out var defaultNamespace) &&
            defaultNamespace == WpfXmlNamespaces.Presentation ? string.Empty : Qualify(WpfXmlNamespaces.Presentation) + ":";
        return "{" + prefix + "Binding ElementName=" + name + "}";

        bool IsTarget(string member, string xmlNamespace, BindingContext scope) =>
            IsCanonicalProperty(member, xmlNamespace, node.XmlNamespace, receiver, scope,
                "System.Windows.Controls", "Label", "Target", respectExplicitOwner: true);

        string? Fail(string reason)
        {
            Report(context, assignment.Line, assignment.Column, "tx:Label.For " + reason);
            return null;
        }
    }
}
