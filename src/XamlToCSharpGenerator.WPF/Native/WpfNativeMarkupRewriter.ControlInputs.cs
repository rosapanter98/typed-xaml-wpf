using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private bool BindControlInput(XamlObjectNode node, XamlPropertyAssignment assignment, INamedTypeSymbol host,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool commandScope,
        INamedTypeSymbol? itemParent, INamedTypeSymbol? itemsSourceType, string owner)
    {
        var property = assignment.PropertyName.Substring(assignment.PropertyName.IndexOf('.') + 1);
        var command = property != "SelectedItems";
        var value = assignment.Value.Trim();
        if (!command)
        {
            foreach (var option in node.PropertyAssignments)
            {
                if (option.XmlNamespace.Length != 0) continue;
                var literal = option.Value.Trim();
                if (literal.StartsWith("{", System.StringComparison.Ordinal)) continue;
                if (option.PropertyName == "SelectionMode" && literal == "Single")
                    return Fail(assignment.PropertyName == "ListBox.SelectedItems"
                        ? "requires SelectionMode=Multiple or Extended." : "requires SelectionMode=Extended.");
                if (option.PropertyName == "SelectionUnit" && literal != "FullRow" &&
                    assignment.PropertyName == "DataGrid.SelectedItems")
                    return Fail("requires SelectionUnit=FullRow. Cell selections are separate.");
            }
        }
        if (command && WpfNativeEventCalls.IsCall(value, context))
        {
            if (!commandScope || node is not { Condition: null, FactoryMethod: null, Key: null } ||
                !node.ConstructorArguments.IsDefaultOrEmpty)
                return Fail("requires a typed control in the view or an inline template.");
            var submit = property == "Submit";
            string? rowName = null;
            if (!submit)
            {
                if (itemsSourceType is null || itemsSourceType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    return Fail("requires a typed ItemsSource for Item. Bind an ICommand for dynamic rows.");
                rowName = itemsSourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }
            if (WpfNativeCommandCalls.BindCall(assignment, context, false, submit ? itemParent : null, owner, rowName) is not { } call)
                return false;
            bindings.Add(call);
            return true;
        }

        if (parser.TryParseMarkupExtension(value, out var markup))
        {
            // Native bindings and resource references are evaluated by WPF on the generated DP.
            if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) is XamlMarkupExtensionKind.Binding
                or XamlMarkupExtensionKind.StaticResource or XamlMarkupExtensionKind.DynamicResource)
                return true;
            if (WpfCompiledBinding.IsDirectMarker(value, context))
            {
                if (markup.NamedArguments.Keys.Any(key => key is not ("Mode" or "Path")))
                    return Fail("expects a direct property path. Use a WPF Binding for other options.");
                WpfCompiledBinding.BoundValueType? source = null;
                WpfCompiledBinding.BindControlRead(markup, assignment, host, property, context,
                    out var expression, result => source = result);
                if (source is { } bound)
                {
                    bool Implements(string name) => bound.Compilation.GetTypeByMetadataName(name) is { } contract &&
                        (SymbolEqualityComparer.Default.Equals(bound.Type, contract) ||
                            bound.Type.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default));
                    if (command)
                    {
                        if (!Implements("System.Windows.Input.ICommand"))
                            return Fail("requires an ICommand property or a tx:Call.");
                        if (property == "Submit")
                            WpfNativeCommandParameterValidation.ValidateSubmit(assignment, bound, context);
                        else if (itemsSourceType is not null)
                            WpfNativeCommandParameterValidation.ValidateRow(assignment, bound, itemsSourceType, context);
                    }
                    else
                    {
                        if (!Implements("System.Collections.IList") ||
                            !Implements("System.Collections.Specialized.INotifyCollectionChanged") ||
                            SymbolEqualityComparer.Default.Equals(bound.Type.OriginalDefinition,
                                bound.Compilation.GetTypeByMetadataName("System.Collections.ObjectModel.ReadOnlyObservableCollection`1")))
                            return Fail("requires a mutable notifying list such as ObservableCollection<T>.");
                        if (itemsSourceType is not null &&
                            WpfNativeItemsSourceType.GetItemType(bound.Type, bound.Compilation) is { } selected &&
                            WpfValidationTargetTypes.TryMap(itemsSourceType, context.Compilation, bound.Compilation, out var row))
                        {
                            // IList.Add receives the boxed row. It cannot invoke a user conversion or widen a number.
                            var destination = selected.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                                ? selected.TypeArguments[0] : selected;
                            var conversion = bound.Compilation.ClassifyConversion(row, destination);
                            if (!conversion.IsImplicit || !(conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing))
                                return Fail("cannot add rows of type " + row + " to a selection of " + selected + ".");
                        }
                    }
                }
                bindings.Add(new ResolvedPropertyAssignment(property, expression, null, null, assignment.Line, assignment.Column,
                    ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                    FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null,
                        BindingKind: WpfCompiledBinding.BindingKind)));
                return true;
            }
        }
        return Fail(command ? "requires a tx:Call or a binding to an ICommand."
            : "requires a binding to a mutable notifying list such as ObservableCollection<T>.");

        bool Fail(string message)
        {
            Report(context, assignment.Line, assignment.Column, "tx:" + assignment.PropertyName + " " + message);
            return false;
        }
    }
}
