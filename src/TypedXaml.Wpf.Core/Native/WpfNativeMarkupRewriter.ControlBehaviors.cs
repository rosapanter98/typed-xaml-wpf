using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private string? behaviorOwner;
    private WpfControlBehavior behaviors;
    internal bool ShowsBusy => (behaviors & WpfControlBehavior.ShowBusy) != 0;
    internal const string Virtualize = "Items.Virtualize";
    private List<(XAttribute Attribute, bool Grid, bool Enabled)>? virtualization;

    internal void QueueVirtualization(XamlPropertyAssignment assignment, INamedTypeSymbol? host,
        BindingContext context)
    {
        var grid = WpfDataGridRowType.IsStockGrid(host, context);
        var list = host?.Name is "ListBox" or "ListView" &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", host.Name, context.Compilation, out var type) &&
            SymbolEqualityComparer.Default.Equals(host, type);
        if ((!grid && !list) || assignment.Condition is not null || !bool.TryParse(assignment.Value, out var enabled) ||
            !attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { } element)
        {
            Report(context, assignment.Line, assignment.Column,
                "tx:Items.Virtualize requires True or False on a stock ListBox, ListView or DataGrid.");
            return;
        }

        if (enabled && HasVirtualizationConflict(element) ||
            virtualization?.Any(entry => entry.Attribute.Parent == element) == true)
        {
            Report(context, assignment.Line, assignment.Column,
                "Specify tx:Items.Virtualize once and omit explicit virtualization settings and ItemsPanel.");
            return;
        }
        (virtualization ??= new()).Add((matches[0], grid, enabled));
    }

    // The preset must never replace an existing binding, local option or custom panel.
    internal static bool HasVirtualizationConflict(XElement element)
    {
        static bool Conflicts(string name) => name.Substring(name.LastIndexOf('.') + 1) is
            "IsVirtualizing" or "IsVirtualizingWhenGrouping" or "VirtualizationMode" or "CanContentScroll"
            or "EnableRowVirtualization" or "EnableColumnVirtualization" or "ItemsPanel";
        return element.Attributes().Any(a => !a.IsNamespaceDeclaration && Conflicts(a.Name.LocalName)) ||
            element.Elements().Any(e => Conflicts(e.Name.LocalName));
    }

    internal void ApplyVirtualization()
    {
        if (virtualization is null) return;
        foreach (var (attribute, grid, enabled) in virtualization)
        {
            var element = attribute.Parent!;
            attribute.Remove();
            if (!enabled) continue;
            XNamespace wpf = WpfXmlNamespaces.Presentation;
            var attached = element.GetDefaultNamespace() == wpf ? XNamespace.None : wpf;
            element.SetAttributeValue(attached + "ScrollViewer.CanContentScroll", "True");
            element.SetAttributeValue(attached + "VirtualizingPanel.VirtualizationMode", "Recycling");
            element.SetAttributeValue(attached + "VirtualizingPanel.IsVirtualizingWhenGrouping", "True");
            element.SetAttributeValue(grid ? XName.Get("EnableRowVirtualization") : attached + "VirtualizingPanel.IsVirtualizing", "True");
            if (grid) element.SetAttributeValue("EnableColumnVirtualization", "True");
        }
    }

    internal const string InheritContext = "ContextMenu.InheritDataContext";

    private const string FormTextReadOnly = "Form.IsTextReadOnly";
    private const string FormerFormReadOnly = "Form.IsReadOnly";
    private const string FormIsDirty = "Form.IsDirty";

    internal static bool IsControlBehavior(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) &&
        name is "TextBox.Label" or "TextBox.ShowValidation" or "TextBox.Required"
            or "ComboBox.Label" or "ComboBox.ShowValidation" or "ComboBox.Required"
            or "DatePicker.Label" or "DatePicker.ShowValidation" or "DatePicker.Required"
            or "Button.Shortcut" or "MenuItem.Shortcut" or "Button.ShowShortcut" or "Button.FocusFirstError" or "Form.ValidationSummary"
            or "TextBox.Placeholder" or "TextBox.SelectAllOnFocus" or "Items.EmptyTemplate" or FormTextReadOnly or FormerFormReadOnly or FormIsDirty
            or "Items.Search" or "Items.SearchMembers" or "Items.Filter" or "Items.SortBy" or "Items.GroupBy"
            or "Items.LiveSorting" or "Items.LiveGrouping" or "Items.LiveFiltering"
            or "DataGrid.SearchMode"
            or "DataGrid.FilterHeaders" or "DataGrid.FilterHeaderDelay" or "DataGrid.DeferFilterRefresh"
            or "Items.Loading" or "Items.LoadingText" or "Image.Phase"
            or Virtualize or InheritContext or "Items.EmptyText" or "Button.ShowBusy"
            or "TreeView.SelectedItem" or "ScrollViewer.AutoScroll"
            or "TextBlock.Selectable" or "ComboBox.Searchable" or "Window.RememberPlacement"
            or "TextBox.Submit" or "ListBox.SelectedItems" or "DataGrid.SelectedItems"
            or "TextBox.ClearButton" or "TextBlock.AutoToolTip" or "ListBox.ScrollToSelection"
            or "ListBox.DoubleClick" or "DataGrid.RowDoubleClick" or "DataGrid.RememberLayout" or "DataGrid.ShowValidation"
            or "DataGrid.CoalesceWheel";

    internal void RewriteControlBehavior(XamlObjectNode node, XamlPropertyAssignment assignment, INamedTypeSymbol? host,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool commandScope,
        INamedTypeSymbol? itemParent, INamedTypeSymbol? itemsSourceType)
    {
        var name = assignment.PropertyName;
        if (name == "Image.Phase")
        {
            RewriteImagePhase(node, assignment, host, context);
            return;
        }
        bool Is(string ns, string type) =>
            WpfKnownTypeResolver.TryResolveControl(ns, type, context.Compilation, out var expected) &&
            expected is not null && host is not null && TypeMemberFinder.IsSameOrDerivedFrom(host, expected);

        var control = name switch
        {
            "Items.EmptyTemplate" or "Items.EmptyText" or "Form.ValidationSummary"
                or "Items.Loading" or "Items.LoadingText" => "ItemsControl",
            "Button.ShowBusy" or "Button.Shortcut" or "Button.ShowShortcut" or "Button.FocusFirstError" => "Button",
            "MenuItem.Shortcut" => "MenuItem",
            "TreeView.SelectedItem" => "TreeView",
            "ScrollViewer.AutoScroll" => "ScrollViewer",
            "ListBox.SelectedItems" or "ListBox.ScrollToSelection" or "ListBox.DoubleClick" => "ListBox",
            "DataGrid.SelectedItems" or "DataGrid.RowDoubleClick" or "DataGrid.RememberLayout" or "DataGrid.ShowValidation"
                or "DataGrid.CoalesceWheel" => "DataGrid",
            "TextBlock.AutoToolTip" or "TextBlock.Selectable" => "TextBlock",
            "ComboBox.Searchable" or "ComboBox.Label" or "ComboBox.Required" or "ComboBox.ShowValidation" => "ComboBox",
            "DatePicker.Label" or "DatePicker.Required" or "DatePicker.ShowValidation" => "DatePicker",
            "Window.RememberPlacement" => "Window",
            _ => "TextBox"
        };
        if (name == FormerFormReadOnly)
        {
            Fail("was renamed to tx:" + FormTextReadOnly + ".");
            return;
        }
        var form = name == FormTextReadOnly;
        var formDirty = name == FormIsDirty;
        if (!context.Document.IsClassBacked || assignment.Condition is not null || host is null ||
            !(form ? WpfExpressionBinding.IsFormContainer(host, context.Compilation) ||
                Is("System.Windows.Controls", "UserControl") || Is("System.Windows", "Window") :
              formDirty ? WpfExpressionBinding.IsFormContainer(host, context.Compilation) ||
                Is("System.Windows.Controls", "ScrollViewer") ||
                Is("System.Windows.Controls", "UserControl") || Is("System.Windows", "Window") :
                control == "DataGrid" ? WpfDataGridRowType.IsGrid(host, context) :
                Is(control == "Window" ? "System.Windows" : "System.Windows.Controls", control)))
        {
            Fail(formDirty
                ? "requires a Panel, Border, GroupBox, ScrollViewer, UserControl or Window in a class-backed view."
                : "requires a WPF " + (form ? "form container" : control) + " in a class-backed view.");
            return;
        }

        if (formDirty && IsDesignerPreview)
        {
            if (attributes.TryGetValue((assignment.Line, assignment.Column), out var preview) && preview.Length == 1)
                preview[0].Remove();
            return;
        }

        if (name is "Items.Loading" or "Items.LoadingText" or "Items.EmptyText")
        {
            if (IsDesignerPreview)
            {
                if (attributes.TryGetValue((assignment.Line, assignment.Column), out var preview) && preview.Length == 1)
                    preview[0].Remove();
                return;
            }
            if (name != "Items.EmptyText" &&
                !InheritsFromMetadata(host, "System.Windows.Controls.ListBox") &&
                !InheritsFromMetadata(host, "System.Windows.Controls.ListView") &&
                !InheritsFromMetadata(host, "System.Windows.Controls.DataGrid"))
            {
                Fail("requires a ListBox, ListView or DataGrid.");
                return;
            }
            static bool InheritsFromMetadata(INamedTypeSymbol? type, string metadataName)
            {
                for (var cur = type; cur is not null; cur = cur.BaseType)
                    if (cur.ContainingNamespace?.ToDisplayString() + "." + cur.Name == metadataName) return true;
                return false;
            }
        }
        var value = assignment.Value.Trim();
        if (name == "DataGrid.ShowValidation")
        {
            QueueGridValidation(assignment, context);
            return;
        }
        if (name is "Form.ValidationSummary" or "Button.FocusFirstError")
        {
            RewriteFormNavigation(node, assignment, context, bindings);
            return;
        }
        if (name == "Button.ShowShortcut")
        {
            ShowShortcut(assignment, context);
            return;
        }
        if (name is "TextBox.Label" or "TextBox.ShowValidation" or "TextBox.Required"
            or "ComboBox.Label" or "ComboBox.ShowValidation" or "ComboBox.Required"
            or "DatePicker.Label" or "DatePicker.ShowValidation" or "DatePicker.Required")
        {
            var label = name.EndsWith(".Label", System.StringComparison.Ordinal);
            if (label && (value.Length == 0 || WpfMarkupExtensionSemantics.IsMarkupAttribute(value) && !Resource()))
                Fail("requires label text or a WPF resource.");
            else if (!label && !bool.TryParse(value, out _))
                Fail("requires True or False.");
            else QueueField(assignment, context);
            return;
        }

        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        switch (name)
        {
            case "DataGrid.RememberLayout":
                if (IsDesignerPreview)
                {
                    if (attributes.TryGetValue((assignment.Line, assignment.Column), out var preview) && preview.Length == 1)
                        preview[0].Remove();
                    return;
                }
                if (value.Length == 0 || value.StartsWith("{", System.StringComparison.Ordinal))
                {
                    Fail("requires a non-empty literal layout key, for example RememberLayout=\"Employees\".");
                    return;
                }
                behaviors |= WpfControlBehavior.RememberLayout;
                break;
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
            case "Button.Shortcut":
            case "MenuItem.Shortcut":
                if (!TryParseShortcut(value, context, out var canonicalGesture))
                {
                    Fail("requires a literal key gesture such as Ctrl+S, F5 or Escape.");
                    return;
                }
                if (name == "Button.Shortcut")
                {
                    if (!node.PropertyAssignments.Any(a => a.PropertyName is "Command" or "ButtonBase.Command" or "Button.Command") &&
                        !node.PropertyElements.Any(p => p.PropertyName.EndsWith(".Command", System.StringComparison.Ordinal)))
                    {
                        Fail("requires an explicit Button.Command.");
                        return;
                    }
                }
                else
                {
                    if (!node.PropertyAssignments.Any(a => a.PropertyName is "Command" or "Click" or "MenuItem.Command" or "MenuItem.Click" or "ButtonBase.Command" or "ButtonBase.Click") &&
                        !node.PropertyElements.Any(p => p.PropertyName.EndsWith(".Command", System.StringComparison.Ordinal)))
                    {
                        Fail("requires an explicit MenuItem.Command or Click handler.");
                        return;
                    }
                }
                CheckShortcut(assignment, value, canonicalGesture, context);
                behaviors |= WpfControlBehavior.Shortcut;
                break;
            case "Items.LoadingText":
                if (!node.PropertyAssignments.Any(p => attributes.TryGetValue((p.Line, p.Column), out var matches) &&
                        matches.Length == 1 && ResolvedName(matches[0]) == XName.Get("Items.Loading", WpfXmlNamespaces.TypedXaml)) ||
                    value.Length == 0 || WpfMarkupExtensionSemantics.IsMarkupAttribute(value) && !Resource())
                {
                    Fail("requires Loading on the same control and a message or WPF resource.");
                    return;
                }
                behaviors |= WpfControlBehavior.LoadingText;
                break;
            case "Items.EmptyText":
            case "TextBox.Placeholder":
                if (name == "Items.EmptyText" && node.PropertyAssignments.Any(p =>
                        WpfXmlNamespaces.IsTypedXaml(p.XmlNamespace) && p.PropertyName == "Items.EmptyTemplate"))
                {
                    Fail("cannot be combined with tx:Items.EmptyTemplate. Choose one empty state.");
                    return;
                }
                if (WpfMarkupExtensionSemantics.IsMarkupAttribute(value) && !Resource())
                {
                    Fail("requires text or a WPF resource reference.");
                    return;
                }
                behaviors |= name == "Items.EmptyText" ? WpfControlBehavior.EmptyText : WpfControlBehavior.Placeholder;
                break;
            case "Button.ShowBusy":
            case "TextBox.ClearButton":
            case "ScrollViewer.AutoScroll":
            case "DataGrid.CoalesceWheel":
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
                    "Button.ShowBusy" => WpfControlBehavior.ShowBusy,
                    "TextBox.ClearButton" => WpfControlBehavior.ClearButton,
                    "ScrollViewer.AutoScroll" => WpfControlBehavior.AutoScroll,
                    "DataGrid.CoalesceWheel" => WpfControlBehavior.CoalesceWheel,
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
            case FormIsDirty:
                if (!parser.TryParseMarkupExtension(value, out var dirtyMarkup) ||
                    !WpfCompiledBinding.IsDirectMarker(value, context))
                {
                    InvalidDirty("requires a typed binding to a writable Boolean property, for example {tx:Bind IsDirty}.");
                    return;
                }
                var unsupported = dirtyMarkup.Arguments.FirstOrDefault(a => a.IsNamed && a.Name is not ("Mode" or "Path")).Name;
                if (unsupported != null)
                {
                    InvalidDirty($"does not support '{unsupported}'. Specify a property path and optionally Mode=TwoWay.", unsupported);
                    return;
                }
                if (dirtyMarkup.NamedArguments.TryGetValue("Mode", out var dirtyMode))
                {
                    var mode = XamlQuotedValueSemantics.TrimAndUnquote(dirtyMode).Trim();
                    if (mode is not ("TwoWay" or "Default"))
                    {
                        InvalidDirty("writes the dirty state back to the model. Omit Mode or use Mode=TwoWay.", mode);
                        return;
                    }
                }
                var dirtyContext = context.NativeBindingDefaults.Mode == "TwoWay" &&
                    context.NativeBindingDefaults.UpdateSourceTrigger is null or "PropertyChanged"
                    ? context
                    : new BindingContext(
                        context.Document, context.Compilation, context.XmlnsMap, context.Diagnostics,
                        context.StrictMode, context.CSharpExpressionsEnabled, context.ImplicitCSharpExpressionsEnabled,
                        context.DataType, context.MissingTypeReason, context.XmlNamespaces,
                        context.CompiledBindingsAllowed, context.NativeTemplateFactoryOwner, context.ValidationSession,
                        context.NativeElementNames, context.NativeBindingArguments, context.NativeStockBindings,
                        context.NativePathQuery, context.RecordMissingBindingMember, context.SharedDescriptors,
                        context.RecordAttributeValueSpan, ("TwoWay", "PropertyChanged"),
                        context.ImplicitExtensions, context.RecordRefresh);
                var dirtyDiagnosticsBefore = context.Diagnostics.Count;
                WpfCompiledBinding.BoundValueType? dirtySource = null;
                WpfCompiledBinding.BindControlTarget(dirtyMarkup, assignment, host, "SelectedItem", dirtyContext,
                    out var dirtyExpression, out var dirtyBindingKind, result => dirtySource = result);
                if (dirtySource is not { } boundDirty)
                {
                    if (context.Diagnostics.Count == dirtyDiagnosticsBefore)
                        Fail("requires a writable Boolean property.");
                    return;
                }
                if (boundDirty.Type.SpecialType != SpecialType.System_Boolean)
                {
                    var path = dirtyMarkup.Arguments.First(a => !a.IsNamed || a.Name == "Path").Value;
                    InvalidDirty($"requires a writable Boolean property. '{path}' has type '{boundDirty.Type.ToDisplayString()}'.", path);
                    return;
                }
                bindings.Add(new ResolvedPropertyAssignment("IsDirty", dirtyExpression, null, null,
                    assignment.Line, assignment.Column,
                    ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                    FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null,
                        BindingKind: dirtyBindingKind)));
                behaviors |= WpfControlBehavior.FormDirty;
                break;
            case "Items.Loading":
            case FormTextReadOnly:
                if (!bool.TryParse(value, out _))
                {
                    // A Boolean control option observes changes even on a OneTime or TwoWay page.
                    var direct = WpfNativeBooleanGuard.TryRead(value, context, out var markup);
                    var expression = string.Empty;
                    var bound = direct
                        ? WpfCompiledBinding.TryBindNativeTrigger(assignment with { Value = markup }, host, context, out expression)
                        : WpfExpressionBinding.IsCandidate(assignment, context) &&
                          WpfExpressionBinding.TryBind(assignment, context.Compilation.GetSpecialType(SpecialType.System_Boolean),
                              context, out expression);
                    if (!bound)
                    {
                        Fail("requires True, False, a Boolean expression or a direct notifying Boolean property.");
                        return;
                    }
                    bindings.Add(new ResolvedPropertyAssignment(form ? "IsReadOnly" : "Loading", expression, null, null, assignment.Line, assignment.Column,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                            PropertyFieldName: null, BindingKind: direct ? WpfCompiledBinding.BindingKind : null)));
                }
                behaviors |= form ? WpfControlBehavior.FormReadOnly : WpfControlBehavior.Loading;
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

        void InvalidDirty(string reason, string? token = null)
        {
            var diagnostic = new DiagnosticInfo("TX0218", "tx:" + FormIsDirty + " " + reason,
                context.Document.FilePath, assignment.Line, assignment.Column, true);
            context.Diagnostics.Add(diagnostic);
            if (assignment.Value.Length == 0) return;
            var span = new TextSpan(0, assignment.Value.Length);
            if (!string.IsNullOrEmpty(token))
            {
                var offset = assignment.Value.IndexOf(token!, System.StringComparison.Ordinal);
                if (offset >= 0 && offset == assignment.Value.LastIndexOf(token!, System.StringComparison.Ordinal))
                    span = new TextSpan(offset, token!.Length);
            }
            context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, span);
        }
    }

    internal string? RewriteMenuContext(XamlObjectNode node, XamlPropertyAssignment assignment,
        INamedTypeSymbol? host, BindingContext context)
    {
        if (assignment.Condition is not null || !bool.TryParse(assignment.Value, out var enabled) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ContextMenu", context.Compilation, out var menu) ||
            host is null || menu is null || !TypeMemberFinder.IsSameOrDerivedFrom(host, menu) ||
            !IsDataContext("DataContext", "", context))
            return Fail("requires True or False on a WPF ContextMenu.");

        if (!enabled)
        {
            if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1)
                return Fail("cannot identify its source attribute.");
            matches[0].Remove();
            return null;
        }

        if (node.PropertyAssignments.Any(p => IsDataContext(p.PropertyName, p.XmlNamespace, context)) ||
            node.PropertyElements.Any(p => IsDataContext(p.PropertyName, p.XmlNamespace, context.WithXmlNamespaces(p.XmlNamespaces))))
            return Fail("cannot override an explicit DataContext.");

        QueuePropertyAttribute(assignment, context, "DataContext");
        var prefix = context.XmlNamespaces.TryGetValue(string.Empty, out var ns) && ns == WpfXmlNamespaces.Presentation
            ? "" : Qualify(WpfXmlNamespaces.Presentation) + ":";
        // Popup trees do not inherit DataContext. Re-evaluate the placement target on each open and row reuse.
        return "{" + prefix + "Binding PlacementTarget.DataContext, RelativeSource={" + prefix + "RelativeSource Self}, Mode=OneWay}";

        bool IsDataContext(string member, string xmlNamespace, BindingContext scope) =>
            IsCanonicalProperty(member, xmlNamespace, node.XmlNamespace, host, scope,
                "System.Windows", "FrameworkElement", "DataContext", respectExplicitOwner: true);

        string? Fail(string reason)
        {
            Report(context, assignment.Line, assignment.Column, "tx:" + InheritContext + " " + reason);
            return null;
        }
    }

    internal string EmitControlBehaviors(string classNamespace) =>
        behaviorOwner is null ? string.Empty :
            WpfNativeControlBehaviorEmitter.Emit(classNamespace, behaviorOwner, behaviors, collectionPlans);
}
