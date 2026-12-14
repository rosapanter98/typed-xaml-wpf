using System.Collections.Immutable;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private string? behaviorOwner;
    private WpfControlBehavior behaviors;

    private const string FormTextReadOnly = "Form.IsTextReadOnly";
    private const string FormerFormReadOnly = "Form.IsReadOnly";

    internal static bool IsControlBehavior(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) &&
        name is "TextBox.Placeholder" or "TextBox.SelectAllOnFocus" or "Items.EmptyTemplate" or FormTextReadOnly or FormerFormReadOnly
            or "TreeView.SelectedItem" or "ScrollViewer.AutoScroll"
            or "TextBlock.Selectable" or "ComboBox.Searchable" or "Window.RememberPlacement"
            or "TextBox.Submit" or "ListBox.SelectedItems" or "DataGrid.SelectedItems"
            or "TextBox.ClearButton" or "TextBlock.AutoToolTip" or "ListBox.ScrollToSelection"
            or "ListBox.DoubleClick" or "DataGrid.RowDoubleClick";

    internal void RewriteControlBehavior(XamlObjectNode node, XamlPropertyAssignment assignment, INamedTypeSymbol? host,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool commandScope,
        INamedTypeSymbol? itemParent, INamedTypeSymbol? itemsSourceType)
    {
        var name = assignment.PropertyName;
        bool Is(string ns, string type) =>
            WpfKnownTypeResolver.TryResolve(ns, type, context.Compilation, out var expected) &&
            expected is not null && host is not null && TypeMemberFinder.IsSameOrDerivedFrom(host, expected);

        var control = name switch
        {
            "Items.EmptyTemplate" => "ItemsControl",
            "TreeView.SelectedItem" => "TreeView",
            "ScrollViewer.AutoScroll" => "ScrollViewer",
            "ListBox.SelectedItems" or "ListBox.ScrollToSelection" or "ListBox.DoubleClick" => "ListBox",
            "DataGrid.SelectedItems" or "DataGrid.RowDoubleClick" => "DataGrid",
            "TextBlock.AutoToolTip" or "TextBlock.Selectable" => "TextBlock",
            "ComboBox.Searchable" => "ComboBox",
            "Window.RememberPlacement" => "Window",
            _ => "TextBox"
        };
        if (name == FormerFormReadOnly)
        {
            Fail("was renamed to tx:" + FormTextReadOnly + ".");
            return;
        }
        var form = name == FormTextReadOnly;
        if (!context.Document.IsClassBacked || assignment.Condition is not null || host is null ||
            !(form ? WpfExpressionBinding.IsFormContainer(host, context.Compilation) ||
                Is("System.Windows.Controls", "UserControl") || Is("System.Windows", "Window") :
                control == "DataGrid" ? WpfDataGridRowType.IsGrid(host, context) :
                Is(control == "Window" ? "System.Windows" : "System.Windows.Controls", control)))
        {
            Fail("requires a WPF " + (form ? "form container" : control) + " in a class-backed view.");
            return;
        }

        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        var value = assignment.Value.Trim();
        switch (name)
        {
            case "ListBox.DoubleClick":
            case "DataGrid.RowDoubleClick":
            case "TreeView.SelectedItem":
            case "TextBox.Submit":
            case "ListBox.SelectedItems":
            case "DataGrid.SelectedItems":
                if (!BindControlInput(node, assignment, host, context, bindings, commandScope,
                        itemParent, itemsSourceType, behaviorOwner)) return;
                behaviors |= name switch
                {
                    "TreeView.SelectedItem" => WpfControlBehavior.TreeSelection,
                    "TextBox.Submit" => WpfControlBehavior.Submit,
                    "ListBox.DoubleClick" => WpfControlBehavior.DoubleClick,
                    "DataGrid.RowDoubleClick" => WpfControlBehavior.RowDoubleClick,
                    _ => WpfControlBehavior.SelectedItems
                };
                break;
            case "TextBox.Placeholder":
                if (WpfMarkupExtensionSemantics.IsMarkupAttribute(value) && !Resource())
                {
                    Fail("requires text or a WPF resource reference.");
                    return;
                }
                behaviors |= WpfControlBehavior.Placeholder;
                break;
            case "TextBox.ClearButton":
            case "ScrollViewer.AutoScroll":
            case "ComboBox.Searchable":
            case "TextBlock.Selectable":
            case "Window.RememberPlacement":
            case "TextBlock.AutoToolTip":
            case "ListBox.ScrollToSelection":
            case "TextBox.SelectAllOnFocus":
                if (!bool.TryParse(value, out _))
                {
                    Fail("requires True or False.");
                    return;
                }
                behaviors |= name switch
                {
                    "TextBox.ClearButton" => WpfControlBehavior.ClearButton,
                    "ScrollViewer.AutoScroll" => WpfControlBehavior.AutoScroll,
                    "ComboBox.Searchable" => WpfControlBehavior.Searchable,
                    "TextBlock.Selectable" => WpfControlBehavior.Selectable,
                    "Window.RememberPlacement" => WpfControlBehavior.RememberPlacement,
                    "TextBlock.AutoToolTip" => WpfControlBehavior.AutoToolTip,
                    "ListBox.ScrollToSelection" => WpfControlBehavior.ScrollToSelection,
                    _ => WpfControlBehavior.SelectAllOnFocus
                };
                break;
            case "Items.EmptyTemplate":
                if (!Resource())
                {
                    Fail("requires a DataTemplate resource such as {StaticResource Empty}.");
                    return;
                }
                behaviors |= WpfControlBehavior.EmptyTemplate;
                break;
            case FormTextReadOnly:
                if (!bool.TryParse(value, out _))
                {
                    // A form policy observes changes even on a OneTime or TwoWay page.
                    var direct = WpfNativeBooleanGuard.TryRead(value, context, out var markup);
                    var expression = string.Empty;
                    var bound = direct
                        ? WpfCompiledBinding.TryBindNativeTrigger(assignment with { Value = markup }, host, context, out expression)
                        : WpfExpressionOptions.IsMarker(value, context) &&
                          WpfExpressionBinding.TryBind(assignment, context.Compilation.GetSpecialType(SpecialType.System_Boolean),
                              context, out expression);
                    if (!bound)
                    {
                        Fail("requires True, False, a Boolean expression or a direct notifying Boolean property.");
                        return;
                    }
                    bindings.Add(new ResolvedPropertyAssignment("IsReadOnly", expression, null, null, assignment.Line, assignment.Column,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                            PropertyFieldName: null, BindingKind: direct ? WpfCompiledBinding.BindingKind : null)));
                }
                behaviors |= WpfControlBehavior.FormReadOnly;
                break;
        }

        // TextBoxBase.IsReadOnly retains its WPF name on the generated attached owner.
        var suffix = form ? ".IsReadOnly" : name.Substring(name.IndexOf('.'));
        var property = XName.Get(behaviorOwner + suffix, "clr-namespace:" + context.Document.ClassNamespace);
        QueuePropertyAttribute(assignment, context, property);

        bool Resource() => parser.TryParseMarkupExtension(value, out var markup) &&
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) is
                XamlMarkupExtensionKind.StaticResource or XamlMarkupExtensionKind.DynamicResource &&
            markup.Arguments.Length == 1 && markup.Arguments[0] is not { IsNamed: true, Name: not "ResourceKey" } &&
            !string.IsNullOrWhiteSpace(markup.Arguments[0].Value);

        void Fail(string reason) => Report(context, assignment.Line, assignment.Column, "tx:" + name + " " + reason);
    }

    internal string EmitControlBehaviors(string classNamespace) =>
        behaviorOwner is null ? string.Empty :
            WpfNativeControlBehaviorEmitter.Emit(classNamespace, behaviorOwner, behaviors);
}
