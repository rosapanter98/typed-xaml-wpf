using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeShortcutCalls
{
    internal const string BindingKind = "ShortcutCommand";

    private const string Command = "Command";
    private const string Shape = "Use tx:Call on a direct event or on the Command attribute of a stock KeyBinding in an eager element's InputBindings.";

    internal static bool TryBind(XamlObjectNode node, INamedTypeSymbol? receiver, XamlPropertyAssignment assignment,
        BindingContext context, bool supportedScope, out ResolvedPropertyAssignment? binding)
    {
        binding = null;
        if (!WpfNativeEventCalls.IsCall(assignment.Value, context) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Input", "KeyBinding", context.Compilation, out var keyBinding) ||
            keyBinding is null || !SymbolEqualityComparer.Default.Equals(receiver, keyBinding))
            return false;

        if (!supportedScope || node is not { Condition: null, FactoryMethod: null, Key: null } ||
            !node.ConstructorArguments.IsDefaultOrEmpty ||
            assignment is not { IsAttached: false, XmlNamespace: "", Condition: null, PropertyName: Command })
        {
            WpfNativeEventCalls.Report(context, assignment, Shape);
            return true;
        }
        if (OwnsInputOption("CommandParameter") || OwnsInputOption("CommandTarget"))
        {
            WpfNativeEventCalls.Report(context, assignment,
                "A KeyBinding using tx:Call takes its arguments from the view model. Remove CommandParameter and CommandTarget.");
            return true;
        }
        if (context.DataType is not { IsReferenceType: true } model)
        {
            WpfNativeEventCalls.Report(context, assignment,
                "Declare the view-model type with x:DataType or tx:Scope.DataType on the InputBindings owner before using tx:Call.");
            return true;
        }
        if (!WpfNativeEventCalls.TryReadOptions(assignment.Value, out var source, out var guard))
        {
            WpfNativeEventCalls.Report(context, assignment, "Use tx:Call Method(arguments) with an optional When expression.");
            return true;
        }

        var modelName = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (!WpfNativeEventCalls.TryValidateInvocation(assignment, context, source,
                modelName + " __context", eventOperands: false, out var invocation, out var awaits))
            return true;

        var inputs = new List<string>
        {
            "new global::System.Windows.Data.Binding(\".\")",
            "new global::System.Windows.Data.Binding { RelativeSource = global::System.Windows.Data.RelativeSource.Self }"
        };
        string? guardExpression = null;
        if (guard is not null)
        {
            if (!WpfNativeEventCalls.TryValidateGuard(assignment, context, guard, modelName, out guardExpression))
                return true;
            if (!WpfExpressionBinding.TryBindShortcutGuard(assignment, context, guard, out var observers))
                return true;
            inputs.AddRange(observers);
        }

        var sync = awaits ? "null" : "__context => { " + invocation + "; }";
        var asynchronous = awaits ? "async __context => { await " + invocation + "; }" : "null";
        var condition = guardExpression is null ? "null" : "__context => (" + guardExpression + ")";
        var expression = "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            "Converter = new __WXSG_ShortcutCommandConverter<" + modelName + ">(" + sync + ", " + asynchronous + ", " + condition + "), " +
            "Bindings = { " + string.Join(", ", inputs) + " } }";
        binding = new ResolvedPropertyAssignment(Command, expression, null, null, assignment.Line, assignment.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: BindingKind));
        return true;

        bool OwnsInputOption(string member) =>
            node.PropertyAssignments.Any(property => IsInputOption(property.PropertyName, property.XmlNamespace, member, context)) ||
            node.PropertyElements.Any(property => IsInputOption(property.PropertyName, property.XmlNamespace, member,
                context.WithXmlNamespaces(property.XmlNamespaces)));

        bool IsInputOption(string name, string xmlNamespace, string member, BindingContext scope) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, keyBinding, scope,
                "System.Windows.Input", "InputBinding", member, respectExplicitOwner: true);
    }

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
