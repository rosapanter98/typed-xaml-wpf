using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal static bool OwnsSummaryItems(string property) => property.Substring(property.LastIndexOf('.') + 1) is
        "Items" or "ItemsSource" or "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath" or "ItemStringFormat";

    private void RewriteFormNavigation(XamlObjectNode node, XamlPropertyAssignment assignment, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        void Fail(string reason) => Report(context, assignment.Line, assignment.Column, "tx:" + assignment.PropertyName + " " + reason);
        var name = assignment.Value.Trim();
        var summary = assignment.PropertyName == "Form.ValidationSummary";
        bool IsControlsForm(Microsoft.CodeAnalysis.INamedTypeSymbol type) =>
            !summary && type.Name == "Form" && type.ContainingAssembly.Name == "TypedXaml.Wpf.Controls" &&
            type.ToDisplayString() == "TypedXaml.Wpf.Controls.Form";
        if (context.NativePathQuery is { ProbeMember: { } marker } query && name == marker &&
            context.NativeElementNames is { } scope)
        {
            foreach (var candidate in scope.Names)
                if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                    SyntaxFacts.IsValidIdentifier(candidate) &&
                    WpfElementSource.Resolve(candidate, context, out _) is { } control &&
                    (WpfExpressionBinding.IsFormContainer(control, context.Compilation) || IsControlsForm(control)))
                    query.Members!.Add(candidate);
            return;
        }

        if (!SyntaxFacts.IsValidIdentifier(name) || WpfElementSource.Resolve(name, context, out _) is not { } form ||
            !(WpfExpressionBinding.IsFormContainer(form, context.Compilation) || IsControlsForm(form)))
        {
            Fail(summary ? "requires the name of a Panel, Border or GroupBox in the same page." :
                "requires the name of a Panel, Border, GroupBox or TypedXaml.Wpf.Controls.Form in the same page.");
            return;
        }

        if (IsControlsForm(form)) behaviors |= WpfControlBehavior.ControlsFormFocus;
        if (summary && (node.ChildObjects.Length != 0 || !string.IsNullOrWhiteSpace(node.TextContent) ||
            node.PropertyAssignments.Any(p => OwnsSummaryItems(p.PropertyName)) || node.PropertyElements.Any(p => OwnsSummaryItems(p.PropertyName))))
        {
            Fail("provides its own buttons. Omit items, ItemsSource and item templates or display settings.");
            return;
        }

        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        var property = summary ? "ValidationSummary" : "FocusFirstError";
        behaviors |= summary ? WpfControlBehavior.ValidationSummary : WpfControlBehavior.FocusFirstError;
        QueuePropertyAttribute(assignment, context, XName.Get(behaviorOwner + "." + property, "clr-namespace:" + context.Document.ClassNamespace));
        if (!summary) return;

        // Use the same inherited validation scope as HasError(form), even if the
        // summary is the only consumer. No routed Validation.Error opt-in is needed.
        var expression = FormValidationBindingEmitter.HelperName + ".Create(" + CodeGenUtilities.EscapeStringLiteral(name) +
            ", false, false, global::System.Windows.DependencyProperty.UnsetValue)";
        bindings.Add(new ResolvedPropertyAssignment(property, expression, null, null, assignment.Line, assignment.Column,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: WpfCompiledBinding.BindingKind)));
    }
}
