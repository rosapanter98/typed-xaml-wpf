using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Plans eligible OneWay/OneTime/TwoWay typed bindings (including DataTemplates) for zero-boxing direct C# assignment.</summary>
internal sealed partial class WpfNativeDirectBindingPlanner
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;

    private readonly Dictionary<(int Line, int Column), XElement> elementsByLocation;
    private readonly Dictionary<(int Line, int Column), XAttribute> attributesByLocation;
    private readonly HashSet<string> usedNames = new(StringComparer.Ordinal);
    private readonly HashSet<XAttribute> registeredAttributes = new();
    private readonly HashSet<XElement> contextBoundaries = new();
    private readonly HashSet<XElement>? bindingGroupOwners;
    private readonly List<DirectEntry> rootEntries = new();
    private readonly Dictionary<XElement, TemplateGroup> templateGroups = new();
    private readonly List<TemplateGroup> orderedTemplateGroups = new();
    private readonly Dictionary<(int Line, int Column), Reason> fallbackReasons = new();
    private readonly bool allowTwoWay;
    private readonly bool mayRedirectConditionalContext;
    private Reason? rejection;
    private int syntheticCounter;

    internal enum TwoWayKind
    {
        None,
        TextBoxLostFocus,
        TextBoxPropertyChanged,
        ToggleButtonChecked,
        RangeBaseValue,
        SelectorSelectedItem,
        SelectorSelectedIndex,
        SelectorSelectedValue,
        DatePickerSelectedDate,
        ExpanderExpanded
    }

    internal sealed record DirectStep(IPropertySymbol Property, bool Notifies, bool HasPublicSetter)
    {
        internal string PropertyName => Property.Name;
        internal ITypeSymbol PropertyType => Property.Type;
        internal bool IsValueType => Property.Type.IsValueType;
    }

    internal sealed record DirectEntry(
        XElement Element,
        XAttribute Attribute,
        string ElementName,
        INamedTypeSymbol TargetOwnerType,
        string TargetPropertyName,
        ITypeSymbol TargetPropertyType,
        INamedTypeSymbol SourceType,
        ImmutableArray<DirectStep> Steps,
        bool OneTime,
        TwoWayKind TwoWay,
        int DebounceMilliseconds,
        string? StringFormat,
        string? TargetNullValue,
        string? FallbackValue,
        string? ExpressionCode = null,
        ITypeSymbol? ExpressionResultType = null,
        ImmutableArray<string> ExpressionObservedProperties = default,
        bool FormatNumber = false,
        string? NamedSource = null,
        bool ReadLength = false,
        bool ExpressionUsesCulture = false,
        bool ExpressionFollowsLanguage = false,
        bool BoolToVisibility = false,
        WpfDirectExpressionBranches? Branches = null)
    {
        internal bool IsExpression => ExpressionCode is not null;
        internal bool IsConditionalGuard { get; init; }
        internal bool PreservesInputs { get; init; }
        internal string? ProfileSite { get; set; }
        internal string? ProfilePredicate { get; init; }
        // Only Branches authorizes dropping an update. A profiled view can
        // also retain the same decision purely to count potential savings.
        internal WpfDirectExpressionBranches? MeasuredBranches { get; init; }
        internal WpfDirectExpressionBranches? Decision => Branches ?? MeasuredBranches;
    }

    internal sealed class TemplateGroup(XElement rootElement, INamedTypeSymbol rowType)
    {
        internal XElement RootElement { get; } = rootElement;
        internal INamedTypeSymbol RowType { get; } = rowType;
        internal List<DirectEntry> Entries { get; } = new();
    }

    internal bool ActiveBranches { get; set; }
    internal bool ProfileBranches { get; init; }
    internal bool HasEntries => rootEntries.Count > 0 || orderedTemplateGroups.Count > 0;
    internal WpfNativeDirectDataTriggers? DataTriggers { get; }
    internal int TotalEntryCount => rootEntries.Count + orderedTemplateGroups.Sum(g => g.Entries.Count);
    internal IReadOnlyList<DirectEntry> RootEntries => rootEntries;
    internal IReadOnlyList<TemplateGroup> TemplateGroups => orderedTemplateGroups;

    // Explains why WPF kept a binding, for the TX0241 coverage report.
    internal readonly record struct Reason(string Code, string Description, string? Suggestion = null);

    internal void RecordRefresh(XamlPropertyAssignment assignment, IPropertySymbol property)
    {
        if (WpfRefreshDetails.ForProperty(property) is not { } refresh) return;
        var reason = FallbackReason(assignment.Line, assignment.Column);
        fallbackReasons[(assignment.Line, assignment.Column)] = reason with { Description = reason.Description + " " + refresh };
    }

    internal Reason FallbackReason(int line, int column) =>
        fallbackReasons.TryGetValue((line, column), out var reason) ? reason : new("binding-form", "This binding form requires a WPF binding object.");

    private bool Reject(string code, string description, string? suggestion = null)
    {
        rejection ??= new Reason(code, description, suggestion);
        return false;
    }

    internal WpfNativeCompiledTemplates CreateTemplatePlanner() => new(elementsByLocation);

    internal WpfNativeDirectBindingPlanner(XElement root, bool allowTwoWay, bool collectDataTriggers)
    {
        this.allowTwoWay = allowTwoWay;
        elementsByLocation = new Dictionary<(int, int), XElement>();
        attributesByLocation = new Dictionary<(int, int), XAttribute>();
        // Inspect the normalized tree here. Compact styles can synthesize
        // triggers even when the original text contains no DataTrigger tag.
        var hasTriggers = false;
        HashSet<XElement>? dataContexts = null;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (!mayRedirectConditionalContext && element.Name.LocalName is "Setter" or "Style" or "ResourceDictionary")
                mayRedirectConditionalContext = MayRedirectConditionalContext(element);
            if (collectDataTriggers && element.Name.LocalName is "DataTrigger" or "MultiDataTrigger" &&
                element.Name.Namespace == Presentation)
                hasTriggers = true;
            if (element.Parent is { } owner && element.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal))
            {
                contextBoundaries.Add(owner);
                if (collectDataTriggers) (dataContexts ??= new()).Add(owner);
            }
            if (element.Parent is { } groupOwner &&
                (element.Name.LocalName.EndsWith(".BindingGroup", StringComparison.Ordinal) ||
                 element.Name.LocalName.EndsWith(".ItemBindingGroup", StringComparison.Ordinal)))
                (bindingGroupOwners ??= new()).Add(groupOwner);
            var elLoc = WpfBindingMigrationEdits.Position(element);
            if (!elementsByLocation.ContainsKey(elLoc))
                elementsByLocation.Add(elLoc, element);
            if (element.Attribute(Xaml + "Name") is { Value.Length: > 0 } xName)
                usedNames.Add(xName.Value);
            if (element.Attribute("Name") is { Value.Length: > 0 } name)
                usedNames.Add(name.Value);
            foreach (var attr in element.Attributes())
            {
                if (attr.IsNamespaceDeclaration) continue;
                if (attr.Name == "DataContext")
                {
                    contextBoundaries.Add(element);
                    if (collectDataTriggers) (dataContexts ??= new()).Add(element);
                }
                else if (attr.Name == Xaml + "DataType" || attr.Name == "DataType" || WpfNativeTypeScopeEnricher.IsDataType(attr.Name))
                    contextBoundaries.Add(element);
                if (attr.Name == "BindingGroup" || attr.Name == "ItemBindingGroup")
                    (bindingGroupOwners ??= new()).Add(element);
                var attrLoc = WpfBindingMigrationEdits.Position(attr);
                if (!attributesByLocation.ContainsKey(attrLoc))
                    attributesByLocation.Add(attrLoc, attr);
            }
        }
        if (hasTriggers)
            DataTriggers = new WpfNativeDirectDataTriggers(elementsByLocation, dataContexts);
    }

    internal bool TryPlan(XamlObjectNode node, INamedTypeSymbol targetOwner, XamlPropertyAssignment assignment,
        BindingContext context, bool inControlTemplate, bool inOtherDeferredScope)
    {
        rejection = null;
        if (TryPlanBinding(node, targetOwner, assignment, context, inControlTemplate, inOtherDeferredScope)) return true;
        // An expression has its own reason. Fall back to the reason that applies to a plain binding.
        var bindingReason = rejection;
        rejection = null;
        if (TryPlanExpression(node, targetOwner, assignment, context, inControlTemplate, inOtherDeferredScope)) return true;
        rejection ??= bindingReason;
        if (rejection is { } reason) fallbackReasons[(assignment.Line, assignment.Column)] = reason;
        return false;
    }

    private bool TryPlanBinding(
        XamlObjectNode node,
        INamedTypeSymbol targetOwner,
        XamlPropertyAssignment assignment,
        BindingContext context,
        bool inControlTemplate,
        bool inOtherDeferredScope,
        bool probeSelection = false)
    {
        if (inControlTemplate || !context.Document.IsClassBacked || context.DataType is not { } sourceType)
            return Reject("template-or-untyped", "Control templates and untyped scopes use WPF.");
        if (assignment.IsAttached || assignment.Condition is not null || assignment.XmlNamespace.Length != 0)
            return Reject("attached-property", "Attached properties use WPF.");
        if (!elementsByLocation.TryGetValue((node.Line, node.Column), out var element) || element.Document is null)
            return false;
        if (!attributesByLocation.TryGetValue((assignment.Line, assignment.Column), out var attribute) || attribute.Parent is null)
        {
            attribute = element.Attribute(assignment.PropertyName);
            if (attribute is null || attribute.Parent is null)
                return false;
        }
        if (element.Parent is null)
            return false;

        if (!TryBinderRoot(element, sourceType, context.SnapshotSource, assignment.PropertyName,
                inOtherDeferredScope, out var dataTemplateRoot)) return false;

        if (!TryParseDirectBind(assignment.Value, context, out var rawPath, out var mode, out var updateTrigger,
                out var debounceMs, out var stringFormat, out var targetNull, out var fallback, out var validateNotifyErrors, out var namedSource))
            return Reject("binding-syntax", "The path or an option needs a WPF binding.");

        var targetProp = TypeMemberFinder.FindProperty(targetOwner, assignment.PropertyName);
        if (targetProp is null || targetProp.IsStatic || targetProp.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
            return false;
        if (namedSource is not null)
        {
            if (targetOwner.ToDisplayString() != "System.Windows.Controls.TextBlock" || targetProp.Name != "Text" ||
                rawPath is not ("Text" or "Text.Length") ||
                (mode ?? context.NativeBindingDefaults.Mode) is not (null or "Default" or "OneWay") ||
                updateTrigger is not null || stringFormat is not null || targetNull is not null || fallback is not null ||
                !validateNotifyErrors)
                return Reject("element-name-path", "Direct named reads support only one-way TextBox.Text or Text.Length to TextBlock.Text.");
            if (dataTemplateRoot is not null || inOtherDeferredScope ||
                FindNamedTextBox(element, namedSource, context) is not { } editor)
                return Reject("element-name-scope", "Direct named text requires sibling controls in a panel in the same page namescope.");
            if (editor.Attributes().Any(attr => AfterDot(attr.Name.LocalName) == "TextChanged") ||
                element.Document!.Descendants(Presentation + "EventSetter").Any(es =>
                    es.Attribute("Event") is { } ev && AfterDot(ev.Value.Trim()) == "TextChanged"))
                return Reject("change-handler", "The named TextBox has a TextChanged handler. WPF preserves the order of binding updates and handler calls.");

            return RegisterEntry(new DirectEntry(element, attribute, EnsureElementName(element), targetOwner,
                targetProp.Name, targetProp.Type, sourceType, ImmutableArray<DirectStep>.Empty, OneTime: false,
                TwoWay: TwoWayKind.None, DebounceMilliseconds: 0, StringFormat: null, TargetNullValue: null,
                FallbackValue: null, NamedSource: namedSource, ReadLength: rawPath == "Text.Length"), null, sourceType);
        }
        if (targetProp.Name == "ItemsSource" && RequiresWpfItemsSource(element, targetOwner, context))
            return Reject("items-source", "Searching, filtering or a selection element needs WPF's ItemsSource binding.");

        // ItemsSource is planned first. Check every paired selection before committing
        // either route, so a context swap cannot write null or -1 into the incoming model.
        if (targetProp.Name == "ItemsSource")
            foreach (var name in SelectionProperties)
            {
                if (FindPropertyAttribute(element, name) is null) continue;
                var selection = node.PropertyAssignments.FirstOrDefault(a => AfterDot(a.PropertyName) == name && a.XmlNamespace.Length == 0);
                if (selection is null || !TryPlanBinding(node, targetOwner, selection, context, inControlTemplate, inOtherDeferredScope, probeSelection: true))
                {
                    // Selection itself may report only that ItemsSource fell back. Keep the cause here.
                    var message = "The list and its " + name + " must use the same binding engine.";
                    if (rejection is { } cause) message += " " + cause.Description;
                    rejection = new Reason("selection-pair", message, rejection?.Suggestion);
                    return false;
                }
            }

        // A WPF ItemsSource can be applied after the direct binder or refreshed
        // independently. Keep selection on the same engine as the collection.
        if (!probeSelection && targetProp.Name is ("SelectedItem" or "SelectedValue" or "SelectedIndex") &&
            (FindPropertyAttribute(element, "ItemsSource") is { } items && !registeredAttributes.Contains(items) ||
             element.Elements().Any(child => child.Name.LocalName.EndsWith(".ItemsSource", StringComparison.Ordinal))))
            return Reject("selection-items-source", "The list's ItemsSource uses WPF.");
        if (stringFormat is not null && targetProp.Type.SpecialType != SpecialType.System_String)
            return Reject("format-target", "StringFormat applies only to string targets.");

        var effectiveMode = mode ?? context.NativeBindingDefaults.Mode;
        if (string.IsNullOrEmpty(effectiveMode) || effectiveMode == "Default")
        {
            // Custom controls can override the inherited dependency property metadata.
            // Let WPF select their direction instead of guessing OneWay.
            if (!WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Control", context.Compilation, out var control) ||
                control is null || !SymbolEqualityComparer.Default.Equals(targetOwner.ContainingAssembly, control.ContainingAssembly) &&
                targetOwner.ContainingAssembly.Name != "PresentationCore")
                return Reject("default-mode", "A custom control can choose its own default Mode.",
                    "Set Mode explicitly to match the default of the control.");
            effectiveMode = WpfCompiledBinding.IsStockEditableTarget(targetOwner, targetProp.Name, context.Compilation)
                ? "TwoWay" : "OneWay";
        }

        if (context.SnapshotSource)
        {
            if (effectiveMode == "TwoWay")
                return Reject("binding-mode", "Snapshot edits use WPF.");
            if (mode is null && context.NativeBindingDefaults.Mode is null &&
                WpfNativeSnapshotScope.IsSnapshotRead(rawPath, context))
                effectiveMode = "OneTime";
            if (effectiveMode != "OneTime" && !WpfCompiledBinding.IsReadSource(sourceType, true, false))
                return Reject("source-scope", "A live snapshot read requires a notifying source.");
        }
        if (effectiveMode is not ("OneWay" or "OneTime" or "TwoWay"))
            return Reject("binding-mode", "Mode=" + effectiveMode + " uses WPF.");
        if (effectiveMode == "TwoWay" && !allowTwoWay)
            return Reject("two-way-disabled", "Two-way bindings use WPF by default.",
                "To try direct edits, enable TypedXamlDirectTwoWayBindings and verify validation and update timing.");

        if (!TryResolveSteps(sourceType, rawPath, context.Compilation, out var steps))
            return Reject("path", "The path uses an indexer, a dependency property or a member that needs WPF.");

        var leaf = steps[steps.Length - 1];
        // WPF watches ErrorsChanged on both the leaf owner and its value by default.
        var owner = steps.Length == 1 ? sourceType : steps[steps.Length - 2].PropertyType;
        if (validateNotifyErrors && context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo") is { } errors &&
            (Implements(owner, errors) || Implements(leaf.PropertyType, errors)))
            return Reject("notify-data-errors", "WPF listens for INotifyDataErrorInfo changes and associates Validation.Errors with the target binding.");

        var formatNumber = false;
        var boolToVisibility = false;
        var twoWayKind = TwoWayKind.None;
        if (effectiveMode == "TwoWay")
        {
            // CommitEdit and CancelEdit operate on WPF BindingExpressions. A direct
            // writer would silently bypass the enclosing form's transaction.
            // Preserve direct-only paths that fail WPF's notification checks.
            if (bindingGroupOwners is not null && element.AncestorsAndSelf().Any(bindingGroupOwners.Contains) &&
                steps.All(step => step.Notifies))
                return Reject("binding-group", "A BindingGroup commits this edit.");
            if (stringFormat is not null || targetNull is not null || fallback is not null)
                return Reject("two-way-options", "A two-way binding with formatting or fallback values uses WPF.");
            // A struct receiver is a copy. Writing its property cannot update the owner.
            if (!leaf.HasPublicSetter || sourceType.IsValueType || steps.Take(steps.Length - 1).Any(step => step.IsValueType))
                return Reject("read-only-source", "The source property cannot be written directly.");
            var effectiveTrigger = updateTrigger ?? context.NativeBindingDefaults.UpdateSourceTrigger;
            // Derived controls may override the default trigger in DP metadata.
            if (effectiveTrigger is null or "" or "Default" &&
                !SymbolEqualityComparer.Default.Equals(targetOwner.ContainingAssembly, targetProp.ContainingAssembly))
                return Reject("default-trigger", "A custom control can choose its own UpdateSourceTrigger.",
                    "Set UpdateSourceTrigger explicitly to match the default of the control.");
            twoWayKind = ResolveTwoWayKind(targetOwner, targetProp, leaf.PropertyType, effectiveTrigger, debounceMs);
            if (targetProp.Name is "SelectedItem" or "SelectedValue" &&
                leaf.PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                debounceMs == 0 && effectiveTrigger is null or "" or "Default" or "PropertyChanged")
            {
                if (steps.Length != 1 || !CanWriteNullableSelection(node, element, targetOwner, targetProp.Name, nullable.TypeArguments[0], context))
                    return Reject("selection-type", "A nullable selection needs a matching item or read-only key on a single-select list.");
                twoWayKind = targetProp.Name == "SelectedItem" ? TwoWayKind.SelectorSelectedItem : TwoWayKind.SelectorSelectedValue;
            }
            // DataGrid commits its row BindingGroup before a pending text edit
            // necessarily loses focus. Explicit live writes need no such handoff.
            if ((twoWayKind == TwoWayKind.TextBoxLostFocus || debounceMs > 0) &&
                dataTemplateRoot?.Parent?.Parent is { } slot &&
                (slot.Name == Presentation + "DataGridTemplateColumn.CellEditingTemplate" ||
                 slot.Name == Presentation + "DataGridTemplateColumn.CellTemplate" ||
                 slot.Name == Presentation + "DataGrid.RowDetailsTemplate") &&
                steps.All(step => step.Notifies))
                return Reject("data-grid-edit", "DataGrid commits this edit with its row.");
            if (twoWayKind == TwoWayKind.None)
                return Reject("two-way-writer", "This property, source type or trigger has no direct two-way writer.");
            // WPF updates the source before it raises the event. A direct writer runs after handlers from XAML.
            if (element.Attributes().FirstOrDefault(attr => ChangeEvents(twoWayKind).Contains(AfterDot(attr.Name.LocalName))) is { } handler)
                return Reject("change-handler", "The " + AfterDot(handler.Name.LocalName) + " handler expects the source to be updated first.");
            // Only the runtime type can tell whether the source reports errors.
            if (validateNotifyErrors && owner.IsAbstract &&
                context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo") is not null)
                return Reject("abstract-source", "The source is declared as an abstract type or interface, and its implementation can report validation errors.");
        }
        else
        {
            if (debounceMs > 0 || updateTrigger is not null)
                return Reject("one-way-trigger", "An update trigger on a one-way binding uses WPF.");
            // Direct numeric, temporal, enum, nullable, and single-placeholder composite formatting.
            // Culture-sensitive formats observe the inherited Language separately.
            formatNumber = effectiveMode == "OneWay" && targetProp.Type.SpecialType == SpecialType.System_String &&
                CanFormatNumber(leaf.PropertyType.SpecialType, stringFormat) &&
                InheritsFrom(targetOwner, "System.Windows.FrameworkElement");
            var canDirectFormat = targetProp.Type.SpecialType == SpecialType.System_String &&
                CanDirectFormatString(leaf.PropertyType, stringFormat, effectiveMode, targetOwner);
            // Preserve direct-only paths (e.g. a plain DTO without change notifications).
            if (!formatNumber && !canDirectFormat && (effectiveMode == "OneTime" || steps.All(s => s.Notifies)) &&
                (stringFormat is not null || leaf.PropertyType.SpecialType == SpecialType.System_Object ||
                 targetProp.Type.SpecialType == SpecialType.System_String &&
                 leaf.PropertyType.SpecialType is not (SpecialType.System_String or SpecialType.System_Boolean or
                     SpecialType.System_Int32 or SpecialType.System_Int64)))
                return RejectSourceFormat(leaf.PropertyType, stringFormat, effectiveMode, targetOwner);
            boolToVisibility = leaf.PropertyType.SpecialType == SpecialType.System_Boolean &&
                stringFormat is null &&
                WpfVisibilityBinding.ResolveType(context.Compilation) is { } visibilityType &&
                SymbolEqualityComparer.Default.Equals(targetProp.Type, visibilityType) &&
                WpfVisibilityBinding.HasConverter(context.Compilation) &&
                HasDependencyProperty(targetOwner, targetProp.Name);
            if (!boolToVisibility && !IsDirectlyAssignable(leaf.PropertyType, targetProp.Type, context.Compilation))
            {
                if (leaf.PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableBool &&
                    nullableBool.TypeArguments[0].SpecialType == SpecialType.System_Boolean &&
                    SymbolEqualityComparer.Default.Equals(targetProp.Type, WpfVisibilityBinding.ResolveType(context.Compilation)))
                    return Reject("source-conversion", "Automatic Visibility conversion requires a non-nullable Boolean.",
                        "To collapse the element for null, use Visible with '" + rawPath + " ?? false'.");
                return Reject("source-conversion", $"WPF handles conversion from {leaf.PropertyType.ToDisplayString()} to {targetProp.Type.ToDisplayString()}.");
            }
            if (targetProp.Type.SpecialType != SpecialType.System_String)
            {
                if (fallback is not null && !TryFormatTypedLiteral(fallback, targetProp.Type, out _))
                    return Reject("fallback-conversion", "FallbackValue needs a WPF type conversion.");
                if (targetNull is not null && !TryFormatTypedLiteral(targetNull, targetProp.Type, out _))
                    return Reject("null-conversion", "TargetNullValue needs a WPF type conversion.");
            }
        }

        if (!CanNameElement(element, dataTemplateRoot, context))
            return Reject("namescope", "The element is inside a control with its own XAML namescope and has no x:Name.");
        if (probeSelection) return true;
        var elementName = EnsureElementName(element);
        var entry = new DirectEntry(
            element,
            attribute,
            elementName,
            targetOwner,
            targetProp.Name,
            targetProp.Type,
            sourceType,
            steps,
            OneTime: effectiveMode == "OneTime",
            TwoWay: twoWayKind,
            DebounceMilliseconds: debounceMs,
            StringFormat: stringFormat,
            TargetNullValue: targetNull,
            FallbackValue: fallback,
            FormatNumber: formatNumber,
            BoolToVisibility: boolToVisibility);

        if (!RegisterEntry(entry, dataTemplateRoot, sourceType)) return false;
        if (!entry.OneTime && context.Notifications is { } notifications)
            for (var i = 0; i < steps.Length; i++)
                notifications.Observe(assignment, steps[i].Property, i == 0 ? sourceType : steps[i - 1].PropertyType);
        // Direct paths bypass BindAttribute. Preserve editor references on the same traversal.
        if (context.NativePathQuery?.RecordPathProperty is { } record)
            for (var i = 0; i < steps.Length; i++)
                record(assignment, i, steps.Length, steps[i].Property);
        return true;
    }

    // Only ordinary panel children share a guaranteed event route. Deferred content,
    // popups and custom controls can introduce an independent tree or namescope.
    private static XElement? FindNamedTextBox(XElement target, string name, BindingContext context)
    {
        if (WpfElementSource.Resolve(name, context, out var exact, out _)?.ToDisplayString() !=
                "System.Windows.Controls.TextBox" || !exact)
            return null;
        foreach (var parent in target.Ancestors())
        {
            if (parent.Name.Namespace != Presentation) return null;
            if (parent.Parent is null && parent.Name.LocalName is "UserControl" or "Window" or "Page") break;
            if (parent.Name.LocalName is not ("StackPanel" or "Grid" or "DockPanel" or "WrapPanel" or "Canvas" or "UniformGrid"))
                return null;
        }
        return target.Parent!.Elements(Presentation + "TextBox").FirstOrDefault(box =>
            ((string?)box.Attribute(Xaml + "Name") ?? (string?)box.Attribute("Name")) == name);
    }

    private bool TryPlanExpression(
        XamlObjectNode node,
        INamedTypeSymbol targetOwner,
        XamlPropertyAssignment assignment,
        BindingContext context,
        bool inControlTemplate,
        bool inOtherDeferredScope)
    {
        if (inControlTemplate || !context.Document.IsClassBacked || context.DataType is not { } sourceType)
            return Reject("template-or-untyped", "Control templates and untyped scopes use WPF.");
        if (assignment.IsAttached || assignment.Condition is not null || assignment.XmlNamespace.Length != 0)
            return Reject("attached-property", "Attached properties use WPF.");
        if (!WpfExpressionBinding.IsCandidate(assignment, context) &&
            !WpfExpressionOptions.ContainsMarker(assignment.Value, context))
            return false;
        if (!elementsByLocation.TryGetValue((node.Line, node.Column), out var element) || element.Document is null)
            return false;
        if (!attributesByLocation.TryGetValue((assignment.Line, assignment.Column), out var attribute) || attribute.Parent is null)
        {
            attribute = element.Attribute(assignment.PropertyName);
            if (attribute is null || attribute.Parent is null)
                return false;
        }
        if (element.Parent is null)
            return false;

        if (!TryBinderRoot(element, sourceType, context.SnapshotSource, assignment.PropertyName,
                inOtherDeferredScope, out var dataTemplateRoot)) return false;

        var targetProp = TypeMemberFinder.FindProperty(targetOwner, assignment.PropertyName);
        if (targetProp is null || targetProp.IsStatic || targetProp.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
            return false;
        if (targetProp.Name == "ItemsSource" &&
            (SelectionProperties.Any(name => FindPropertyAttribute(element, name) is not null) || RequiresWpfItemsSource(element, targetOwner, context)))
            return Reject("list-expression", "A list expression with a selection, search or filter uses WPF.");

        if (!WpfExpressionBinding.TryAnalyzeForDirectBinding(assignment, targetProp.Type, context, ActiveBranches, ProfileBranches, out var expression) ||
            expression.ResultType is not { } resultType || resultType.IsRefLikeType || resultType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return Reject("multi-binding", expression.FallbackReason ?? "WPF evaluates this expression against the target property type.");
        if (!CanNameElement(element, dataTemplateRoot, context))
            return Reject("namescope", "The element is inside a control with its own XAML namescope and has no x:Name.");

        return RegisterExpression(assignment, context, targetOwner, targetProp.Name, targetProp.Type,
            element, attribute, dataTemplateRoot, sourceType, expression);
    }

    // An implicit style on an ancestor need not appear on the target or
    // anywhere in its ancestry. Let WPF follow that context at the host.
    private static bool MayRedirectConditionalContext(XElement element)
    {
        if (element.Name.LocalName == "ResourceDictionary") return element.Attribute("Source") is not null;
        if (element.Name.LocalName == "Style")
            return element.Attribute("BasedOn") is not null || element.Elements().Any(e => e.Name.LocalName == "Style.BasedOn");
        var property = element.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter.Property");
        var name = (element.Attribute("Property")?.Value ?? property?.Value)?.Trim();
        return property?.HasElements == true || string.IsNullOrEmpty(name) ||
            name![0] == '{' || AfterDot(name) == "DataContext";
    }

    // Only eager ContentControl hosts in the view namescope can use the view
    // session. The style still owns the Template and Visibility setters.
    internal bool TryConditionalGuard(XAttribute directive, INamedTypeSymbol host, XamlPropertyAssignment assignment,
        string code, BindingContext context)
    {
        if (!ActiveBranches || mayRedirectConditionalContext || !context.CompiledBindingsAllowed || context.SnapshotSource ||
            context.NativePathQuery is { SupportsEditor310: false } || context.DataType is not { } sourceType ||
            directive.Parent is not { Parent: not null } element || !SharesBinderSource(element, null, sourceType) ||
            !CanNameElement(element, null, context)) return false;
        foreach (var ancestor in element.AncestorsAndSelf().TakeWhile(a => a.Parent is not null))
            if (ancestor.Name.Namespace != Presentation || ancestor.Name.LocalName is "ContentPresenter" or "ControlTemplate" or "DataTemplate" ||
                ancestor.Attributes().Any(a => !a.IsNamespaceDeclaration && AfterDot(a.Name.LocalName) is "DataContext" or "Style") ||
                ancestor.Elements().Any(e => e.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal))) return false;
        var boolean = context.Compilation.GetSpecialType(SpecialType.System_Boolean);
        if (!WpfExpressionBinding.TryAnalyzeForDirectBinding(assignment, boolean, context.WithoutElementNames(),
                ActiveBranches, ProfileBranches, out var expression, code) || expression.Branches is null) return false;
        return RegisterExpression(assignment, context, host, assignment.PropertyName, boolean, element, directive,
            null, sourceType, expression, conditionalGuard: true);
    }

    private bool RegisterExpression(XamlPropertyAssignment assignment, BindingContext context, INamedTypeSymbol targetOwner,
        string targetName, ITypeSymbol targetType, XElement element, XAttribute attribute, XElement? dataTemplateRoot,
        INamedTypeSymbol sourceType, WpfExpressionBinding.DirectExpressionCapture expression, bool conditionalGuard = false)
    {
        var elementName = EnsureElementName(element);
        var entry = new DirectEntry(
            element,
            attribute,
            elementName,
            targetOwner,
            targetName,
            targetType,
            sourceType,
            ImmutableArray<DirectStep>.Empty,
            OneTime: false,
            TwoWay: TwoWayKind.None,
            DebounceMilliseconds: 0,
            StringFormat: null,
            TargetNullValue: null,
            FallbackValue: null,
            ExpressionCode: expression.ExpressionCode,
            ExpressionResultType: expression.ResultType,
            ExpressionObservedProperties: expression.ObservedRootProperties,
            ExpressionUsesCulture: expression.UsesCulture,
            ExpressionFollowsLanguage: expression.FollowsLanguage,
            Branches: expression.Branches)
        {
            ProfilePredicate = expression.ProfilePredicate,
            MeasuredBranches = expression.MeasuredBranches,
            IsConditionalGuard = conditionalGuard,
            PreservesInputs = expression.PreservedBranches is not null
        };

        if (!RegisterEntry(entry, dataTemplateRoot, sourceType)) return false;
        if (expression.NotificationPaths is { } paths)
            context.Notifications?.ObserveExpression(assignment, sourceType, paths, expression.PreservedBranches);
        return true;
    }

    private bool TryBinderRoot(XElement element, INamedTypeSymbol sourceType, bool snapshot, string property,
        bool deferred, out XElement? root)
    {
        root = snapshot ? WpfNativeSnapshotScope.DirectRoot(element) : FindEnclosingDataTemplateRoot(element);
        if (snapshot && (root is null || deferred || property == "DataContext"))
            return Reject("source-scope", "The snapshot requires a stock panel in the view's namescope.");
        if (root is null && deferred || !SharesBinderSource(element, root, sourceType))
            return Reject("source-scope", "The element has its own DataContext, or it is inside a deferred scope.");
        return true;
    }

    // A session listens to one DataContext on the view, snapshot panel or template root.
    // Child contexts can change independently, even when the CLR type is identical.
    private bool SharesBinderSource(XElement element, XElement? templateRoot, INamedTypeSymbol sourceType)
    {
        for (var current = element; current.Parent is not null && current != templateRoot; current = current.Parent)
        {
            if (contextBoundaries.Contains(current))
                return false;
        }
        return templateRoot is not null || rootEntries.Count == 0 ||
            SymbolEqualityComparer.Default.Equals(rootEntries[0].SourceType, sourceType);
    }

    private static XAttribute? FindPropertyAttribute(XElement element, string propertyName) =>
        element.Attributes().FirstOrDefault(a =>
            a.Name.NamespaceName is "" or WpfXmlNamespaces.Presentation or
                "clr-namespace:System.Windows.Controls;assembly=PresentationFramework" or
                "clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework" &&
            AfterDot(a.Name.LocalName) == propertyName);

    private bool RegisterEntry(DirectEntry entry, XElement? dataTemplateRoot, INamedTypeSymbol sourceType)
    {
        if (registeredAttributes.Contains(entry.Attribute))
            return true;
        if (dataTemplateRoot is not null)
        {
            if (!templateGroups.TryGetValue(dataTemplateRoot, out var group))
            {
                group = new TemplateGroup(dataTemplateRoot, sourceType);
                templateGroups.Add(dataTemplateRoot, group);
                orderedTemplateGroups.Add(group);
            }
            if (!SymbolEqualityComparer.Default.Equals(group.RowType, sourceType))
                return false;
            group.Entries.Add(entry);
        }
        else
        {
            rootEntries.Add(entry);
        }
        registeredAttributes.Add(entry.Attribute);
        return true;
    }

    internal static bool TryFormatTypedLiteral(string raw, ITypeSymbol targetType, out string csharpExpr)
    {
        var trimmed = raw.Trim();
        csharpExpr = string.Empty;
        if (targetType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            targetType = nullable.TypeArguments[0];
        switch (targetType.SpecialType)
        {
            case SpecialType.System_Boolean:
                if (bool.TryParse(trimmed, out var b)) { csharpExpr = b ? "true" : "false"; return true; }
                return false;
            case SpecialType.System_Int32:
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                { csharpExpr = i.ToString(CultureInfo.InvariantCulture); return true; }
                return false;
            case SpecialType.System_Int64:
                if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                { csharpExpr = l.ToString(CultureInfo.InvariantCulture) + "L"; return true; }
                return false;
            case SpecialType.System_Double:
                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    csharpExpr = double.IsNaN(d) ? "double.NaN"
                        : double.IsPositiveInfinity(d) ? "double.PositiveInfinity"
                        : double.IsNegativeInfinity(d) ? "double.NegativeInfinity"
                        : d.ToString("R", CultureInfo.InvariantCulture) + "d";
                    return true;
                }
                return false;
            case SpecialType.System_Single:
                if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
                {
                    csharpExpr = float.IsNaN(f) ? "float.NaN"
                        : float.IsPositiveInfinity(f) ? "float.PositiveInfinity"
                        : float.IsNegativeInfinity(f) ? "float.NegativeInfinity"
                        : f.ToString("R", CultureInfo.InvariantCulture) + "f";
                    return true;
                }
                return false;
            case SpecialType.System_Decimal:
                if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var m))
                { csharpExpr = m.ToString(CultureInfo.InvariantCulture) + "m"; return true; }
                return false;
        }
        if (targetType.TypeKind == TypeKind.Enum)
        {
            var member = targetType.GetMembers(trimmed).OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue);
            if (member is not null)
            {
                csharpExpr = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." +
                    (SyntaxFacts.GetKeywordKind(member.Name) == SyntaxKind.None ? "" : "@") + member.Name;
                return true;
            }
        }
        return false;
    }

    internal void Apply(XElement root, string localPrefix, string rootBinderClassName, Func<int, string> templateBinderClassName)
    {
        var attachNs = root.GetNamespaceOfPrefix(localPrefix);
        if (rootEntries.Count > 0)
        {
            foreach (var entry in rootEntries)
            {
                if (entry.IsConditionalGuard) continue; // Already expanded into a style Trigger.
                if (entry.Attribute.Parent is not null) entry.Attribute.Remove();
                else if (entry.Element.Attribute(entry.TargetPropertyName) is { } rewritten) rewritten.Remove();
            }
            if (attachNs is not null)
                root.SetAttributeValue(attachNs + (rootBinderClassName + ".Attach"), "True");
        }

        for (var i = 0; i < orderedTemplateGroups.Count; i++)
        {
            var group = orderedTemplateGroups[i];
            foreach (var entry in group.Entries)
            {
                if (entry.Attribute.Parent is not null) entry.Attribute.Remove();
                else if (entry.Element.Attribute(entry.TargetPropertyName) is { } rewritten) rewritten.Remove();
            }
            if (attachNs is not null && group.RootElement.Parent is not null)
                group.RootElement.SetAttributeValue(attachNs + (templateBinderClassName(i) + ".Attach"), "True");
        }
    }

    private static XElement? FindEnclosingDataTemplateRoot(XElement element)
    {
        var current = element;
        while (current.Parent is { } parent)
        {
            if (parent.Name == Presentation + "DataTemplate" || parent.Name == Presentation + "HierarchicalDataTemplate")
                return current;
            if (parent.Name == Presentation + "ControlTemplate" || parent.Name == Presentation + "Style")
                return null;
            current = parent;
        }
        return null;
    }

    internal static string[] ChangeEvents(TwoWayKind kind) => kind switch
    {
        TwoWayKind.TextBoxLostFocus => ["LostFocus"],
        TwoWayKind.TextBoxPropertyChanged => ["TextChanged"],
        TwoWayKind.ToggleButtonChecked => ["Checked", "Unchecked", "Indeterminate"],
        TwoWayKind.RangeBaseValue => ["ValueChanged"],
        TwoWayKind.SelectorSelectedItem or TwoWayKind.SelectorSelectedIndex or TwoWayKind.SelectorSelectedValue => ["SelectionChanged"],
        TwoWayKind.DatePickerSelectedDate => ["SelectedDateChanged"],
        TwoWayKind.ExpanderExpanded => ["Expanded", "Collapsed"],
        _ => []
    };

    private static readonly string[] SelectionProperties = { "SelectedItem", "SelectedValue", "SelectedIndex" };

    // WPF rejects names on content nested in a control that XAML itself defines (MC3093).
    // Such a control loads its own namescope, so generated names cannot reach its content.
    private static bool CanNameElement(XElement element, XElement? templateRoot, BindingContext context)
    {
        if (element.Attribute(Xaml + "Name") is not null || element.Attribute("Name") is not null) return true;
        for (var current = element; current != templateRoot && current.Parent is { Parent: not null } parent; current = parent)
        {
            if (parent.Name.LocalName.IndexOf('.') >= 0 || parent.Name.Namespace == Presentation) continue;
            var type = TypeResolver.ResolveTypeSymbol(parent.Name.NamespaceName, parent.Name.LocalName,
                ImmutableArray<string>.Empty, context);
            // Generated code is absent here. A partial class can have a XAML half.
            if (type is null || type.AllInterfaces.Any(i => i.ToDisplayString() == "System.Windows.Markup.IComponentConnector") ||
                HasPartialSource(type)) return false;
        }
        return true;
    }

    private static bool HasPartialSource(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is { DeclaringSyntaxReferences.IsEmpty: false }; current = current.BaseType)
            if (current.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is
                    Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax declaration &&
                    declaration.Modifiers.Any(SyntaxKind.PartialKeyword))) return true;
        return false;
    }

    private string EnsureElementName(XElement element)
    {
        if (element.Attribute(Xaml + "Name") is { Value.Length: > 0 } existingXName)
            return existingXName.Value;
        if (element.Attribute("Name") is { Value.Length: > 0 } existingName)
            return existingName.Value;

        string candidate;
        do
        {
            candidate = "__tx_d" + syntheticCounter++;
        } while (!usedNames.Add(candidate));

        element.SetAttributeValue(Xaml + "Name", candidate);
        return candidate;
    }

    private static TwoWayKind ResolveTwoWayKind(
        INamedTypeSymbol targetOwner,
        IPropertySymbol targetProp,
        ITypeSymbol sourceLeafType,
        string? updateTrigger,
        int debounceMs)
    {
        if (targetProp.Name == "Text" && InheritsFrom(targetOwner, "System.Windows.Controls.TextBox") &&
            sourceLeafType.SpecialType == SpecialType.System_String)
        {
            if (string.Equals(updateTrigger, "PropertyChanged", StringComparison.Ordinal))
                return TwoWayKind.TextBoxPropertyChanged;
            if (string.IsNullOrEmpty(updateTrigger) ||
                string.Equals(updateTrigger, "Default", StringComparison.Ordinal) ||
                string.Equals(updateTrigger, "LostFocus", StringComparison.Ordinal))
                return TwoWayKind.TextBoxLostFocus;
            return TwoWayKind.None;
        }

        if (debounceMs > 0 || updateTrigger is not (null or "" or "Default" or "PropertyChanged"))
            return TwoWayKind.None;

        if (targetProp.Name == "IsChecked" && InheritsFrom(targetOwner, "System.Windows.Controls.Primitives.ToggleButton") &&
            (sourceLeafType.SpecialType == SpecialType.System_Boolean ||
             (sourceLeafType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n &&
              n.TypeArguments[0].SpecialType == SpecialType.System_Boolean)))
            return TwoWayKind.ToggleButtonChecked;

        if (targetProp.Name == "Value" && InheritsFrom(targetOwner, "System.Windows.Controls.Primitives.RangeBase") &&
            sourceLeafType.SpecialType == SpecialType.System_Double)
            return TwoWayKind.RangeBaseValue;

        if (targetProp.Name == "SelectedItem" && InheritsFrom(targetOwner, "System.Windows.Controls.Primitives.Selector") &&
            sourceLeafType.IsReferenceType)
            return TwoWayKind.SelectorSelectedItem;

        if (targetProp.Name == "SelectedIndex" && InheritsFrom(targetOwner, "System.Windows.Controls.Primitives.Selector") &&
            sourceLeafType.SpecialType == SpecialType.System_Int32)
            return TwoWayKind.SelectorSelectedIndex;

        if (targetProp.Name == "SelectedValue" && InheritsFrom(targetOwner, "System.Windows.Controls.Primitives.Selector") &&
            sourceLeafType.IsReferenceType)
            return TwoWayKind.SelectorSelectedValue;

        if (targetProp.Name == "SelectedDate" && InheritsFrom(targetOwner, "System.Windows.Controls.DatePicker") &&
            sourceLeafType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nd &&
            nd.TypeArguments[0].ToDisplayString() == "System.DateTime")
            return TwoWayKind.DatePickerSelectedDate;

        if (targetProp.Name == "IsExpanded" && InheritsFrom(targetOwner, "System.Windows.Controls.Expander") &&
            sourceLeafType.SpecialType == SpecialType.System_Boolean)
            return TwoWayKind.ExpanderExpanded;

        // Popup raises Closed after its animation, so its events are too late to write IsOpen.
        return TwoWayKind.None;
    }

    private bool TryParseDirectBind(
        string raw,
        BindingContext context,
        out string path,
        out string? mode,
        out string? updateTrigger,
        out int debounceMs,
        out string? stringFormat,
        out string? targetNull,
        out string? fallback,
        out bool validateNotifyErrors,
        out string? namedSource)
    {
        namedSource = null;
        validateNotifyErrors = true;
        path = string.Empty;
        mode = null;
        updateTrigger = null;
        debounceMs = 0;
        stringFormat = null;
        targetNull = null;
        fallback = null;

        var trimmed = raw.Trim();
        if (trimmed.Length < 4 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
            return false;

        var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
        var space = inner.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0) return false;

        var head = inner.Substring(0, space);
        var colon = head.IndexOf(':');
        if (colon >= 0)
        {
            var prefix = head.Substring(0, colon);
            var ext = head.Substring(colon + 1);
            if (ext != "Bind") return false;
            if (!context.XmlNamespaces.TryGetValue(prefix, out var ns) || !WpfXmlNamespaces.IsTypedXaml(ns))
                return false;
        }
        else
        {
            if (!context.ImplicitExtensions || head != "Bind")
                return false;
        }

        var argsText = inner.Substring(space).Trim();
        // Leave escaped literals to the full markup parser. Stripping quotes alone
        // would preserve the slash and change the meaning of escaped braces.
        if (argsText.IndexOf('\\') >= 0)
            return Reject("binding-syntax", "WPF handles escaped characters in this binding.");
        var parts = SplitTopLevelArgs(argsText);
        if (parts.Count == 0) return false;

        var hasDebounce = false;
        HashSet<string>? named = null;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0) return false;
            var eq = FindTopLevelEquals(part);
            if (eq < 0)
            {
                if (i != 0 || path.Length > 0) return false;
                path = Unquote(part);
                continue;
            }
            var key = part.Substring(0, eq).Trim();
            if (parts.Count > 2 && !(named ??= new(StringComparer.Ordinal)).Add(key)) return false;
            var rawValue = part.Substring(eq + 1).Trim();
            if (WpfCompiledBinding.HasUnclosedQuote(rawValue)) return false;
            var val = Unquote(rawValue);
            switch (key)
            {
                case "Path":
                    if (path.Length > 0) return false;
                    path = val;
                    break;
                case "ElementName":
                    if (!SyntaxFacts.IsValidIdentifier(val)) return false;
                    namedSource = val;
                    break;
                case "Mode":
                    if (val.Length == 0) return false;
                    mode = val;
                    break;
                case "UpdateSourceTrigger":
                    if (val.Length == 0) return false;
                    updateTrigger = val;
                    break;
                case "Debounce":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out debounceMs) || debounceMs < 0)
                        return false;
                    hasDebounce = true;
                    break;
                // WPF Delay does not imply PropertyChanged. Preserve native timing and validation.
                case "Delay":
                    return Reject("delay", "WPF preserves the update trigger and timing specified by Delay.");
                case "ValidatesOnNotifyDataErrors" when string.Equals(val, "False", StringComparison.OrdinalIgnoreCase):
                    validateNotifyErrors = false;
                    break;
                case "ValidatesOnNotifyDataErrors":
                case "ValidatesOnDataErrors":
                case "ValidatesOnExceptions":
                case "NotifyOnValidationError":
                    return Reject("validation", $"WPF handles the {key} option.");
                case "Converter":
                case "ConverterCulture":
                case "ConverterParameter":
                    return Reject("converter", "WPF applies the converter and its culture and handles converter return values.");
                case "RelativeSource":
                    return Reject("relative-source", "WPF resolves the relative source at runtime.");
                case "StringFormat":
                    if (val.StartsWith("{", StringComparison.Ordinal))
                        return Reject("composite-format", "WPF handles StringFormat values that start with a brace.",
                            "For a single format such as {0:N2}, use StringFormat=N2.");
                    stringFormat = val;
                    break;
                case "TargetNullValue":
                    if (val.StartsWith("{", StringComparison.Ordinal)) return false;
                    targetNull = val;
                    break;
                case "FallbackValue":
                    if (val.StartsWith("{", StringComparison.Ordinal)) return false;
                    fallback = val;
                    break;
                default:
                    return Reject("binding-option", $"WPF handles the {key} option.");
            }
        }

        if (hasDebounce)
        {
            if (updateTrigger is not (null or "PropertyChanged")) return false;
            updateTrigger = "PropertyChanged";
        }
        if (path.StartsWith("#", StringComparison.Ordinal))
        {
            if (namedSource is not null || context.NativePathQuery?.SupportsEditor311 == false ||
                !WpfElementSource.TrySplitPath(path, out var source, out var memberPath)) return false;
            namedSource = source;
            path = memberPath;
        }
        return path.Length > 0 && path != ".";
    }

    internal static bool TryResolveSteps(
        INamedTypeSymbol sourceType,
        string rawPath,
        Compilation compilation,
        out ImmutableArray<DirectStep> steps)
    {
        steps = ImmutableArray<DirectStep>.Empty;
        if (rawPath.IndexOfAny(['[', ']', '(', ')', ' ', '\t', '?']) >= 0)
            return false;

        var segments = rawPath.Split('.');
        if (segments.Length == 0) return false;

        var inpc = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
        var builder = ImmutableArray.CreateBuilder<DirectStep>(segments.Length);
        ITypeSymbol current = sourceType;
        foreach (var seg in segments)
        {
            if (seg.Length == 0 || !SyntaxFacts.IsValidIdentifier(seg))
                return false;
            if (current is not INamedTypeSymbol namedCurrent)
                return false;
            // C# member lookup stops at a hiding declaration, even a non-property.
            var membersByName = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(namedCurrent)
                .Select(type => type.GetMembers(seg)).FirstOrDefault(members => !members.IsEmpty);
            var prop = membersByName.IsDefaultOrEmpty ? null : membersByName.OfType<IPropertySymbol>().FirstOrDefault();
            if (prop is null || !WpfCompiledBinding.IsSupportedPathProperty(prop, allowSetterOnly: false) ||
                IsObsoleteError(prop) || IsObsoleteError(prop.GetMethod!) ||
                namedCurrent.TypeKind == TypeKind.Interface && namedCurrent.GetMembers(seg).IsEmpty &&
                    namedCurrent.AllInterfaces.Count(type => !type.GetMembers(seg).IsEmpty) > 1)
                return false;
            var notifies = inpc is not null && Implements(current, inpc);
            // A dependency property can change through SetValue alone, even on
            // an object that uses INPC for its ordinary CLR properties.
            if ((!notifies || WpfCompiledBinding.IsAmbientDependencyObject(namedCurrent, compilation)) &&
                WpfCompiledBinding.HasNativeSignal(namedCurrent, prop, compilation))
                return false;
            var hasSetter = prop.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } setter && !IsObsoleteError(setter);
            builder.Add(new DirectStep(prop, notifies, hasSetter));
            current = prop.Type;
        }

        steps = builder.ToImmutable();
        return true;
    }

    private static bool CanFormatNumber(SpecialType source, string? format)
    {
        if (format is null)
            return source is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;

        return format.Length > 0 && !format.Contains("{") && !format.Contains("}") &&
            source is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single or
                SpecialType.System_Int32 or SpecialType.System_Int64;
    }

    private static bool HasTypeConverterAttribute(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute"))
                return true;
        return false;
    }

    private static bool IsTemporalType(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_DateTime ||
        type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }, Name: "DateTimeOffset" or "DateOnly" or "TimeOnly" };

    private bool RejectSourceFormat(ITypeSymbol source, string? format, string mode, INamedTypeSymbol targetOwner)
    {
        var type = WpfExpressionPaths.UnwrapNullable(source);
        if (type.SpecialType == SpecialType.System_Object)
            return Reject("source-format", "The source is declared as object. WPF inspects its runtime type and handles Binding.DoNothing and UnsetValue.");
        if (type.TypeKind == TypeKind.Enum && HasTypeConverterAttribute(type))
            return Reject("source-format", $"WPF handles the custom TypeConverter on {type.Name}.");
        if (format is null && IsTemporalType(type))
            return Reject("source-format", $"WPF preserves the default {type.Name} text, including its handling of minimum values.",
                "Set StringFormat if you want a specific date or time format.");
        if (format is not null)
        {
            if (mode == "OneTime")
                return Reject("source-format", "WPF applies StringFormat to this OneTime binding. Direct formatting requires OneWay.");
            if (!InheritsFrom(targetOwner, "System.Windows.FrameworkElement"))
                return Reject("source-format", "Direct StringFormat requires a FrameworkElement target to track its Language.");
            if (format.IndexOf('{') >= 0 && !Emission.WpfNativeDirectBindingEmitter.TryParseSingleCompositeFormat(format, out _, out _, out _))
                return Reject("source-format", "Direct composite formatting requires a single {0} or {0:format} placeholder without alignment.");
            return Reject("source-format", $"WPF applies this StringFormat to {source.ToDisplayString()} values.");
        }
        return Reject("source-format", $"WPF converts {source.ToDisplayString()} values to text.");
    }

    private static bool CanDirectFormatString(ITypeSymbol source, string? format, string effectiveMode, INamedTypeSymbol targetOwner)
    {
        var underlying = source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : source;
        if (format is null)
        {
            if (underlying.TypeKind == TypeKind.Enum)
                return !HasTypeConverterAttribute(underlying);
            if (underlying.SpecialType is SpecialType.System_Boolean or SpecialType.System_Int32 or SpecialType.System_Int64)
                return true;
            // WPF preserves the time for DateTime, even at midnight. Its converters
            // for DateTimeOffset, DateOnly and TimeOnly can suppress minimum values.
            if (effectiveMode == "OneWay" &&
                underlying.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_DateTime)
                return InheritsFrom(targetOwner, "System.Windows.FrameworkElement");
            return false;
        }
        if (format.Length == 0 || format.IndexOf('\\') >= 0) return false;
        if (effectiveMode != "OneWay" || !InheritsFrom(targetOwner, "System.Windows.FrameworkElement")) return false;
        var isFormattable = underlying.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double || IsTemporalType(underlying);
        var isPlain = underlying.SpecialType is SpecialType.System_String or SpecialType.System_Boolean ||
            (underlying.TypeKind == TypeKind.Enum && !HasTypeConverterAttribute(underlying));
        if (!isFormattable && !isPlain) return false;
        if (format.IndexOf('{') < 0 && format.IndexOf('}') < 0) return isFormattable;
        // Single-placeholder composite format with non-brace prefix (e.g. "Total: {0:N2} kr", "Status: {0}")
        if (format.StartsWith("{", StringComparison.Ordinal)) return false;
        if (!Emission.WpfNativeDirectBindingEmitter.TryParseSingleCompositeFormat(format, out _, out var directSpec, out _)) return false;
        return directSpec is null || isFormattable;
    }

    private static bool IsObsoleteError(ISymbol member) =>
        member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
            a.ConstructorArguments.Length == 2 && a.ConstructorArguments[1].Value is true);

    private static bool HasDependencyProperty(INamedTypeSymbol targetOwner, string propertyName)
    {
        var prop = TypeMemberFinder.FindProperty(targetOwner, propertyName);
        if (prop is null) return false;
        var fieldName = propertyName + "Property";
        return prop.ContainingType.GetMembers(fieldName).OfType<IFieldSymbol>().Any(f => f.IsStatic &&
            f.DeclaredAccessibility == Accessibility.Public &&
            f.Type.ToDisplayString() == "System.Windows.DependencyProperty");
    }

    private static bool IsDirectlyAssignable(ITypeSymbol source, ITypeSymbol target, Compilation compilation)
    {
        if (target.SpecialType == SpecialType.System_String)
            return true;
        if (SymbolEqualityComparer.Default.Equals(source, target))
            return true;
        if (target.SpecialType == SpecialType.System_Object)
            return true;
        var conversion = compilation.ClassifyConversion(source, target);
        return conversion.IsImplicit && (conversion.IsIdentity || conversion.IsReference || conversion.IsNumeric || conversion.IsNullable);
    }

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol iface) =>
        SymbolEqualityComparer.Default.Equals(type, iface) ||
        type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iface));

    private INamedTypeSymbol?[]? selectionStyleTargets;

    private static string AfterDot(string name) => name.Substring(name.LastIndexOf('.') + 1);

    private static bool IsSelection(string property) => property == "Text" || SelectionProperties.Contains(property);

    private static INamedTypeSymbol? SelectionStyleTarget(XElement setter, BindingContext context)
    {
        var style = setter.Parent;
        if (style?.Name == Presentation + "Style.Setters") style = style.Parent;
        // A trigger or template setter can address another object. Without a
        // proven target, keep the collection and selection together on WPF.
        if (style?.Name != Presentation + "Style" || setter.Attribute("TargetName") is not null)
            return null;
        return WpfNativeCompactStyles.ResolveTarget(style, context.WithXmlNamespaces(context.Document.RootObject.XmlNamespaces));
    }

    private bool RequiresWpfItemsSource(XElement element, INamedTypeSymbol targetOwner, BindingContext context)
    {
        // WPF writes the old selection and text back when a direct list changes first. That clears the previous model.
        if (element.Elements().Any(child => IsSelection(AfterDot(child.Name.LocalName)))) return true;
        if (element.Attributes().Any(attr => AfterDot(attr.Name.LocalName) == "Text" &&
            attr.Value.TrimStart().StartsWith("{", StringComparison.Ordinal))) return true;
        // A TextBlock.Text setter cannot select an item in a ListBox on the same page.
        selectionStyleTargets ??= element.Document!.Descendants()
            .Where(setter => setter.Name.LocalName == "Setter" &&
                (string?)setter.Attribute("Property") is { } property && IsSelection(AfterDot(property.Trim())) &&
                (setter.Elements().Any() || (string?)setter.Attribute("Value") is { } bound && bound.TrimStart().StartsWith("{", StringComparison.Ordinal)))
            .Select(setter => SelectionStyleTarget(setter, context)).ToArray();
        foreach (var target in selectionStyleTargets)
            if (target is null || TypeMemberFinder.IsSameOrDerivedFrom(targetOwner, target)) return true;

        // Filtering and search temporarily replace ItemsSource and need its binding to survive reload.
        if (targetOwner.Name == "DataGrid")
            foreach (var child in element.Elements())
                if (HasColumnQuery(child) || child.Name.LocalName == "DataGrid.Columns" && child.Elements().Any(HasColumnQuery))
                    return true;

        static bool Enabled(XAttribute? option) => bool.TryParse(option?.Value, out var enabled) && enabled;
        static bool HasColumnQuery(XElement column) => column.Name.LocalName == "Column" &&
            (column.Attribute("Sort") is not null || column.Attribute("Filter") is not null ||
             column.Attribute("FilterMin") is not null || column.Attribute("FilterMax") is not null ||
             Enabled(column.Attribute("FilterHeader")));
        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            var local = attr.Name.LocalName;
            if (targetOwner.Name == "DataGrid" && local is ("FilterHeaders" or "DataGrid.FilterHeaders") && Enabled(attr))
                return true;
            if (local.StartsWith("Items.", StringComparison.Ordinal) ||
                local is "ComboBox.Searchable" or "Searchable" or "Search" or "Filter" or "SortBy" or "GroupBy" or "QuerySource" or "QueryPlan")
                return true;
        }
        return false;
    }

    private static bool InheritsFrom(INamedTypeSymbol type, string fullName)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == fullName) return true;
        return false;
    }

    private static List<string> SplitTopLevelArgs(string text)
    {
        var result = new List<string>();
        var start = 0;
        var quote = '\0';
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
            if (ch is '\'' or '"') quote = ch;
            else if (ch == '{') depth++;
            else if (ch == '}') depth--;
            else if (ch == ',' && depth == 0) { result.Add(text.Substring(start, i - start)); start = i + 1; }
        }
        result.Add(text.Substring(start));
        return result;
    }

    private static int FindTopLevelEquals(string text)
    {
        var quote = '\0';
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
            if (ch is '\'' or '"') quote = ch;
            else if (ch == '{') depth++;
            else if (ch == '}') depth--;
            else if (ch == '=' && depth == 0) return i;
        }
        return -1;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && ((value[0] == '\'' && value[value.Length - 1] == '\'') || (value[0] == '"' && value[value.Length - 1] == '"'))
            ? value.Substring(1, value.Length - 2)
            : value;
}
