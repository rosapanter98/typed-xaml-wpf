using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal static class WpfNativeCommandCalls
{
    internal const string BindingKind = "MethodCommand";

    private const string Command = "Command";
    private const string Shape = "Use tx:Call on a WPF event, a button, MenuItem or Hyperlink Command, " +
        "or a KeyBinding or MouseBinding Command in an element's InputBindings.";

    // Only the direct ItemTemplate has a proven owner. Do not carry it through another
    // list, template or a replacement DataContext, even when the new row type is identical.
    internal sealed record ItemScope(XamlObjectNode Template, INamedTypeSymbol? Parent)
    {
        internal bool Contains(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context,
            BindingContext inherited, bool inTemplate)
        {
            if (ReferenceEquals(node, Template)) return context.DataType is not null;
            if (inTemplate || type is null || context.DataType is null ||
                !SymbolEqualityComparer.Default.Equals(context.DataType, inherited.DataType)) return false;
            return !node.PropertyAssignments.Any(a => WpfSemanticBinder.IsDataContextProperty(
                       a.PropertyName, a.XmlNamespace, node.XmlNamespace, type, context)) &&
                   !node.PropertyElements.Any(p => WpfSemanticBinder.IsDataContextProperty(
                       p.PropertyName, p.XmlNamespace, node.XmlNamespace, type, context.WithXmlNamespaces(p.XmlNamespaces)));
        }
    }

    internal static bool TryBind(XamlObjectNode node, INamedTypeSymbol? receiver, XamlPropertyAssignment assignment,
        BindingContext context, bool supportedScope, bool directInputBinding, INamedTypeSymbol? itemParent,
        out ResolvedPropertyAssignment? binding)
    {
        binding = null;
        if (assignment.PropertyName != Command || receiver is null ||
            WpfNativeEventReceiverCollector.FindEvent(receiver, Command) is not null ||
            !WpfNativeEventCalls.IsCall(assignment.Value, context))
            return false;

        // Check the declaring WPF type so derived buttons work but a hidden Command property does not.
        var owner = TypeMemberFinder.FindProperty(receiver, Command)?.ContainingType;
        var ownerNamespace = owner?.Name switch
        {
            "ButtonBase" => "System.Windows.Controls.Primitives",
            "MenuItem" => "System.Windows.Controls",
            "Hyperlink" => "System.Windows.Documents",
            "InputBinding" => "System.Windows.Input",
            _ => null
        };
        if (!supportedScope || owner is null || ownerNamespace is null ||
            !WpfKnownTypeResolver.TryResolve(ownerNamespace, owner.Name, context.Compilation, out var canonical) ||
            !SymbolEqualityComparer.Default.Equals(owner, canonical) ||
            owner.Name == "InputBinding" && (!directInputBinding || !IsStockGesture(receiver, context)) ||
            node is not { Condition: null, FactoryMethod: null, Key: null } || !node.ConstructorArguments.IsDefaultOrEmpty ||
            assignment is not { IsAttached: false, XmlNamespace: "", Condition: null })
        {
            WpfNativeEventCalls.Report(context, assignment, Shape);
            return true;
        }
        if (OwnsInputOption("CommandParameter") || OwnsInputOption("CommandTarget"))
        {
            WpfNativeEventCalls.Report(context, assignment,
                "A tx:Call command takes its arguments from the view model. Remove CommandParameter and CommandTarget.");
            return true;
        }
        binding = BindCall(assignment, context, directInputBinding, itemParent);
        return true;

        bool OwnsInputOption(string member) =>
            node.PropertyAssignments.Any(property => IsInputOption(property.PropertyName, property.XmlNamespace, member, context)) ||
            node.PropertyElements.Any(property => IsInputOption(property.PropertyName, property.XmlNamespace, member,
                context.WithXmlNamespaces(property.XmlNamespaces)));

        bool IsInputOption(string name, string xmlNamespace, string member, BindingContext scope) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, receiver, scope,
                ownerNamespace, owner.Name, member, respectExplicitOwner: true);
    }

    // Attached ICommand targets use the same guards, parent lookup and async
    // command lifetime as Command, but check ownership against the generated property.
    internal static ResolvedPropertyAssignment? BindCall(XamlPropertyAssignment assignment,
        BindingContext context, bool directInputBinding, INamedTypeSymbol? itemParent, string? attachedOwner = null,
        string? rowName = null)
    {
        if (context.DataType is not { IsReferenceType: true } model)
        {
            WpfNativeEventCalls.Report(context, assignment,
                "Declare the command's view-model type with tx:Scope.DataType or x:DataType.");
            return null;
        }
        if (!WpfNativeEventCalls.TryReadOptions(assignment.Value, context, out var source, out var guard))
        {
            WpfNativeEventCalls.Report(context, assignment, "Use tx:Call Method(arguments) with an optional When expression.");
            return null;
        }

        var call = WpfNativeEventCalls.ParseInvocation(context, source);
        var modelName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string? parentName = null;
        if (call is { ContainsDiagnostics: false, Expression: MemberAccessExpressionSyntax
                { Expression: IdentifierNameSyntax { Identifier.ValueText: "Parent" }, Name: IdentifierNameSyntax method } })
        {
            if (itemParent is null)
            {
                WpfNativeEventCalls.Report(context, assignment,
                    "Parent requires an inline ItemTemplate on a typed list such as ItemsControl or ListBox. Keep the item's DataContext on the command source.");
                return null;
            }
            call = call.WithExpression(method);
            parentName = itemParent.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }
        var parameters = modelName + " __context" + (parentName is null ? "" : ", " + parentName + " __parent") +
            (rowName is null ? "" : ", " + rowName + " __item");
        if (!WpfNativeEventCalls.TryValidateInvocation(assignment, context, call, parameters,
                eventOperands: false, out var invocation, out var awaits, out var receiverChecks, out _,
                parentCall: parentName is not null, rowCall: rowName is not null, parentType: itemParent))
            return null;

        // Implicit Binding(".") can retain an Equals-equal row when a container is recycled.
        // Observe the actual dependency property for both the receiver and its guard paths.
        var sourceBinding = directInputBinding ? null : WpfExpressionPaths.SelfSource;
        var inputs = new List<string>
        {
            sourceBinding is null ? "new global::System.Windows.Data.Binding(\".\")"
                : WpfExpressionPaths.EmitDataContextBinding(sourceBinding),
            "new global::System.Windows.Data.Binding { " + WpfExpressionPaths.SelfSource + " }"
        };
        if (parentName is not null)
            inputs.Add(WpfExpressionPaths.EmitDataContextBinding(WpfExpressionPaths.ItemsOwnerSource));
        string? guardExpression = null;
        if (guard is not null)
        {
            if (!WpfNativeEventCalls.TryValidateGuard(assignment, context, guard, modelName, out guardExpression, parentName, rowName))
                return null;
            // A row guard runs against the clicked item. It never enables or disables the list.
            if (rowName is null)
            {
                if (!WpfExpressionBinding.TryBindCommandGuard(assignment, context, guard,
                        parentName is null ? null : itemParent, sourceBinding, out var observers))
                    return null;
                inputs.AddRange(observers);
            }
        }

        const string args = "(__context, __parent) => ";
        var property = attachedOwner is null ? Command : assignment.PropertyName.Substring(assignment.PropertyName.IndexOf('.') + 1);
        var receiverPrelude = receiverChecks.IsDefaultOrEmpty ? "" : string.Join(" ", receiverChecks) + " ";
        var body = (rowName is null ? "" : "var __item = (" + rowName + ")__parent; ") + receiverPrelude;
        if (rowName is not null)
            guardExpression = "__parent is " + rowName + " __item" +
                (guardExpression is null ? "" : " && (" + guardExpression + ")");
        var sync = awaits ? "null" : args + "{ " + body + invocation + "; }";
        var asynchronous = awaits ? "async " + args + "{ " + body + "await " + invocation + "; }" : "null";
        var condition = guardExpression is null ? "null" : args + "(" + guardExpression + ")";
        var expression = "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            "Converter = new " + WpfNativeCommandEmitter.ConverterName + "<" + modelName + ", " + (parentName ?? "object") + ">(" +
            sync + ", " + asynchronous + ", " + condition + ", " + (parentName is null ? "false" : "true") +
            (attachedOwner is null ? "" : ", " + attachedOwner + "." + property + "Property") + "), " +
            "Bindings = { " + string.Join(", ", inputs) + " } }";
        return new ResolvedPropertyAssignment(property, expression, null, null, assignment.Line, assignment.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: BindingKind));
    }

    private static bool IsStockGesture(INamedTypeSymbol type, BindingContext context) =>
        type.Name is "KeyBinding" or "MouseBinding" &&
        WpfKnownTypeResolver.TryResolve("System.Windows.Input", type.Name, context.Compilation, out var known) &&
        SymbolEqualityComparer.Default.Equals(type, known);

    internal static bool IsCollection(XamlObjectNode host, INamedTypeSymbol? hostType, XamlPropertyElement property,
        BindingContext context) =>
        host is { Condition: null, FactoryMethod: null } && host.ConstructorArguments.IsDefaultOrEmpty &&
        property.Condition is null &&
        (IsInputBindings(host, hostType, property, context, "UIElement") ||
         IsInputBindings(host, hostType, property, context, "ContentElement"));

    private static bool IsInputBindings(XamlObjectNode host, INamedTypeSymbol? hostType, XamlPropertyElement property,
        BindingContext context, string owner) =>
        WpfNativeMarkupRewriter.IsCanonicalProperty(property.PropertyName, property.XmlNamespace, host.XmlNamespace,
            hostType, context, "System.Windows", owner, "InputBindings", respectExplicitOwner: true);
}
