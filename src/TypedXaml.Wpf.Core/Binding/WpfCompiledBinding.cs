using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Explicit compiler-only, typed property access with native WPF binding lifetime.</summary>
internal static class WpfCompiledBinding
{
    internal const string BindingKind = "TypedOneWay";
    internal const string TwoWayBindingKind = "TypedTwoWay";
    private static readonly MarkupExpressionParser Parser = new();

    internal readonly record struct BoundValueType(ITypeSymbol Type, CSharpCompilation Compilation,
        IPropertySymbol? Property = null, bool ReadOnlyBinding = false);

    private sealed record PathStep(ITypeSymbol Receiver, ITypeSymbol ValueType, IPropertySymbol? Property, string? IndexArgument, bool UseName = false);

    private enum ColumnUse
    {
        None,
        Primary,
        PrimaryMultiBindingChild,
        Clipboard,
        HyperlinkLabel
    }

    private static bool IsMarker(MarkupExtensionInfo markup, BindingContext context, string? attribute = null)
        => markup.Name == "Bind" && WpfMarkupExtensionSemantics.IsImplicitExtension(markup.Name, attribute, context) ||
            XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var local) &&
            local == "Bind" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    internal static bool IsDirectMarker(string raw, BindingContext context)
        => IsDirectMarker(raw, context, out _);

    internal static bool IsDirectMarker(string raw, BindingContext context, out MarkupExtensionInfo markup)
        => Parser.TryParseMarkupExtension(raw.Trim(), out markup) && IsMarker(markup, context, raw);

    internal static bool HasElementName(string raw, BindingContext context)
        => IsDirectMarker(raw, context, out var markup) && HasElementName(markup);

    internal static bool HasExplicitSource(string raw, BindingContext context)
        => IsDirectMarker(raw, context, out var markup) &&
            (HasElementName(markup) || markup.NamedArguments.ContainsKey("RelativeSource"));

    private static bool HasElementName(MarkupExtensionInfo markup) =>
        markup.NamedArguments.ContainsKey("ElementName") || ReadPath(markup).StartsWith("#", StringComparison.Ordinal);

    internal static bool HasElementShorthand(string raw) =>
        raw.IndexOf('#') >= 0 && Parser.TryParseMarkupExtension(raw.Trim(), out var markup) &&
        ReadPath(markup).StartsWith("#", StringComparison.Ordinal);

    private static string ReadPath(MarkupExtensionInfo markup)
    {
        var path = markup.PositionalArguments.Length == 1 ? markup.PositionalArguments[0] :
            markup.NamedArguments.TryGetValue("Path", out var namedPath) ? namedPath : "";
        return XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
    }

    internal static bool IsTransferNotificationOption(string? name)
        => name is "NotifyOnSourceUpdated" or "NotifyOnTargetUpdated";

    internal static bool ContainsMarker(string raw, BindingContext context, bool nested = false)
        => Parser.TryParseMarkupExtension(raw.Trim(), out var markup) &&
            (IsMarker(markup, context, nested ? null : raw) ||
             markup.Arguments.Any(argument => ContainsMarker(argument.RawValue ?? argument.Value, context, nested: true)));

    internal static bool IsDeferredScope(INamedTypeSymbol? type, BindingContext context)
        => new[] { "System.Windows.Style", "System.Windows.ResourceDictionary", "System.Windows.Controls.DataGridColumn" }
            .Any(name => type is not null && context.Compilation.GetTypeByMetadataName(name) is { } expected &&
                TypeMemberFinder.IsSameOrDerivedFrom(type, expected));

    public static bool TryBind(XamlPropertyAssignment assignment, INamedTypeSymbol targetOwner, string targetProperty,
        bool attached, INamedTypeSymbol? targetObjectType, BindingContext context, out string expression,
        out string bindingKind, bool allowTwoWay = false, Action<BoundValueType>? captureValueType = null,
        bool followDataContext = false)
        => TryBindCore(assignment, targetOwner, targetProperty, attached, targetObjectType, context,
            requiresDependencyPropertyTarget: true, allowTwoWay, out expression, out _, out bindingKind,
            captureValueType: captureValueType, followDataContext: followDataContext);

    internal static void BindOwningView(MarkupExtensionInfo markup, XamlPropertyAssignment assignment,
        INamedTypeSymbol targetOwner, string targetProperty, bool attached, INamedTypeSymbol targetObjectType,
        BindingContext context, WpfNativeOwningViewBindings.Source source, out string expression, out string bindingKind) =>
        BindCore(markup, assignment, targetOwner, targetProperty, attached, targetObjectType, context,
            requiresDependencyPropertyTarget: true, allowTwoWay: true, out expression, out _, out bindingKind,
            owningViewSource: source);

    internal static void BindTemplatedParent(MarkupExtensionInfo markup, XamlPropertyAssignment assignment,
        INamedTypeSymbol targetOwner, string targetProperty, bool attached, INamedTypeSymbol targetObjectType,
        BindingContext context, INamedTypeSymbol templateParentType, out string expression, out string bindingKind) =>
        BindCore(markup, assignment, targetOwner, targetProperty, attached, targetObjectType, context,
            requiresDependencyPropertyTarget: true, allowTwoWay: true, out expression, out _, out bindingKind,
            templateParentType: templateParentType);

    // Field chooses its editor from runtime annotations. Validate only the literal
    // model path here, using the same member lookup and completion as a read binding.
    internal static void ValidateFieldPath(XamlPropertyAssignment assignment, BindingContext context)
    {
        if (context.DataType is null || !context.CompiledBindingsAllowed ||
            assignment.Value.StartsWith("{", StringComparison.Ordinal)) return;
        if (string.IsNullOrWhiteSpace(assignment.Value))
        {
            Report(context, assignment.Line, assignment.Column, "Field.Bind requires a property path.");
            return;
        }
        var segments = assignment.Value.Split('.');
        if (segments.Any(part => !SyntaxFacts.IsValidIdentifier(part)))
        {
            Report(context, assignment.Line, assignment.Column, "Field.Bind requires a dotted property path.");
            return;
        }
        if (!TryResolvePath(segments, null, context, false, false, false, "OneTime", true,
                out _, out _, out var error, out _, out _, out _, context.NativePathQuery))
            Report(context, assignment.Line, assignment.Column, "Field.Bind '" + assignment.Value + "': " + error);
    }

    internal static void ValidateEditors(XamlObjectNode grid, BindingContext context, INamedTypeSymbol? model)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var editor in grid.ChildObjects.Concat(grid.PropertyElements
                     .Where(p => p.PropertyName is "Editors" or "PropertyGrid.Editors").SelectMany(p => p.ObjectValues)))
        {
            if (editor.XmlTypeName != "Editor" || editor.XmlNamespace != WpfNativeImplicitProperties.ControlsNamespace)
                continue;
            var target = editor.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "For" && p.XmlNamespace.Length == 0);
            if (target == null || string.IsNullOrWhiteSpace(target.Value))
            {
                Report(context, editor.Line, editor.Column, "Editor.For requires a property name.");
                continue;
            }
            var name = target.Value;
            if (name.StartsWith("{", StringComparison.Ordinal)) continue;
            if (!names.Add(name))
                Report(context, target.Line, target.Column, $"Duplicate Editor.For '{name}'.");
            else if (!SyntaxFacts.IsValidIdentifier(name))
                Report(context, target.Line, target.Column, $"Editor.For '{name}' requires a single property name.");
            else if (model != null && model.SpecialType != SpecialType.System_Object &&
                     !TryResolvePath(new[] { name }, null, context.WithDataType(model), false, false, false, "OneTime", true,
                         out _, out _, out var error, out _, out _, out _, context.NativePathQuery))
                Report(context, target.Line, target.Column, $"Editor.For '{name}': {error}");
        }
    }

    private static bool IsEditableColumnType(ITypeSymbol type, bool formatted = false, bool supportsGrid35 = true)
    {
        var value = WpfExpressionPaths.UnwrapNullable(type);
        if (formatted) return IsTemporalColumn(value) || supportsGrid35 && IsNumericColumn(value);
        return value.SpecialType is SpecialType.System_String or SpecialType.System_Boolean || IsNumericColumn(value) ||
            value.TypeKind == TypeKind.Enum || IsTemporalColumn(value);
    }

    internal static bool IsNumericColumn(ITypeSymbol value) => value.SpecialType is
        SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
        SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
        SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;

    internal static bool IsTemporalColumn(ITypeSymbol value) =>
        value.SpecialType == SpecialType.System_DateTime ||
        value is { TypeKind: TypeKind.Struct, Name: "DateOnly" or "TimeOnly" or "TimeSpan" or "DateTimeOffset" } &&
        value.ContainingNamespace.ToDisplayString() == "System" && !value.Locations.Any(location => location.IsInSource);

    internal enum ColumnEdit { None, Standard, Lookup, Template }

    internal static bool TryBindColumn(XamlPropertyAssignment list, string name, TextSpan span,
        BindingContext context, ColumnEdit edit, out ITypeSymbol type, out string expression, string? columnFormat = null,
        bool implicitPagedValue = false)
    {
        // A notifying row stays live. A plain row (for example an immutable record)
        // is read again when WPF recycles the cell for a different data item.
        var live = IsReadSource(context.DataType!, requiresNotifications: true, explicitSource: false);
        // A custom template edits the row itself. Check that the row can be edited,
        // but never write through the generated display TextBlock.
        var editable = edit != ColumnEdit.None;
        var mode = editable ? "TwoWay" : live ? "OneWay" : "OneTime";
        var parts = name.Split('.');
        // Resolve and generate the complete slot path. Only authored segments
        // have a source span for diagnostics, corrections and navigation.
        var firstAuthored = implicitPagedValue ? 1 : 0;
        // A writable path can traverse a getter-only or non-notifying object. WPF
        // still observes every notifying receiver and rereads the path after editing.
        var resolved = TryResolvePath(parts, null, context, live && !editable, false, false, mode, false,
            out var steps, out _, out var error, out var suggestion, out var missingMember, out var pathCompilation,
            context.NativePathQuery, editableColumn: edit == ColumnEdit.Standard, formattedColumn: columnFormat is not null,
            implicitPagedValue: implicitPagedValue);
        if (resolved && editable)
        {
            var leaf = steps[steps.Count - 1];
            error = edit == ColumnEdit.Standard && !IsEditableColumnType(leaf.ValueType)
                ? "Editable columns require a string, Boolean, number, enum, date or time property. Use Editor or a native WPF column for other types."
                : GetWriteFailure(context, leaf, name, mode, null, explicitSource: false, ambientDependencyPath: false);
        }
        if (!resolved || error is not null)
        {
            if (context.NativePathQuery is { ProbeMember: { } marker } query && parts[parts.Length - 1] == marker)
            {
                if (implicitPagedValue && parts.Length == 2)
                {
                    foreach (var property in context.DataType!.GetMembers().OfType<IPropertySymbol>())
                        if (WpfNativePaging.IsSlotMember(property.Name) && IsSupportedPathProperty(property, false) &&
                            property.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                            query.Members!.Add(property.Name);
                }
                query.Members!.ExceptWith(list.Value.Split(',').Select(part => part.Trim()));
                query.Members.ExceptWith(query.Members.Where(member => member.StartsWith("@", StringComparison.Ordinal)).ToArray());
            }
            var authored = implicitPagedValue ? name.Substring("Value.".Length) : name;
            var diagnostic = Report(context, list.Line, list.Column, "Column '" + authored + "': " + error);
            // Bind and Lookup carry individual paths. The comma-separated
            // Columns shorthand cannot be edited as a single binding path.
            if (list.PropertyName is "Bind" or "Lookup" && missingMember is { } missing && missing.SegmentIndex >= firstAuthored)
            {
                var start = span.Start;
                for (var i = firstAuthored; i < missing.SegmentIndex; i++) start += parts[i].Length + 1;
                span = new TextSpan(start, parts[missing.SegmentIndex].Length);
                if (list.PropertyName is "Bind" or "Lookup" && context.NativePathQuery?.Corrections is { } corrections && suggestion is { } fix &&
                    !fix.NewMember.StartsWith("@", StringComparison.Ordinal))
                {
                    // FindTypoFix prepares the edited page again, including setter and type checks.
                    corrections.Add(new WpfNativePathCorrection(list.Line, list.Column, list.Value,
                        fix.SegmentIndex - firstAuthored, fix.OldMember, fix.NewMember, fix.IsPrefixCompletion));
                }
            }
            context.RecordAttributeValueSpan?.Invoke(diagnostic, list, span);
            type = null!;
            expression = string.Empty;
            return false;
        }

        var location = new WpfAuthoredLocation(context.Document.FilePath, list.Line, list.Column);
        if (edit == ColumnEdit.Template)
        {
            editable = false;
            mode = live ? "OneWay" : "OneTime";
        }
        var accessors = new List<string>(steps.Count);
        var segments = new string[steps.Count];
        var position = span.Start;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var property = step.Property!;
            if (i >= firstAuthored)
            {
                if (live) context.Notifications?.Observe(list, property, step.Receiver, new TextSpan(position, parts[i].Length));
                context.NativePathQuery?.RecordExpressionProperty?.Invoke(list, new TextSpan(position, parts[i].Length), property);
                position += parts[i].Length + 1;
            }
            if (step.UseName)
            {
                segments[i] = property.Name;
            }
            else
            {
                segments[i] = "(" + accessors.Count.ToString(CultureInfo.InvariantCulture) + ")";
                accessors.Add(EmitObservedProperty((INamedTypeSymbol)step.Receiver, property,
                    editable && i == steps.Count - 1, location, context));
            }
        }
        type = steps[steps.Count - 1].ValueType;
        // Lookup compares row and choice properties resolved in separate Roslyn snapshots.
        if (list.PropertyName is "Bind" or "Lookup" &&
            WpfValidationTargetTypes.TryMap(type, pathCompilation, context.Compilation, out var mapped))
            type = mapped;
        // Validate and generate the setter above. Let WPF choose OneWay for TextBlock.Text
        // and TwoWay for TextBox.Text instead of installing a writer on every display cell.
        var unwrappedColumnType = WpfExpressionPaths.UnwrapNullable(type);
        var isSingleSelectEnum = unwrappedColumnType.TypeKind == TypeKind.Enum &&
            !unwrappedColumnType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
        if (edit == ColumnEdit.Standard &&
            unwrappedColumnType.SpecialType != SpecialType.System_Boolean && !isSingleSelectEnum)
            mode = "Default";
        var format = string.Join(".", segments);
        var pathArgs = accessors.Count == 0 ? "" : ", " + string.Join(", ", accessors);
        // WPF converts nonempty text with the editor's Language. Map a cleared
        // numeric editor back to null before the numeric converter rejects "".
        var nullableNumber = edit == ColumnEdit.Standard &&
            type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            IsNumericColumn(unwrappedColumnType);
        expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode." + mode +
            (editable ? ", ValidatesOnExceptions = true" : "") +
            (nullableNumber ? ", TargetNullValue = string.Empty" : "") +
            (columnFormat is null ? "" : ", StringFormat = " + CodeGenUtilities.EscapeStringLiteral("{0:" + columnFormat + "}")) +
            ", Path = new global::System.Windows.PropertyPath(\"" + format + "\"" + pathArgs + ") }";
        return true;
    }

    internal static bool TryBindNativeColumn(XamlPropertyAssignment assignment, XamlObjectNode node,
        INamedTypeSymbol? columnType, BindingContext context, out string expression, out string sortPath, out string bindingKind)
    {
        expression = string.Empty;
        sortPath = string.Empty;
        bindingKind = BindingKind;
        if (!context.Document.IsClassBacked &&
            (!context.CompiledBindingsAllowed || !WpfDataGridRowType.CanUseInferredRowType(
                assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace, columnType, context)))
            return false;

        if (WpfDataGridRowType.IsClipboardContentBindingProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, columnType, context))
        {
            // ClipboardContentBinding is independent of a column's display and sort path.
            return TryBindCore(assignment, columnType!, "ClipboardContentBinding", false, columnType, context,
                requiresDependencyPropertyTarget: false, allowTwoWay: true, out expression, out _, out bindingKind,
                columnUse: ColumnUse.Clipboard, allowDeferredPathCorrection: true);
        }

        if (WpfDataGridRowType.IsHyperlinkContentBindingProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, columnType, context))
        {
            // WPF uses the label only for display. Sort and the URI editor use Binding.
            return TryBindCore(assignment, columnType!, "ContentBinding", false, columnType, context,
                requiresDependencyPropertyTarget: false, allowTwoWay: true, out expression, out _, out bindingKind,
                columnUse: ColumnUse.HyperlinkLabel, allowDeferredPathCorrection: true);
        }

        var bindingMember = WpfDataGridRowType.GetPrimaryBindingMember(assignment.PropertyName, assignment.XmlNamespace,
            node.XmlNamespace, columnType, context);
        if (bindingMember is null) return false;

        // WPF stores this BindingBase and applies it to each generated cell.
        if (!TryBindCore(assignment, columnType!, bindingMember,
                false, columnType, context, requiresDependencyPropertyTarget: false, allowTwoWay: true,
                out expression, out sortPath, out bindingKind, columnUse: ColumnUse.Primary, allowDeferredPathCorrection: true,
                deferredLiteralTarget: WpfDataGridRowType.GetCheckBoxCellLiteralTarget(node, columnType, bindingMember, context)))
            return false;

        // WPF sorts by the effective binding. A subclass can supply a virtual binding at runtime.
        if (bindingMember != "Binding" && sortPath.Length != 0 &&
            (!WpfDataGridRowType.IsExactComboBoxColumn(columnType, context) || HasHigherPriorityBinding(bindingMember)))
            sortPath = string.Empty;
        return true;

        bool HasHigherPriorityBinding(string member) => member switch
        {
            "TextBinding" => HasComboBoxBinding("SelectedItemBinding") || HasComboBoxBinding("SelectedValueBinding"),
            "SelectedValueBinding" => HasComboBoxBinding("SelectedItemBinding"),
            _ => false
        };

        bool HasComboBoxBinding(string member) =>
            node.PropertyAssignments.Any(value => WpfDataGridRowType.GetComboBoxBindingMember(value.PropertyName,
                value.XmlNamespace, node.XmlNamespace, columnType, context) == member &&
                (value.Condition is not null || !IsNullMarkup(value.Value))) ||
            node.PropertyElements.Any(value => WpfDataGridRowType.GetComboBoxBindingMember(value.PropertyName,
                value.XmlNamespace, node.XmlNamespace, columnType, context.WithXmlNamespaces(value.XmlNamespaces)) == member &&
                (value.Condition is not null || value.ObjectValues.Length != 1 ||
                 value.ObjectValues[0] is not { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Null" }));

        bool IsNullMarkup(string raw) =>
            Parser.TryParseMarkupExtension(raw.Trim(), out var markup) && markup.Arguments.IsEmpty &&
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Null;
    }

    // These DPs are generated after semantic analysis. The caller has checked the host
    // and validates the path's result against the generated property type.
    internal static void BindControlTarget(MarkupExtensionInfo markup, XamlPropertyAssignment assignment,
        INamedTypeSymbol host, string property, BindingContext context, out string expression,
        out string bindingKind, Action<BoundValueType> captureValueType, Func<BoundValueType, bool>? acceptsLeaf = null) =>
        BindCore(markup, assignment, host, property, false, host, context,
            requiresDependencyPropertyTarget: true, allowTwoWay: property == "SelectedItem", out expression, out _, out bindingKind,
            captureValueType: captureValueType, generatedControlTarget: true, acceptsLeaf: acceptsLeaf);

    internal static bool TryBindNativeTrigger(XamlPropertyAssignment assignment, INamedTypeSymbol owner,
        BindingContext context, out string expression)
        // The caller has identified a native read sink on a directly owned trigger or condition.
        => TryBindCore(assignment, owner, "Binding", false, owner, context,
            requiresDependencyPropertyTarget: false, allowTwoWay: false, out expression, out _, out _);

    internal static bool TryBindNativeTrigger(XamlPropertyAssignment assignment, INamedTypeSymbol owner,
        BindingContext context, out string expression, out ITypeSymbol? valueType)
    {
        ITypeSymbol? captured = null;
        var ok = TryBindCore(assignment, owner, "Binding", false, owner, context,
            requiresDependencyPropertyTarget: false, allowTwoWay: false, out expression, out _, out _,
            // The binding path can belong to a validation snapshot. Match and Switch
            // inspect its type alongside declarations from the original compilation.
            captureValueType: bound => captured = ReferenceEquals(bound.Compilation, context.Compilation)
                ? bound.Type
                : WpfValidationTargetTypes.TryMap(bound.Type, bound.Compilation, context.Compilation, out var mapped)
                    ? mapped : null);
        valueType = captured;
        return ok;
    }

    internal static bool TryBindNativeDeferredRead(XamlPropertyAssignment assignment, XamlObjectNode node,
        INamedTypeSymbol owner, string propertyName, ITypeSymbol propertyType, INamedTypeSymbol? lookupType,
        BindingContext context, INamedTypeSymbol? inferredGridViewRowType, out string expression)
    {
        expression = string.Empty;
        var isGridViewDisplay = propertyName == "DisplayMemberBinding" &&
            (context.Document.IsClassBacked || inferredGridViewRowType is not null);
        if (propertyName != "ItemsSource" && !isGridViewDisplay)
            return false;

        if (!WpfKnownTypeResolver.TryResolve(
                isGridViewDisplay ? "System.Windows.Controls" : "System.Windows",
                isGridViewDisplay ? "GridViewColumn" : "HierarchicalDataTemplate",
                context.Compilation, out var expectedOwner) ||
            !SymbolEqualityComparer.Default.Equals(owner, expectedOwner) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Data", "BindingBase", context.Compilation, out var bindingBase) ||
            !SymbolEqualityComparer.Default.Equals(propertyType, bindingBase))
            return false;

        // Do not accept a foreign unqualified attribute or a qualified owner
        // resolved only by falling back to the default presentation namespace.
        if (assignment.XmlNamespace.Length != 0 &&
            (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(assignment.PropertyName, out var ownerToken, out _) ||
             !SymbolEqualityComparer.Default.Equals(lookupType, TypeResolver.ResolveTypeSymbol(assignment.XmlNamespace,
                 ownerToken, ImmutableArray<string>.Empty, context))))
            return false;

        // WPF stores the binding and applies it to each generated item or cell.
        // A GridView cell reads from its row; the surrounding view's type is unrelated.
        if (isGridViewDisplay)
            context = WpfNativeGridViewRowType.WithDisplayBindingRow(context, node, inferredGridViewRowType);

        return TryBindCore(assignment, owner, propertyName, false, null, context,
            requiresDependencyPropertyTarget: false, allowTwoWay: false, out expression, out _, out _,
            allowDeferredPathCorrection: isGridViewDisplay);
    }

    // Format arguments read the current DataContext exactly like a typed OneWay binding.
    // Keep the enclosing Loc assignment so diagnostics and navigation refer to its real XML.
    internal static string BindLocalizationArgument(XamlPropertyAssignment assignment, TextSpan span, BindingContext context)
    {
        var path = assignment.Value.Substring(span.Start, span.Length);
        var markup = new MarkupExtensionInfo("Bind", ImmutableArray.Create(path),
            ImmutableDictionary<string, string>.Empty.Add("Mode", "OneWay"),
            ImmutableArray.Create(new MarkupExtensionArgument(null, path, false, 0),
                new MarkupExtensionArgument("Mode", "OneWay", true, 1)));
        BindCore(markup, assignment, null, "Bindings", false, null, context, requiresDependencyPropertyTarget: false,
            allowTwoWay: false, out var expression, out _, out _, argumentPath: span);
        return expression;
    }

    internal static void BindNativeCollectionChild(XamlPropertyAssignment path,
        ImmutableArray<XamlPropertyAssignment> assignments, BindingContext context,
        bool allowTwoWay, bool retainClipboardWriter, ITypeSymbol? deferredLiteralTarget,
        bool defaultChildWritesSource, out string expression, out string bindingKind)
    {
        // Pass object attributes as structured values so XML text is never reparsed as markup arguments.
        var arguments = assignments.Select((assignment, index) =>
            new MarkupExtensionArgument(assignment.PropertyName, assignment.Value, true, index)).ToImmutableArray();
        var named = assignments.ToImmutableDictionary(assignment => assignment.PropertyName, assignment => assignment.Value,
            StringComparer.Ordinal);
        var markup = new MarkupExtensionInfo("Bind", ImmutableArray<string>.Empty, named, arguments);
        BindCore(markup, path, null, "Bindings", false, null, context, requiresDependencyPropertyTarget: false,
            allowTwoWay, out expression, out _, out bindingKind,
            columnUse: retainClipboardWriter ? ColumnUse.PrimaryMultiBindingChild : ColumnUse.None,
            objectAttributes: assignments, deferredLiteralTarget: deferredLiteralTarget,
            defaultChildWritesSource: defaultChildWritesSource);
    }

    private static bool TryBindCore(XamlPropertyAssignment assignment, INamedTypeSymbol targetOwner, string targetProperty,
        bool attached, INamedTypeSymbol? targetObjectType, BindingContext context, bool requiresDependencyPropertyTarget,
        bool allowTwoWay, out string expression, out string sortPath, out string bindingKind,
        ColumnUse columnUse = ColumnUse.None, Action<BoundValueType>? captureValueType = null,
        bool allowDeferredPathCorrection = false, ITypeSymbol? deferredLiteralTarget = null, bool followDataContext = false)
    {
        if (Parser.TryParseMarkupExtension(assignment.Value.Trim(), out var markup) &&
            IsMarker(markup, context, assignment.Value))
            return BindCore(markup, assignment, targetOwner, targetProperty, attached, targetObjectType, context,
                requiresDependencyPropertyTarget, allowTwoWay, out expression, out sortPath, out bindingKind,
                columnUse, captureValueType: captureValueType, allowDeferredPathCorrection: allowDeferredPathCorrection,
                deferredLiteralTarget: deferredLiteralTarget, followDataContext: followDataContext);
        expression = string.Empty;
        sortPath = string.Empty;
        bindingKind = BindingKind;
        return false;
    }

    private static bool BindCore(MarkupExtensionInfo markup, XamlPropertyAssignment assignment, INamedTypeSymbol? targetOwner,
        string targetProperty, bool attached, INamedTypeSymbol? targetObjectType, BindingContext context,
        bool requiresDependencyPropertyTarget, bool allowTwoWay, out string expression, out string sortPath, out string bindingKind,
        ColumnUse columnUse = ColumnUse.None, ImmutableArray<XamlPropertyAssignment> objectAttributes = default,
        Action<BoundValueType>? captureValueType = null, bool allowDeferredPathCorrection = false,
        ITypeSymbol? deferredLiteralTarget = null, bool defaultChildWritesSource = false,
        WpfNativeOwningViewBindings.Source? owningViewSource = null, INamedTypeSymbol? templateParentType = null,
        bool followDataContext = false, bool generatedControlTarget = false, Func<BoundValueType, bool>? acceptsLeaf = null,
        TextSpan? argumentPath = null)
    {
        var objectForm = !objectAttributes.IsDefault;
        sortPath = string.Empty;
        bindingKind = BindingKind;
        expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneWay }";
        // BindBack itself requests a write, including on targets where WPF defaults
        // to OneWay. An authored mode or scope default remains authoritative.
        var hasBindBack = markup.NamedArguments.TryGetValue("BindBack", out var bindBack);
        var defaultMode = context.NativeBindingDefaults.Mode ?? (hasBindBack ? "TwoWay" : allowTwoWay ? "Default" : "OneWay");
        var mode = markup.NamedArguments.TryGetValue("Mode", out var modeText)
            ? XamlQuotedValueSemantics.TrimAndUnquote(modeText).Trim() : defaultMode;
        // Tree selection replaces a scalar. Multiple selection only mutates the existing collection.
        if (generatedControlTarget && targetProperty == "SelectedItem")
        {
            if (mode == "Default") mode = "TwoWay";
        }
        else if (generatedControlTarget && (!markup.NamedArguments.ContainsKey("Mode") ||
            mode == "Default" || targetProperty == "SelectedItems" && mode == "TwoWay"))
            mode = "OneWay";
        var defaultWritesSource = mode == "Default" && allowTwoWay &&
            (defaultChildWritesSource || requiresDependencyPropertyTarget && targetObjectType is not null && (attached
                ? IsStockSelectorSelectionTarget(assignment, targetObjectType, context)
                : IsStockEditableTarget(targetObjectType, targetProperty, context.Compilation)));
        var authoredPath = ReadPath(markup);
        var path = authoredPath;
        if (context.SnapshotSource && mode is "Default" or "OneWay" && !defaultWritesSource && !objectForm &&
            !generatedControlTarget && !hasBindBack && context.NativeBindingDefaults.Mode is null &&
            owningViewSource is null && templateParentType is null && !markup.NamedArguments.ContainsKey("Mode") &&
            !HasExplicitSource(assignment.Value, context) && WpfNativeSnapshotScope.IsSnapshotRead(path, context))
            mode = "OneTime";
        var requiresNotifications = mode is not ("OneTime" or "OneWayToSource");
        var writesSource = mode is "TwoWay" or "OneWayToSource";
        // WPF clones the effective clipboard binding as TwoWay during paste.
        // A direct primary OneWay binding makes the cell read-only. An editable
        // MultiBinding is cloned with its children, including OneWay children.
        var allowsSourceOptions = writesSource || mode == "Default" || columnUse == ColumnUse.Clipboard;
        var canWriteSource = allowsSourceOptions || columnUse == ColumnUse.PrimaryMultiBindingChild ||
            (columnUse == ColumnUse.Primary && mode == "OneTime");
        string? failure = mode switch
        {
            "OneWay" or "OneTime" => null,
            "TwoWay" when allowTwoWay => null,
            "TwoWay" when targetOwner is null => "Mode=TwoWay requires a compiled child of a Native binding collection on a supported dependency property or column.",
            "TwoWay" => "Mode=TwoWay requires a supported Native dependency-property binding or DataGrid column binding.",
            "OneWayToSource" when allowTwoWay &&
                (requiresDependencyPropertyTarget || targetOwner is null || columnUse is ColumnUse.Primary or ColumnUse.Clipboard) => null,
            "OneWayToSource" => "Mode=OneWayToSource requires a direct dependency-property binding, writable binding collection child, or supported DataGrid binding in Native XAML.",
            "Default" when allowTwoWay => null,
            "Default" => "Mode=Default requires a direct dependency-property binding, a supported DataGrid column binding, or a supported binding collection child in Native XAML.",
            _ => "Use Mode=Default, Mode=OneWay, Mode=OneTime, Mode=TwoWay, or Mode=OneWayToSource on a supported Native target."
        };
        var elementShorthand = path.StartsWith("#", StringComparison.Ordinal) && !objectForm &&
            owningViewSource is null && templateParentType is null && argumentPath is null &&
            IsMarker(markup, context, assignment.Value);
        if (elementShorthand)
        {
            if (context.NativePathQuery?.SupportsEditor311 == false)
                failure ??= "Use ElementName with this version of TypedXaml.";
            else if (markup.NamedArguments.Keys.Any(key => key is "ElementName" or "RelativeSource" or "Source"))
                failure ??= "A #Name.Path binding already selects its source. Omit ElementName, RelativeSource and Source.";
            else
            {
                if (requiresDependencyPropertyTarget && targetObjectType is not null)
                    WpfElementSource.CompleteName(path, context);
                // Keep the authored assignment intact for source spans and use the same namescope,
                // source proof and WPF emission as an explicit ElementName option.
                if (WpfElementSource.TrySplitPath(path, out var elementName, out var memberPath))
                {
                    markup = markup with { NamedArguments = markup.NamedArguments.Add("ElementName", elementName) };
                    path = memberPath;
                }
                else failure ??= "Use #Name.Path to read a property of a named element in this page.";
            }
        }
        var explicitSource = WpfExplicitBindingSource.TryResolve(markup, targetObjectType, context,
            requiresDependencyPropertyTarget, out var sourceType, out var sourceOption, out var sourceError, out var exactNamedSource);
        if (owningViewSource is { } lexicalSource)
        {
            explicitSource = true;
            sourceType = lexicalSource.Receiver;
        }
        else if (templateParentType is not null)
        {
            explicitSource = true;
            sourceType = templateParentType;
            sourceOption = WpfExplicitBindingSource.TemplatedParentOption;
        }
        if (explicitSource)
        {
            failure ??= sourceError;
            context = context.WithDataType(sourceType);
            // Stock WPF observes dependency properties and explicit sources using its native paths.
            requiresNotifications = false;
        }
        if (requiresNotifications && !explicitSource && !attached && !hasBindBack && !writesSource &&
            targetProperty == "DataContext" && context.NativeBindingArguments is not null &&
            context.DataType is { } parent && WpfNativeSnapshotScope.IsFixedFeed(parent, path, context))
            requiresNotifications = false;
        if (hasBindBack)
        {
            if (!allowTwoWay || !requiresDependencyPropertyTarget || !context.Document.IsClassBacked ||
                explicitSource || attached || context.NativeBindingArguments is null)
                failure ??= "BindBack requires a direct Native dependency-property binding to a typed DataContext.";
            else if (mode != "TwoWay" && !defaultWritesSource)
                failure ??= "BindBack requires a TwoWay binding. Set Mode=TwoWay.";
            else if (markup.NamedArguments.Keys.Any(name => name is "Converter" or "ConverterParameter" or "ConverterCulture"))
                failure ??= "BindBack cannot be combined with converter options.";
        }
        var hasIndexers = !hasBindBack && path.IndexOf('[') >= 0;
        var startsWithIndexer = hasIndexers && path[0] == '[';
        var dataType = context.DataType;
        var ambientDependencyPath = !explicitSource && !hasBindBack && !hasIndexers && requiresDependencyPropertyTarget &&
            context.NativeBindingArguments is not null && dataType is not null &&
            IsAmbientDependencyObject(dataType, context.Compilation);
        var nativeSourcePath = explicitSource || ambientDependencyPath;
        if (ambientDependencyPath) requiresNotifications = false;
        ITypeSymbol? registeredTarget = null;
        if (context.Compilation.Language != LanguageNames.CSharp ||
            !context.Document.IsClassBacked && context.NativeTemplateFactoryOwner is null)
            failure ??= "This prototype requires a C# class-backed generated view.";
        else if (!context.CompiledBindingsAllowed)
            failure ??= "This deferred resource, style or column target requires native Binding.";
        else if (dataType is null)
            failure ??= "This scope requires an explicit, resolvable x:DataType; use Binding for dynamic contexts.";
        else if (!startsWithIndexer && !IsReadSource(dataType, requiresNotifications, nativeSourcePath) &&
            !(requiresNotifications && !nativeSourcePath && !hasBindBack && !hasIndexers &&
              TypeMemberFinder.FindProperty(dataType, path.Split('.')[0]) is { } first &&
              HasNativeSignal(dataType, first, context.Compilation)))
            failure ??= explicitSource
                ? "The selected WPF source must have a statically resolvable CLR type; use Binding for dynamic sources."
                : "x:DataType must be an ordinary reference-type " +
                  (requiresNotifications ? "INotifyPropertyChanged " : "") + "source; use Binding for providers or collections.";
        else if (requiresDependencyPropertyTarget &&
            (targetObjectType is null || context.Compilation.GetTypeByMetadataName("System.Windows.DependencyObject") is not { } dependencyObject ||
             !TypeMemberFinder.IsSameOrDerivedFrom(targetObjectType, dependencyObject) ||
             !generatedControlTarget && !HasWritableDependencyProperty(targetOwner!, targetProperty, attached, context, out registeredTarget)))
            failure ??= "The target must be a writable dependency property; deferred BindingBase and CLR value sinks are not supported.";


        if (markup.PositionalArguments.Length > 1 || markup.PositionalArguments.Length != 0 && markup.NamedArguments.ContainsKey("Path"))
            failure ??= "Specify exactly one property, using either the positional argument or Path.";
        string[] memberNames = Array.Empty<string>();
        string? indexedAccess = null;
        if (hasIndexers)
        {
            if (context.NativeBindingArguments is null || !requiresDependencyPropertyTarget)
                failure ??= "Typed indexers require a direct dependency-property binding in Native XAML.";
            else
            {
                // Preserve C# string escapes before the generic markup parser's XAML unescaping.
                var raw = markup.Arguments.FirstOrDefault(argument => !argument.IsNamed ||
                    string.Equals(argument.Name, "Path", StringComparison.OrdinalIgnoreCase)).RawValue ?? path;
                var rawPath = XamlQuotedValueSemantics.TrimAndUnquote(raw).Trim();
                if (elementShorthand && WpfElementSource.TrySplitPath(rawPath, out _, out var rawMemberPath))
                    rawPath = rawMemberPath;
                if (!WpfCompiledIndexer.TryParse(rawPath, startsWithIndexer, out indexedAccess))
                    failure ??= "Use a single nonnegative integer or double-quoted string literal in each indexer.";
            }
        }
        else if (!hasBindBack && !TryParsePath(path, out memberNames))
            failure ??= "Use a dotted chain of readable properties; conditional access, calls and operators require another binding form.";
        if (markup.Arguments.Where(argument => argument.IsNamed).GroupBy(argument => argument.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            failure ??= "Repeated options are not supported.";
        var options = new List<string>();
        if (sourceOption is not null) options.Add(sourceOption);
        var stockOptions = context.NativeStockBindings is not null && requiresDependencyPropertyTarget && !objectForm &&
            !hasIndexers && !hasBindBack && owningViewSource is null
            ? new List<string>()
            : null;
        if (stockOptions is not null && explicitSource)
        {
            if (markup.NamedArguments.TryGetValue("ElementName", out var name))
            {
                var elementName = XamlQuotedValueSemantics.TrimAndUnquote(name).Trim();
                if (SyntaxFacts.IsValidIdentifier(elementName))
                    stockOptions.Add("ElementName=" + elementName);
                else
                    stockOptions = null;
            }
            else if (sourceOption == WpfExplicitBindingSource.SelfOption)
                stockOptions.Add("RelativeSource={RelativeSource Self}");
            else if (sourceOption == WpfExplicitBindingSource.TemplatedParentOption)
                stockOptions.Add("RelativeSource={RelativeSource TemplatedParent}");
            else
                stockOptions = null;
        }
        // Aggregate children and column bindings inherit their editor's transfer policy.
        // A local Debounce already implies PropertyChanged and overrides the view default.
        if (requiresDependencyPropertyTarget && allowsSourceOptions &&
            context.NativeBindingDefaults.UpdateSourceTrigger is { } defaultTrigger &&
            !markup.NamedArguments.ContainsKey("UpdateSourceTrigger") && !markup.NamedArguments.ContainsKey("Debounce"))
            AddUpdateSourceTrigger(defaultTrigger);

        List<(int Position, string Name, string Value)>? nativeArguments = null;
        var fallbackTarget = requiresDependencyPropertyTarget && targetOwner is not null &&
            (markup.NamedArguments.ContainsKey("FallbackValue") || markup.NamedArguments.ContainsKey("TargetNullValue"))
            ? WpfBindingLiteral.ResolveTargetType(targetOwner, targetProperty, context) : deferredLiteralTarget;
        XamlPropertyAssignment? failedReplacement = null;
        // ImmutableDictionary enumeration can differ across compiler processes.
        // Options are literals; emit a stable order without changing evaluation.
        foreach (var option in markup.Arguments.Where(option => option.IsNamed).OrderBy(option => option.Name, StringComparer.Ordinal))
        {
            var name = option.Name!;
            var isFallbackOption = name is "FallbackValue" or "TargetNullValue";
            var isConversionOption = name is "Converter" or "ConverterParameter";
            var isLiteralOption = IsLiteralValueOption(name);
            if (!objectForm && (isLiteralOption || name == "ConverterParameter") &&
                HasUnclosedQuote(option.RawValue ?? option.Value))
            {
                SetOptionFailure(option, name + " has an unterminated quoted value.");
                continue;
            }
            // Quotes inside an XML attribute are data. Only markup-extension
            // arguments use quotes to delimit a literal value.
            var preserveXmlValue = objectForm && (isConversionOption || isLiteralOption);
            var value = preserveXmlValue ? option.Value :
                isFallbackOption || name is "StringFormat" or "ConverterParameter" ? WpfBindingLiteral.ReadMarkupText(option) :
                XamlQuotedValueSemantics.TrimAndUnquote(option.Value);
            if (name is "Path" or "Mode" or "ElementName" or "RelativeSource" or "BindBack") continue;
            if (allowsSourceOptions && name == "UpdateSourceTrigger")
            {
                if (WpfBindingOptions.IsUpdateSourceTrigger(value))
                    AddUpdateSourceTrigger(value);
                else
                    failure ??= "UpdateSourceTrigger must be Default, PropertyChanged, LostFocus or Explicit.";
                continue;
            }
            if (allowsSourceOptions && (name == "Delay" || name == "Debounce" && context.NativeBindingArguments is not null))
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay) || delay < 0)
                {
                    failure ??= name + " requires a nonnegative 32-bit integer in milliseconds.";
                    continue;
                }
                if (name == "Debounce")
                {
                    if (markup.NamedArguments.ContainsKey("Delay"))
                    {
                        failure ??= "Debounce cannot be combined with Delay.";
                        continue;
                    }
                    if (markup.NamedArguments.TryGetValue("UpdateSourceTrigger", out var trigger))
                    {
                        if (XamlQuotedValueSemantics.TrimAndUnquote(trigger) != "PropertyChanged")
                        {
                            failure ??= "Debounce requires UpdateSourceTrigger=PropertyChanged.";
                            continue;
                        }
                    }
                    else
                        AddUpdateSourceTrigger("PropertyChanged");
                }
                var literalDelay = delay.ToString(CultureInfo.InvariantCulture);
                options.Add("Delay = " + literalDelay);
                stockOptions?.Add("Delay=" + literalDelay);
                continue;
            }
            if (IsTransferNotificationOption(name) ||
                name == "IsAsync" && context.NativeBindingArguments is not null ||
                name is ("ValidatesOnDataErrors" or "ValidatesOnNotifyDataErrors" or "NotifyOnValidationError") &&
                    (allowsSourceOptions || context.NativeBindingArguments is not null) ||
                allowsSourceOptions && name == "ValidatesOnExceptions")
            {
                if (bool.TryParse(value, out var flag))
                {
                    var literalFlag = flag ? "true" : "false";
                    options.Add(name + " = " + literalFlag);
                    stockOptions?.Add(name + "=" + literalFlag);
                }
                else
                    failure ??= "Option '" + name + "' requires a Boolean literal.";
                continue;
            }
            // Keep generated adapters when the compiler interprets a value or resolves
            // a converter, rather than asking stock markup to reinterpret its token.
            stockOptions = null;
            if (isConversionOption ? context.NativeBindingArguments is null : !isLiteralOption)
            { failure ??= "Option '" + name + "' is not supported; use Binding for this behavior."; continue; }
            // Normalization can turn an escaped opening brace into a literal brace.
            var rawToken = preserveXmlValue ? option.Value : (option.RawValue ?? option.Value).Trim();
            var isQuotedStringFormat = !preserveXmlValue && name == "StringFormat" && XamlQuotedValueSemantics.IsWrapped(rawToken);
            var rawValue = preserveXmlValue ? option.Value :
                XamlQuotedValueSemantics.TrimAndUnquote(option.RawValue ?? option.Value);
            if (rawValue.StartsWith("{}", StringComparison.Ordinal)) value = value.Substring(2);
            else if (!isQuotedStringFormat && rawValue.StartsWith("{", StringComparison.Ordinal))
            {
                if ((objectForm || name != "StringFormat") && Parser.TryParseMarkupExtension(rawValue, out var nested))
                {
                    var kind = WpfMarkupExtensionSemantics.Classify(nested.Name, context);
                    if (kind == XamlMarkupExtensionKind.Null && nested.Arguments.IsEmpty)
                    {
                        if (isFallbackOption) ValidateReplacement(option, null);
                        options.Add(name + " = null");
                        continue;
                    }
                    if (isConversionOption && TryGetNativeConversionMarkup(rawValue, nested, kind, context, out var nativeMarkup))
                    {
                        (nativeArguments ??= new()).Add((option.Position, name, nativeMarkup));
                        continue;
                    }
                }
                if (failure is null)
                    SetOptionFailure(option, name switch
                    {
                        "Converter" => "Converter requires StaticResource, x:Static, or x:Null.",
                        "ConverterParameter" => "ConverterParameter requires a literal, StaticResource, x:Static, or x:Null.",
                        _ => "Option '" + name + "' accepts a literal or x:Null only in this prototype."
                    });
                continue;
            }
            if (name == "Converter")
            { failure ??= "Converter requires StaticResource, x:Static, or x:Null."; continue; }
            if (isFallbackOption) ValidateReplacement(option, value);
            var literal = CodeGenUtilities.EscapeStringLiteral(value);
            var optionExpression = name == "ConverterCulture"
                ? "global::System.Globalization.CultureInfo.GetCultureInfoByIetfLanguageTag(" + literal + ")"
                : literal;
            options.Add(name + " = " + optionExpression);
        }
        var location = new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column);
        if (hasBindBack && failure is null)
        {
            var targetType = WpfBindingLiteral.ResolveTargetType(targetOwner!, targetProperty, context);
            if (targetType is null)
                failure = "BindBack requires a statically known dependency-property value type.";
            else if (WpfBindBack.TryEmit(path, XamlQuotedValueSemantics.TrimAndUnquote(bindBack!).Trim(),
                         dataType!, targetType, context, location, out var accessor, out failure))
            {
                expression = EmitBinding("(0)", accessor);
                bindingKind = TwoWayBindingKind;
                return true;
            }
        }

        var steps = new List<PathStep>();
        WpfDependencyPropertyRegistration? sourceRegistration = null;
        var allowReadOnlyValues = explicitSource && mode is ("OneWay" or "OneTime" or "Default");
        (int SegmentIndex, string Name)? missingMember = null;
        Compilation pathCompilation = context.Compilation;
        var pagingPath = attached && context.NativePathQuery?.SupportsEditor310 == true &&
            assignment.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
            assignment.PropertyName is "Paging.Search" or "Paging.Find" &&
            SymbolEqualityComparer.Default.Equals(targetOwner, context.Compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.Paging")) &&
            targetObjectType is { } grid && WpfDataGridRowType.IsStockGrid(grid, context) &&
            WpfTypedXamlSyntaxCompletion.SupportsPagingMember(context.Compilation, targetProperty);
        // The member list describes a terminal property on an already supported path.
        // A successful C# member lookup alone would also accept unsupported intermediate receivers.
        var memberQuery = context.NativePathQuery is { ProbeMember: { } probe } query && failure is null &&
            (!explicitSource || elementShorthand) && !ambientDependencyPath && !objectForm && (!attached || pagingPath) && indexedAccess is null &&
            memberNames.Length > 0 && memberNames[memberNames.Length - 1] == probe &&
            (memberNames.Length == 1 || TryResolvePath(memberNames.Take(memberNames.Length - 1).ToArray(), null,
                context, requiresNotifications, nativeSourcePath, false, "OneWay", allowReadOnlyValues, out _, out _, out _, out _, out _, out _))
            ? query : null;
        if (memberQuery?.SupportsEditor310 == true && targetObjectType is { Arity: 1 } && !generatedControlTarget &&
            acceptsLeaf is null && mode != "OneWayToSource" && !markup.NamedArguments.Keys.Any(name =>
                name is "Converter" or "ConverterParameter" or "ConverterCulture" or "StringFormat" or "TargetNullValue" or "FallbackValue"))
            acceptsLeaf = WpfGenericTypeCompletion.Filter(targetObjectType, targetProperty, registeredTarget, context, requiresNotifications);
        if (failure is null && owningViewSource is { } exactSource)
            steps.Add(new PathStep(exactSource.Receiver, exactSource.Property.Type, exactSource.Property, null));
        else if (failure is null && !TryResolvePath(memberNames, indexedAccess, context, requiresNotifications, nativeSourcePath, ambientDependencyPath,
                mode, allowReadOnlyValues, out steps, out sourceRegistration, out var pathError, out var suggestion,
                out missingMember, out pathCompilation, memberQuery, defaultWritesSource,
                acceptsLeaf: generatedControlTarget && assignment.PropertyName == "Form.IsDirty"
                    ? static source => source.Type.SpecialType == SpecialType.System_Boolean : acceptsLeaf))
        {
            failure = "Path '" + authoredPath + "': " + pathError;
            if (context.NativePathQuery?.Corrections is { } corrections && suggestion is { } fix &&
                indexedAccess is null && (requiresDependencyPropertyTarget || allowDeferredPathCorrection) && !objectForm &&
                (pagingPath || !attached && (generatedControlTarget || assignment.XmlNamespace.Length == 0)) && assignment.Condition is null &&
                fix.SegmentIndex < memberNames.Length && memberNames[fix.SegmentIndex] == fix.OldMember)
            {
                var repairedPath = (string[])memberNames.Clone();
                repairedPath[fix.SegmentIndex] = fix.NewMember[0] == '@' ? fix.NewMember.Substring(1) : fix.NewMember;
                if (TryResolvePath(repairedPath, null, context, requiresNotifications, nativeSourcePath, ambientDependencyPath, mode,
                        allowReadOnlyValues, out var repairedSteps, out var repairedSourceRegistration, out _, out _, out _,
                        out var repairedCompilation) &&
                    (!RequiresWriter(repairedSteps, repairedCompilation) || GetWriteFailure(context, repairedSteps[repairedSteps.Count - 1],
                        string.Join(".", repairedPath), mode, repairedSourceRegistration, explicitSource, ambientDependencyPath) is null))
                {
                    corrections.Add(new WpfNativePathCorrection(assignment.Line, assignment.Column, assignment.Value,
                        fix.SegmentIndex, fix.OldMember, fix.NewMember, fix.IsPrefixCompletion));
                }
            }
        }
        var emitsWriter = false;
        var requiresWriter = failure is null && RequiresWriter(steps, pathCompilation);
        if (owningViewSource is { } owningView)
        {
            if (requiresWriter && !owningView.IsWritable)
                failure = "Path '" + path + "' is a read-only WPF dependency property for Mode=" + mode + ".";
        }
        else if (failure is null && canWriteSource && (!explicitSource || requiresWriter || steps[steps.Count - 1].IndexArgument is not null))
        {
            var writeFailure = GetWriteFailure(context, steps[steps.Count - 1], path, mode, sourceRegistration, explicitSource, ambientDependencyPath);
            emitsWriter = writeFailure is null;
            // Preserve Mode=Default for emission. Only require a writer when the
            // authored mode or a known stock target establishes TwoWay behavior.
            if (requiresWriter && writeFailure is not null)
                failure = defaultWritesSource
                    ? writeFailure + (defaultChildWritesSource
                        ? " This binding collection requires a writer for Mode=Default. Use Mode=OneWay to display the value."
                        : " This target uses TwoWay for Mode=Default. Use Mode=OneWay to display the value.")
                    : writeFailure;
        }
        if (failure is not null)
        {
            var failedAttribute = failedReplacement ?? assignment;
            var diagnostic = Report(context, failedAttribute.Line, failedAttribute.Column, failure);
            if (failedReplacement is { Value.Length: > 0 })
                context.RecordAttributeValueSpan?.Invoke(diagnostic, failedAttribute, new TextSpan(0, failedAttribute.Value.Length));
            if (argumentPath is { } argument)
                context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment,
                    missingMember is { } missingArgument ? ArgumentSegment(argument, missingArgument.SegmentIndex) : argument);
            else if (elementShorthand && sourceError is not null && failure == sourceError &&
                markup.NamedArguments.TryGetValue("ElementName", out var missingElement) &&
                WpfBindingMigrationEdits.ElementNameToken(assignment.Value, missingElement) is { } token)
                context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, token);
            else if (!objectForm && assignment.Condition is null && missingMember is { } missing)
                context.RecordMissingBindingMember?.Invoke(diagnostic, assignment, missing.SegmentIndex, missing.Name);
            return true;
        }
        if (elementShorthand && context.NativePathQuery?.RecordNamedElement is { } recordElement &&
            context.NativeElementNames is { } scope && scope.TryGetType(markup.NamedArguments["ElementName"], out var named) &&
            named.Declaration is { } declaration)
            recordElement(assignment, declaration);
        if (requiresNotifications && context.Notifications is { } notifications)
            foreach (var step in steps)
                if (step.Property is { } observed)
                    notifications.Observe(assignment, observed, step.Receiver);
        if (context.RecordRefresh is { } recordRefresh && requiresNotifications && steps.Count > 0 &&
            steps[steps.Count - 1].Property is { } leaf)
            recordRefresh(assignment, leaf);
        if (argumentPath is { } argumentSpan && context.NativePathQuery?.RecordExpressionProperty is { } recordArgument)
        {
            for (var index = 0; index < steps.Count; index++)
                if (steps[index].Property is { } property)
                    recordArgument(assignment, ArgumentSegment(argumentSpan, index), property);
        }
        else if (argumentPath is null && context.NativePathQuery?.RecordPathProperty is { } recordPathProperty &&
            (!explicitSource || elementShorthand) && !ambientDependencyPath && !objectForm &&
            assignment.Condition is null && (pagingPath || !attached && (generatedControlTarget || assignment.XmlNamespace.Length == 0)) &&
            indexedAccess is null && steps.Count == memberNames.Length)
        {
            for (var index = 0; index < steps.Count; index++)
                if (steps[index].Property is { } property)
                    recordPathProperty(assignment, index, steps.Count, property);
        }

        // SelectedItem also needs the destination type when the picker only writes back.
        if (captureValueType is not null && !objectForm && !attached &&
            (mode != "OneWayToSource" || targetProperty == "SelectedItem" && !generatedControlTarget) &&
            (requiresDependencyPropertyTarget ? CanCaptureValueType() : steps.Count > 0))
            captureValueType(new BoundValueType(steps[steps.Count - 1].ValueType, (CSharpCompilation)pathCompilation,
                ReadOnlyBinding: mode is "OneWay" or "OneTime"));
        if (nativeArguments is not null)
            context.NativeBindingArguments![(assignment.Line, assignment.Column)] = nativeArguments
                .OrderBy(argument => argument.Position).Select(argument => (argument.Name, argument.Value)).ToImmutableArray();
        var emitsDescriptorWriter = emitsWriter && (!nativeSourcePath || steps[steps.Count - 1].IndexArgument is not null);
        if (emitsDescriptorWriter) bindingKind = TwoWayBindingKind;
        sortPath = string.Join(".", memberNames);
        if (registeredTarget is not null && context.NativeBindingArguments is not null && !attached && mode != "OneWayToSource" &&
            !markup.NamedArguments.Keys.Any(name => name is "Converter" or "ConverterParameter" or "ConverterCulture"
                or "StringFormat" or "TargetNullValue" or "FallbackValue"))
        {
            var last = steps[steps.Count - 1];
            WpfBindingTargetCompatibility.Validate(assignment, authoredPath, last.ValueType, last.Property,
                pathCompilation, targetOwner!, targetProperty, registeredTarget, context);
        }
        if (context.NativeBindingArguments is not null && requiresDependencyPropertyTarget && !attached &&
            mode != "OneWayToSource" && steps[steps.Count - 1].ValueType.SpecialType == SpecialType.System_Boolean &&
            !markup.NamedArguments.Keys.Any(name => name is "Converter" or "ConverterParameter" or "ConverterCulture") &&
            WpfVisibilityBinding.ResolveType(context.Compilation) is { } visibility &&
            SymbolEqualityComparer.Default.Equals(visibility, WpfBindingLiteral.ResolveTargetType(targetOwner!, targetProperty, context)) &&
            WpfVisibilityBinding.HasConverter(context.Compilation))
        {
            options.Add(WpfVisibilityBinding.ConverterInitializer);
            stockOptions = null;
        }
        // Implicit WPF sources can retain an equal-by-key owner. Nested lists and
        // typed form handlers need the actual DataContext dependency property.
        if (followDataContext && !explicitSource && targetProperty != "ItemsSource" &&
            mode == "OneTime" && steps.Count != 0 && !markup.NamedArguments.ContainsKey("Converter"))
        {
            // OneTime on RelativeSource.Self would freeze the very first owner.
            // Observe DataContext only, evaluating the checked path once per owner.
            var source = steps[0].Receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var access = string.Concat(steps.Select(step => step.IndexArgument is { } index
                ? "[" + index + "]" : "." + CodeGenUtilities.EscapeIdentifier(step.Property!.Name)));
            var project = "__owner => { if (!(__owner is " + source + " __model)) return null; " +
                "try { return (object)__model" + access + "; } " + WpfNativeEventCalls.GuardExceptionFilter +
                " { return global::System.Windows.DependencyProperty.UnsetValue; } }";
            expression = WpfNativeFormHandlers.ProjectOwner(context.Document, project, options);
            return true;
        }
        var followOwner = followDataContext && !explicitSource &&
            (!requiresWriter && mode is ("Default" or "OneWay") || targetProperty != "ItemsSource" && mode == "TwoWay");
        if (followOwner)
        {
            options.Add(WpfExpressionPaths.SelfSource);
            stockOptions?.Add("RelativeSource={RelativeSource Self}");
        }
        if (stockOptions is not null &&
            (nativeSourcePath || (mode != "Default" || emitsWriter) && steps.All(HasStockPropertyIdentity)))
        {
            context.NativeStockBindings![(assignment.Line, assignment.Column)] =
                "{Binding Path=" + (followOwner ? "DataContext." : "") + sortPath + ", Mode=" + mode +
                (stockOptions.Count > 0 ? ", " + string.Join(", ", stockOptions) : "") + "}";
        }

        var pathParts = new List<string>();
        var pathParameters = new List<string>();
        if (followOwner) AddPathParameter("global::System.Windows.FrameworkElement.DataContextProperty");
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var isLeaf = index == steps.Count - 1;
            var writable = isLeaf && emitsDescriptorWriter;
            if (step.IndexArgument is { } argument)
            {
                const string notificationName = "global::System.Windows.Data.Binding.IndexerName";
                var accessorName = notificationName;
                if (isLeaf)
                {
                    // Item[] observes changes to the collection. A separate leaf
                    // keeps WPF validation and BindingGroup identities distinct per key.
                    AddPathParameter(PropertyDescriptorEmitter.EmitAccessor(step.Receiver, step.Receiver, notificationName, "__source => __source",
                        shared: context.SharedDescriptors));
                    accessorName = CodeGenUtilities.EscapeStringLiteral("[" + argument + "]");
                }
                var access = "__source[" + argument + "]";
                AddPathParameter(PropertyDescriptorEmitter.EmitAccessor(step.Receiver, step.ValueType, accessorName, "__source => " + access,
                    writable ? access + " = __value" : null, location, shared: context.SharedDescriptors));
            }
            else if (owningViewSource is { Field: var sourceField })
                AddPathParameter(sourceField.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".@" + sourceField.Name);
            else if (nativeSourcePath || step.UseName)
                pathParts.Add(step.Property!.Name);
            else
                AddPathParameter(EmitObservedProperty((INamedTypeSymbol)step.Receiver, step.Property!, writable, location, context));
        }
        var pathFormat = string.Join(".", pathParts);
        var parameters = pathParameters.Count == 0 ? "(object[])null" : string.Join(", ", pathParameters);
        expression = EmitBinding(pathFormat, parameters);
        return true;

        TextSpan ArgumentSegment(TextSpan span, int segment)
        {
            // Positional Loc arguments have already passed TryParsePath, with no indexers or quotes.
            var start = span.Start;
            for (var i = 0; i < segment; i++) start = assignment.Value.IndexOf('.', start) + 1;
            var end = assignment.Value.IndexOf('.', start, span.End - start);
            if (end < 0) end = span.End;
            while (start < end && char.IsWhiteSpace(assignment.Value[start])) start++;
            while (end > start && char.IsWhiteSpace(assignment.Value[end - 1])) end--;
            return TextSpan.FromBounds(start, end);
        }

        void AddUpdateSourceTrigger(string value)
        {
            options.Add("UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger." + value);
            stockOptions?.Add("UpdateSourceTrigger=" + value);
        }

        string EmitBinding(string format, string propertyPathParameters) =>
            "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode." + mode + ", " +
            "Path = new global::System.Windows.PropertyPath(" + CodeGenUtilities.EscapeStringLiteral(format) + ", " +
            propertyPathParameters + ")" + (options.Count == 0 ? "" : ", " + string.Join(", ", options)) + " }";

        void ValidateReplacement(MarkupExtensionArgument option, string? value)
        {
            if (failure is null)
                SetOptionFailure(option, new WpfBindingLiteral(value).Validate(option.Name!, fallbackTarget, context.Compilation));
        }

        void SetOptionFailure(MarkupExtensionArgument option, string? message)
        {
            if (message is null) return;
            failure = message;
            // The synthetic argument's position is the object's original attribute index.
            // Keep Path as the binding location for generation and source diagnostics.
            if (objectForm && option.Name is ("FallbackValue" or "TargetNullValue"))
                failedReplacement = objectAttributes[option.Position];
        }

        bool RequiresWriter(List<PathStep> resolvedSteps, Compilation resolvedCompilation)
        {
            if (owningViewSource is not null) return writesSource || defaultWritesSource;
            // A native name path can resolve a different registration on a derived runtime receiver.
            if (ambientDependencyPath)
                return (writesSource || defaultWritesSource) && HasStableExplicitSourcePath(resolvedSteps, resolvedCompilation, exactRoot: false);
            return writesSource || defaultWritesSource && (!explicitSource ||
                resolvedSteps[resolvedSteps.Count - 1].IndexArgument is not null ||
                HasStableExplicitSourcePath(resolvedSteps, resolvedCompilation, exactNamedSource,
                    allowValueReceivers: true, allowStringLength: true));
        }

        bool CanCaptureValueType()
        {
            var names = markup.NamedArguments.Keys;
            if (owningViewSource is not null) return names.All(IsTypePreservingPathOption);
            if (!explicitSource) return names.All(IsTypePreservingPathOption) &&
                (!ambientDependencyPath || HasStableExplicitSourcePath(steps, pathCompilation, exactRoot: false));
            if (hasIndexers || mode is not ("Default" or "OneWay" or "OneTime")) return false;
            if (targetProperty == "ItemsSource")
            {
                // The ItemsSource visitor requests Self capture only for exact targets.
                // A named page root can still be supplied as a derived instance.
                var isSelf = sourceOption == WpfExplicitBindingSource.SelfOption;
                var sourceName = isSelf ? "RelativeSource" : "ElementName";
                return markup.NamedArguments.ContainsKey(sourceName) &&
                    names.All(name => name == sourceName || IsTypePreservingPathOption(name)) &&
                    HasStableExplicitSourcePath(steps, pathCompilation, exactNamedSource || isSelf, allowValueReceivers: true);
            }

            return targetProperty is "Command" or "CommandParameter" &&
                names.All(name => name is "ElementName" or "RelativeSource" || IsTypePreservingPathOption(name)) &&
                HasStableExplicitSourcePath(steps, pathCompilation, exactNamedSource || sourceOption == WpfExplicitBindingSource.SelfOption);
        }

        bool IsTypePreservingPathOption(string name) => name is "Path" or "Mode" ||
            (targetProperty is "ItemsSource" or "Command" or "CommandParameter") && IsTransferNotificationOption(name);

        void AddPathParameter(string parameter)
        {
            pathParts.Add("(" + pathParameters.Count + ")");
            pathParameters.Add(parameter);
        }
    }

    private static bool HasStockPropertyIdentity(PathStep step)
    {
        if (step.Receiver is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsSealed: true } receiver ||
            !IsReadSource(receiver, requiresNotifications: true, explicitSource: false) ||
            step.Property is not { DeclaredAccessibility: Accessibility.Public,
                GetMethod.DeclaredAccessibility: Accessibility.Public } property)
            return false;

        // WPF resolves path names against the runtime type. A sealed class rules
        // out derived members and INPC makes WPF try reflection before providers.
        return HasUnambiguousPropertyIdentity(receiver, property);
    }

    private static bool HasStableExplicitSourcePath(List<PathStep> steps, Compilation compilation, bool exactRoot,
        bool allowValueReceivers = false, bool allowStringLength = false)
    {
        var dependencyObject = compilation.GetTypeByMetadataName("System.Windows.DependencyObject");
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (step.Receiver is not INamedTypeSymbol receiver || step.Property is not { } property) return false;
            var isDependencyObject = dependencyObject is not null && TypeMemberFinder.IsSameOrDerivedFrom(receiver, dependencyObject);
            var isValueReceiver = allowValueReceivers && receiver.IsValueType;
            var isStringLength = allowStringLength && receiver.SpecialType == SpecialType.System_String &&
                property.Name == "Length";
            // WPF uses reflection before arbitrary TypeDescriptor providers for
            // DependencyObject and INPC. A polymorphic hop can still hide a member.
            if ((!receiver.IsSealed && !(index == 0 && exactRoot && isDependencyObject)) ||
                (!isDependencyObject && !isValueReceiver && !isStringLength &&
                    !IsReadSource(receiver, requiresNotifications: true, explicitSource: true)) ||
                !HasUnambiguousPropertyIdentity(receiver, property) ||
                isDependencyObject && !WpfExplicitBindingSource.HasProvenDependencyValueType(receiver, property, compilation))
                return false;
        }
        return true;
    }

    internal static bool HasUnambiguousPropertyIdentity(INamedTypeSymbol receiver, IPropertySymbol property)
    {
        var rootProperty = OverrideRoot(property);
        // A member on the declared class can still hide one from a base class.
        for (var type = receiver; type is not null; type = type.BaseType)
        {
            foreach (var member in type.GetMembers(property.Name))
                if (member is not IPropertySymbol candidate ||
                    !SymbolEqualityComparer.Default.Equals(OverrideRoot(candidate), rootProperty))
                    return false;
        }

        return true;

        static IPropertySymbol OverrideRoot(IPropertySymbol property)
        {
            while (property.OverriddenProperty is { } overridden)
                property = overridden;
            return property.OriginalDefinition;
        }
    }

    internal static bool IsStockSelectorSelectionTarget(XamlPropertyAssignment assignment, INamedTypeSymbol target,
        BindingContext context)
    {
        if (assignment is not { IsAttached: true, PropertyName: "Selector.IsSelected", Condition: null } ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls.Primitives", "Selector", context.Compilation, out var selector) ||
            selector is null || !SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, selector.ContainingAssembly) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element) ||
            element is null || !TypeMemberFinder.IsSameOrDerivedFrom(target, element))
            return false;

        // A class-backed root can supply its own metadata even if its tag is stock.
        if (context.Document.IsClassBacked &&
            context.Document.RootObject.PropertyAssignments.Any(candidate => ReferenceEquals(candidate, assignment)))
            return false;

        var xmlNamespace = assignment.XmlNamespace;
        if (xmlNamespace.Length == 0 && !context.XmlNamespaces.TryGetValue(string.Empty, out xmlNamespace!)) return false;
        // An unresolved or foreign owner must not inherit the stock metadata through namespace fallback.
        return xmlNamespace == WpfXmlNamespaces.Presentation ||
            (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly) &&
             clrNamespace == "System.Windows.Controls.Primitives" &&
             string.Equals(assembly, selector.ContainingAssembly.Name, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsStockEditableTarget(INamedTypeSymbol target, string property, Compilation compilation)
    {
        // Match the WPF framework assembly as well as the name. A project can
        // declare a custom control with the same full name and its own metadata.
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Control", compilation, out var control) ||
            control is null || !SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, control.ContainingAssembly))
            return false;
        return (target.ToDisplayString(), property) switch
        {
            ("System.Windows.Controls.TextBox" or "System.Windows.Controls.Primitives.DatePickerTextBox" or
             "System.Windows.Documents.Run", "Text") => true,
            ("System.Windows.Window" or "System.Windows.Navigation.NavigationWindow", "WindowState") => true,
            ("System.Windows.Controls.CheckBox" or "System.Windows.Controls.MenuItem" or
             "System.Windows.Controls.RadioButton" or "System.Windows.Controls.Primitives.ToggleButton", "IsChecked") => true,
            ("System.Windows.Controls.ComboBox" or "System.Windows.Controls.ListBox" or
             "System.Windows.Controls.ListView" or "System.Windows.Controls.TabControl" or
             "System.Windows.Controls.DataGrid", "SelectedItem" or "SelectedValue" or "SelectedIndex") => true,
            ("System.Windows.Controls.ComboBox", "Text" or "IsDropDownOpen") => true,
            ("System.Windows.Controls.ContextMenu" or "System.Windows.Controls.ToolTip" or
             "System.Windows.Controls.Primitives.Popup", "IsOpen") => true,
            ("System.Windows.Controls.MenuItem", "IsSubmenuOpen") => true,
            ("System.Windows.Controls.ToolBar", "IsOverflowOpen") => true,
            ("System.Windows.Controls.Expander", "IsExpanded" or "ExpandDirection") => true,
            ("System.Windows.Controls.ComboBoxItem" or "System.Windows.Controls.DataGridRow" or
             "System.Windows.Controls.ListBoxItem" or "System.Windows.Controls.ListViewItem" or
             "System.Windows.Controls.TabItem" or "System.Windows.Controls.TreeViewItem", "IsSelected") => true,
            ("System.Windows.Controls.ProgressBar" or "System.Windows.Controls.Slider" or
             "System.Windows.Controls.Primitives.ScrollBar" or "System.Windows.Controls.Primitives.Track", "Value") => true,
            ("System.Windows.Controls.Slider", "SelectionStart" or "SelectionEnd") => true,
            ("System.Windows.Controls.DatePicker" or "System.Windows.Controls.Calendar",
             "SelectedDate" or "DisplayDate" or "DisplayDateStart" or "DisplayDateEnd") => true,
            ("System.Windows.Controls.DatePicker", "IsDropDownOpen") => true,
            ("System.Windows.Controls.Calendar", "DisplayMode") => true,
            ("System.Windows.Controls.DocumentViewer", "HorizontalOffset" or "VerticalOffset" or
                "ShowPageBorders" or "Zoom" or "MaxPagesAcross") => true,
            _ => false
        };
    }

    private static bool TryGetNativeConversionMarkup(string raw, MarkupExtensionInfo markup, XamlMarkupExtensionKind kind,
        BindingContext context, out string rewritten)
    {
        rewritten = raw;
        var argumentName = kind switch
        {
            XamlMarkupExtensionKind.StaticResource => "ResourceKey",
            XamlMarkupExtensionKind.Static => "Member",
            _ => null
        };
        if (argumentName is null || markup.Arguments.Length != 1) return false;
        var argument = markup.Arguments[0];
        if (argument.IsNamed && argument.Name != argumentName) return false;
        var value = argument.RawValue ?? argument.Value;
        if (string.IsNullOrWhiteSpace(value) || ContainsCompilerMarkup(value, context)) return false;

        var token = XamlQuotedValueSemantics.TrimAndUnquote(value);
        if (kind == XamlMarkupExtensionKind.Static)
            return XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out _, out _) &&
                !IsMarkup(token) && XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, '.', out _, out _);

        // WPF will parse an unescaped markup token after removing its quotes.
        // Expose that token to the Native qualifier while keeping literal keys intact.
        if (XamlQuotedValueSemantics.IsWrapped(value) && IsMarkup(token) && Parser.TryParseMarkupExtension(token, out _))
            rewritten = MarkupExtensionResolver.RewriteMarkupArguments(raw, markup,
                new Dictionary<int, string> { [argument.Position] = token });
        return true;
    }

    private static bool IsMarkup(string value)
        => value.StartsWith("{", StringComparison.Ordinal) && !value.StartsWith("{}", StringComparison.Ordinal);

    private static bool ContainsCompilerMarkup(string raw, BindingContext context)
    {
        var value = XamlQuotedValueSemantics.TrimAndUnquote(raw);
        return IsMarkup(value) &&
            Parser.TryParseMarkupExtension(value, out var markup) &&
            (IsMarker(markup, context) || WpfExpressionOptions.IsMarker(value, context, nested: true) ||
             markup.Arguments.Any(argument => ContainsCompilerMarkup(argument.RawValue ?? argument.Value, context)));
    }

    internal static string EmitObservedProperty(INamedTypeSymbol receiver, IPropertySymbol property, bool writable, WpfAuthoredLocation location, BindingContext context)
    {
        var read = writable && property.GetMethod is null
            ? "_ => throw new global::System.ArgumentException(\"The source property has no getter.\")"
            : "__source => __source.@" + property.Name;
        return PropertyDescriptorEmitter.EmitAccessor(receiver, property.Type, CodeGenUtilities.EscapeStringLiteral(property.Name),
            read, writable ? SetterExpression(property) : null, location, shared: context.SharedDescriptors);
    }

    private static string? GetWriteFailure(BindingContext context,
        PathStep destination, string path, string mode,
        WpfDependencyPropertyRegistration? sourceRegistration, bool explicitSource, bool ambientDependencyPath)
    {
        if (ambientDependencyPath)
        {
            // Stock WPF writes the DP without calling its CLR setter. A field on a base class
            // does not rule out a nearer registration under a different field name.
            if (sourceRegistration is { IsReadOnly: true } &&
                sourceRegistration.OwnerTypes.Any(owner => SymbolEqualityComparer.Default.Equals(owner, destination.Receiver)))
                return "Path '" + path + "' ends at a read-only WPF dependency property for Mode=" + mode + ".";
            return null;
        }
        // A stock WPF path can resolve a dependency property by its registered
        // name and write it without using its CLR wrapper. A missing conventionally
        // named field does not establish that WPF will use the CLR setter.
        if (mode == "Default" && explicitSource && destination.IndexArgument is null &&
            sourceRegistration?.IsReadOnly != true && destination.Receiver is INamedTypeSymbol receiver &&
            WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", context.Compilation, out var dependencyObject) &&
            dependencyObject is not null && TypeMemberFinder.IsSameOrDerivedFrom(receiver, dependencyObject))
            return null;

        var property = destination.Property;
        if (property is not null && property.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
            return "Path '" + path + "' must end at a property with a public, non-init setter for Mode=" + mode + ".";
        if (sourceRegistration?.IsReadOnly is true)
            return "Path '" + path + "' ends at a read-only WPF dependency property for Mode=" + mode + ".";
        var parameters = destination.Receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __source, " +
            destination.ValueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " __value";
        var write = destination.IndexArgument is { } index
            ? "__source[" + index + "] = __value"
            : SetterExpression(property!);
        var error = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateTypedWrite", parameters, write, returnType: "void")
            .Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return error is null ? null : "Path '" + path + "' cannot be written: " + error.GetMessage();
    }

    private static string SetterExpression(IPropertySymbol property) => "__source.@" + property.Name + " = __value";

    internal static bool IsLiteralValueOption(string name) =>
        name is "FallbackValue" or "TargetNullValue" or "StringFormat" or "BindingGroupName" or "ConverterCulture";

    internal static bool TryParsePath(string path, out string[] names)
    {
        var result = new List<string>();
        foreach (var part in path.Split('.'))
        {
            var text = part.Trim();
            var token = SyntaxFactory.ParseToken(text);
            if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ContainsDiagnostics || token.Text != text)
            { names = Array.Empty<string>(); return false; }
            result.Add(token.ValueText);
        }
        names = result.ToArray();
        return true;
    }

    private static bool TryResolvePath(string[] names, string? indexedAccess, BindingContext context, bool requiresNotifications, bool nativeSourcePath, bool ambientDependencyPath,
        string mode, bool allowReadOnlyValues,
        out List<PathStep> steps,
        out WpfDependencyPropertyRegistration? sourceRegistration, out string? error, out MissingPropertySuggestion? suggestion,
        out (int SegmentIndex, string Name)? missingMember, out Compilation pathCompilation,
        WpfNativePathQuery? memberQuery = null, bool requireCompletionSetter = false, bool editableColumn = false,
        bool formattedColumn = false, Func<BoundValueType, bool>? acceptsLeaf = null, bool implicitPagedValue = false)
    {
        pathCompilation = context.Compilation;
        steps = new List<PathStep>();
        sourceRegistration = null;
        error = null;
        suggestion = null;
        missingMember = null;
        // A missing root cannot form a supported property path. Prefer the serial
        // page immediately; Roslyn still owns the full diagnostic and its wording.
        IPropertySymbol? shareableGetter = null;
        if (indexedAccess is null && context.ValidationSession is { } session)
        {
            var source = context.DataType!;
            var first = TypeMemberFinder.FindProperty(source, names[0]);
            if (first is null) session.RequireSerial();
            else if (names.Length == 1 && !nativeSourcePath && mode is "OneWay" or "OneTime" or "Default" &&
                session.TryReuseGetter(context, first, requiresNotifications, out shareableGetter))
            {
                steps.Add(new PathStep(source, first.Type, first, null));
                return true;
            }
        }
        // Validate C# member identity once, preserving the project's language/features.
        // This tree is never evaluated: WPF reads each segment separately at runtime.
        var parameters = context.DataType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " source";
        var access = indexedAccess ?? ("source." + string.Join(".", names.Select(name => "@" + name)));
        var validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateTypedPath", parameters, access);
        // A paged slot raises PropertyChanged when its Value arrives or is replaced.
        // Keep the slot live while reading immutable members from that snapshot.
        var pagedSnapshot = requiresNotifications && !nativeSourcePath && indexedAccess is null &&
            mode is "Default" or "OneWay" && names.Length > 1 && names[0] == "Value" &&
            context.NativePathQuery?.SupportsEditor310 != false && WpfNativePaging.IsPagedRow(context.DataType);
        var diagnostic = validation.Diagnostics.FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        var allowSetterOnlyLeaf = mode == "OneWayToSource";
        // CS0154 is a missing getter. A source-only path still reads every receiver
        // leading to the final member, so validate the full assignment in context.
        if (allowSetterOnlyLeaf && diagnostic?.Id == "CS0154")
        {
            validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateTypedWritePath",
                parameters, access + " = default", returnType: "void");
            diagnostic = validation.Diagnostics.FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        }
        if (diagnostic is not null)
        {
            error = diagnostic.GetMessage();
            if (FindMissingMember(validation, diagnostic) is { } missing)
            {
                var segmentIndex = 0;
                for (var expression = missing.Access.Expression; expression is MemberAccessExpressionSyntax segment; expression = segment.Expression)
                    segmentIndex++;
                if (indexedAccess is null && missing.Name.Span == diagnostic.Location.SourceSpan)
                    missingMember = (segmentIndex, missing.Name.Identifier.ValueText);
                suggestion = SuggestMissingProperty(validation, missing.Name, missing.Access, segmentIndex, mode,
                    requiresNotifications, nativeSourcePath, allowReadOnlyValues, context.NativePathQuery?.Corrections is not null,
                    memberQuery, requireCompletionSetter, editableColumn, formattedColumn, acceptsLeaf, pagedSnapshot);
                if (implicitPagedValue && segmentIndex == 1 && suggestion is { } slot && WpfNativePaging.IsSlotMember(slot.NewMember))
                {
                    // The bare spelling binds a different property. A single-token
                    // correction cannot choose between the slot and the record.
                    if (!slot.IsPrefixCompletion)
                        error += $" Use '{slot.NewMember}' for the slot or 'Value.{slot.NewMember}' for the loaded row.";
                    suggestion = null;
                }
                else if (suggestion is { IsPrefixCompletion: false } fix) error += " Did you mean '" + fix.NewMember + "'?";
            }
            return false;
        }

        pathCompilation = validation.Compilation;
        var model = validation.Model;
        var body = validation.Tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single().ExpressionBody!.Expression;
        var leaf = body is AssignmentExpressionSyntax assignment ? assignment.Left : body;
        ExpressionSyntax receiver = leaf;
        var spine = new Stack<ExpressionSyntax>();
        while (receiver is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax)
        {
            spine.Push(receiver);
            receiver = receiver is MemberAccessExpressionSyntax member ? member.Expression : ((ElementAccessExpressionSyntax)receiver).Expression;
        }
        var readsViewModel = false;
        foreach (var step in spine)
        {
            if (step is ElementAccessExpressionSyntax element)
            {
                var indexReceiver = model.GetTypeInfo(element.Expression).Type;
                if (indexReceiver is null || indexReceiver is INamedTypeSymbol named && IsRuntimeShaped(named, explicitSource: true) ||
                    !WpfCompiledIndexer.TryResolve(element, model, indexReceiver, out var indexProperty, out var valueType, out var argument))
                {
                    error = "Use a one-dimensional array or a public indexer on a concrete CLR type with a matching key type.";
                    return false;
                }
                steps.Add(new PathStep(indexReceiver, valueType!, indexProperty, argument));
                continue;
            }
            var member = (MemberAccessExpressionSyntax)step;
            var receiverType = model.GetTypeInfo(member.Expression).Type as INamedTypeSymbol;
            var ordinary = receiverType is not null &&
                IsReadSource(receiverType, requiresNotifications, nativeSourcePath, allowReadOnlyValues);
            var useName = !ordinary && receiverType is not null && !nativeSourcePath && requiresNotifications &&
                model.GetSymbolInfo(member).Symbol is IPropertySymbol candidate &&
                HasNativeSignal(receiverType, candidate, validation.Compilation);
            if (!ordinary && !useName && pagedSnapshot && steps.Count > 0 && receiverType is { IsSealed: true } &&
                model.GetSymbolInfo(member).Symbol is IPropertySymbol { SetMethod: null or { IsInitOnly: true } } &&
                IsReadSource(receiverType, requiresNotifications: false, explicitSource: false))
                ordinary = true;
            if (receiverType is null || !ordinary && !useName)
            {
                error = nativeSourcePath
                    ? "Receiver of '" + member.Name + "' cannot be resolved by a statically checked WPF path; use Binding for this source."
                    : "Receiver of '" + member.Name + "' must be an ordinary reference-type " +
                      (requiresNotifications ? "INotifyPropertyChanged " : "") + "source; use Binding for providers, collections or value receivers.";
                return false;
            }
            if (model.GetSymbolInfo(member).Symbol is not IPropertySymbol property ||
                !IsSupportedPathProperty(property, allowSetterOnlyLeaf && ReferenceEquals(member, leaf)))
            { error = "'" + member.Name + "' must be a public readable instance property on '" + receiverType.ToDisplayString() + "'."; return false; }
            WpfDependencyPropertyRegistration? registration = null;
            if ((nativeSourcePath || useName) &&
                WpfExplicitBindingSource.FindDependencyProperty(receiverType, property, validation.Compilation, out registration) is { } field)
            {
                if (!SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType) ||
                    registration is not null && !SymbolEqualityComparer.Default.Equals(registration.ValueType, property.Type))
                {
                    error = "'" + property.Name + "' may resolve to a different WPF dependency property at runtime; use Binding for this source.";
                    return false;
                }
                if (ReferenceEquals(member, leaf)) sourceRegistration = registration;
            }
            // A view can expose a fixed, notifying model through a CLR getter. Keep
            // the ordinary WPF name path so runtime lookup and subscriptions agree.
            if (ambientDependencyPath && steps.Count == 0 && registration is null &&
                names.Length == 2 && mode is "OneWay" or "OneTime")
                readsViewModel = IsFixedViewModel(receiverType, property, context.Document.ClassFullName, validation.Compilation);
            if (readsViewModel)
            {
                if (!HasUnambiguousPropertyIdentity(receiverType, property))
                {
                    error = "The WPF path to " + property.Name + " is ambiguous on " + receiverType.Name + ".";
                    return false;
                }
            }
            else if (ambientDependencyPath && (registration is null || !IsAmbientDependencyObject(receiverType, validation.Compilation) ||
                !WpfExplicitBindingSource.HasProvenDependencyValueType(receiverType, property, validation.Compilation)))
            {
                error = "'" + property.Name + "' must be a proven registered dependency property on the ambient source; use Binding for runtime lookup.";
                return false;
            }
            // Receiver type, rather than declaring owner, retains x:DataType guards,
            // inherited/hidden member identity and explicit interface dispatch.
            steps.Add(new PathStep(receiverType, property.Type, property, null, useName));
        }
        if (shareableGetter is not null && steps.Count == 1 && steps[0] is { Property: { } validated, UseName: false })
            context.ValidationSession!.RecordGetterProof(shareableGetter, validated);
        return true;
    }

    private static bool IsFixedViewModel(INamedTypeSymbol view, IPropertySymbol property,
        string? className, Compilation compilation)
    {
        var equal = SymbolEqualityComparer.Default;
        if (className is null || !equal.Equals(view, compilation.GetTypeByMetadataName(className)) ||
            !equal.Equals(view, property.ContainingType) || property.IsVirtual || property.IsOverride || property.IsAbstract ||
            property.SetMethod is not null || property.Type is not INamedTypeSymbol { TypeKind: TypeKind.Class } model ||
            !IsReadSource(model, requiresNotifications: true, explicitSource: false) ||
            property.DeclaringSyntaxReferences.Length != 1 ||
            property.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax
                { AccessorList.Accessors: { Count: 1 } accessors } ||
            accessors[0] is not { Body: null, ExpressionBody: null }) return false;

        // WPF resolves a DP before a CLR property, even when its field has a different name.
        // Limit this exception to a view with a stock WPF base and inspect its own registrations.
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation, out var element) ||
            element is null || !TypeMemberFinder.IsSameOrDerivedFrom(view, element) ||
            !equal.Equals(view.BaseType?.ContainingAssembly, element.ContainingAssembly) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", compilation, out var dp) ||
            dp?.ContainingAssembly.GetTypeByMetadataName("System.Windows.DependencyPropertyKey") is not { } key) return false;
        foreach (var member in view.GetMembers())
        {
            if (member is not IFieldSymbol { IsStatic: true } field ||
                !equal.Equals(field.Type, dp) && !equal.Equals(field.Type, key)) continue;
            if (!WpfDependencyPropertyRegistrationResolver.TryResolve(field, compilation, out var registration, out _) ||
                registration.Name == property.Name) return false;
        }
        return true;
    }

    internal static bool IsSupportedPathProperty(IPropertySymbol property, bool allowSetterOnly)
        => !property.IsStatic && !property.IsIndexer &&
            (property.GetMethod?.DeclaredAccessibility == Accessibility.Public || allowSetterOnly && property.GetMethod is null) &&
            !property.ReturnsByRef && !property.ReturnsByRefReadonly &&
            !property.Type.IsRefLikeType && property.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer);

    private readonly record struct MissingPropertySuggestion(int SegmentIndex, string OldMember, string NewMember, bool IsPrefixCompletion);

    private static (IdentifierNameSyntax Name, MemberAccessExpressionSyntax Access)? FindMissingMember(
        WpfBindingValidationContext.Snapshot validation, Diagnostic diagnostic)
        => diagnostic.Id == "CS1061" && diagnostic.Location.SourceTree == validation.Tree &&
            validation.Tree.GetRoot().FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true) is
                IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax member } name && member.Name == name
            ? (name, member) : null;

    private static MissingPropertySuggestion? SuggestMissingProperty(WpfBindingValidationContext.Snapshot validation,
        IdentifierNameSyntax name, MemberAccessExpressionSyntax member, int segmentIndex, string mode,
        bool requiresNotifications, bool explicitSource, bool allowReadOnlyValues, bool allowPrefixCompletion,
        WpfNativePathQuery? pathQuery, bool requireCompletionSetter, bool editableColumn, bool formattedColumn,
        Func<BoundValueType, bool>? acceptsLeaf, bool pagedSnapshot)
    {
        if (validation.Model.GetTypeInfo(member.Expression).Type is not INamedTypeSymbol receiver) return null;
        var immutableOnly = !IsReadSource(receiver, requiresNotifications, explicitSource, allowReadOnlyValues);
        if (immutableOnly && (!pagedSnapshot || segmentIndex == 0 || !receiver.IsSealed ||
            !IsReadSource(receiver, requiresNotifications: false, explicitSource: false))) return null;

        var endpoint = member.Parent is not (MemberAccessExpressionSyntax or ElementAccessExpressionSyntax);
        var allowSetterOnly = endpoint && mode == "OneWayToSource";
        var requiresSetter = endpoint && mode is ("TwoWay" or "OneWayToSource");
        var misspelling = name.Identifier.ValueText;
        var spelling = new WpfPropertySpelling(misspelling);
        string? prefixMatch = null;
        var prefixTied = false;
        foreach (var property in validation.Model.LookupSymbols(name.SpanStart, receiver).OfType<IPropertySymbol>())
        {
            if (!property.CanBeReferencedByName || !IsSupportedPathProperty(property, allowSetterOnly) ||
                immutableOnly && property.SetMethod is { IsInitOnly: false } ||
                editableColumn && endpoint && !IsEditableColumnType(property.Type, formattedColumn, pathQuery?.SupportsGrid35 ?? true) ||
                endpoint && acceptsLeaf is not null && !acceptsLeaf(new BoundValueType(property.Type, (CSharpCompilation)validation.Compilation, property)) ||
                requiresSetter && property.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
                continue;

            if (misspelling == pathQuery?.ProbeMember && property.Name.StartsWith(pathQuery.Prefix, StringComparison.OrdinalIgnoreCase) &&
                (!requireCompletionSetter || property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }))
                pathQuery.Members!.Add(SyntaxFacts.GetKeywordKind(property.Name) == SyntaxKind.None ? property.Name : "@" + property.Name);

            if (allowPrefixCompletion && misspelling.Length >= 2 && property.Name.Length > misspelling.Length &&
                property.Name.StartsWith(misspelling, StringComparison.OrdinalIgnoreCase))
            {
                prefixTied |= prefixMatch is not null && prefixMatch != property.Name;
                prefixMatch ??= property.Name;
            }

            spelling.Consider(property.Name);
        }
        if (spelling.IsAmbiguous) return null;
        var best = spelling.Best;
        var isPrefixCompletion = best is null;
        if (isPrefixCompletion && !prefixTied) best = prefixMatch;
        if (best is null) return null;
        var newMember = SyntaxFacts.GetKeywordKind(best) == SyntaxKind.None ? best : "@" + best;
        return new MissingPropertySuggestion(segmentIndex, misspelling, newMember, isPrefixCompletion);
    }

    internal static bool IsReactiveComponent(INamedTypeSymbol type) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute");

    internal static bool IsAmbientDependencyObject(INamedTypeSymbol type, Compilation compilation) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", compilation, out var dependencyObject) &&
        dependencyObject is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, dependencyObject) &&
        !type.AllInterfaces.Any(candidate => candidate.SpecialType == SpecialType.System_Collections_IEnumerable) &&
        !IsReactiveComponent(type);

    internal static bool HasUnclosedQuote(string raw)
    {
        var text = raw.Trim();
        return text.Length > 0 && text[0] is '\'' or '"' && !XamlQuotedValueSemantics.IsWrapped(text);
    }

    // These receivers need WPF's own change subscription for this exact member.
    // Other segments in the same path still use checked CLR descriptors.
    internal static bool HasNativeSignal(INamedTypeSymbol receiver, IPropertySymbol property, Compilation compilation)
    {
        if (!receiver.IsReferenceType || receiver.TypeKind != TypeKind.Class ||
            !HasUnambiguousPropertyIdentity(receiver, property)) return false;
        if (IsAmbientDependencyObject(receiver, compilation))
            return IsReadSource(receiver, false, true) &&
                WpfExplicitBindingSource.FindDependencyProperty(receiver, property, compilation, out _) is not null &&
                WpfExplicitBindingSource.HasProvenDependencyValueType(receiver, property, compilation);
        return IsReadSource(receiver, false, false) &&
            TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver)
                .SelectMany(t => t.GetMembers(property.Name + "Changed")).OfType<IEventSymbol>()
                .Any(e => !e.IsStatic && e.DeclaredAccessibility == Accessibility.Public &&
                    e.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == "global::System.EventHandler");
    }

    internal static bool IsReadSource(INamedTypeSymbol type, bool requiresNotifications, bool explicitSource,
        bool allowReadOnlyValues = false)
        => (type.IsReferenceType || allowReadOnlyValues && type.IsValueType && !type.IsRefLikeType &&
            // WPF receives a boxed T or null and cannot access members declared on Nullable<T>.
            type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) &&
            (!requiresNotifications || type.ToDisplayString() == "System.ComponentModel.INotifyPropertyChanged" ||
             type.AllInterfaces.Any(candidate => candidate.ToDisplayString() == "System.ComponentModel.INotifyPropertyChanged")) &&
            !IsRuntimeShaped(type, explicitSource);

    internal static bool HasWritableDependencyProperty(INamedTypeSymbol owner, string name, bool attached, BindingContext context)
        => HasWritableDependencyProperty(owner, name, attached, context, out _);

    private static bool HasWritableDependencyProperty(INamedTypeSymbol owner, string name, bool attached,
        BindingContext context, out ITypeSymbol? registeredTarget)
    {
        registeredTarget = null;
        IFieldSymbol? field = null;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var members = type.GetMembers(name + "Property");
            if (members.IsEmpty) continue;
            // A hiding declaration must not be skipped to accept a base field that the
            // emitted owner-qualified access cannot reach.
            field = members.OfType<IFieldSymbol>().FirstOrDefault(candidate => candidate.IsStatic &&
                candidate.DeclaredAccessibility == Accessibility.Public && candidate.Type.ToDisplayString() == "System.Windows.DependencyProperty");
            break;
        }
        if (field is null) return false;
        bool hasSetter = attached ? HasAttachedSetter(owner, field.ContainingType, name) :
            TypeMemberFinder.FindProperty(owner, name)?.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };
        if (!hasSetter || field.DeclaringSyntaxReferences.IsDefaultOrEmpty) return hasSetter;

        // A CLR setter can use a private key even though WPF cannot bind to that DP.
        if (!WpfDependencyPropertyRegistrationResolver.TryResolveBindingTarget(field, context, out var registration))
            return true;
        if (registration.Name == name && registration.OwnerTypes.Any(registered => TypeMemberFinder.IsSameOrDerivedFrom(owner, registered)))
            registeredTarget = registration.ValueType;
        return registration.IsReadOnly is not true;
    }

    private static bool HasAttachedSetter(INamedTypeSymbol owner, INamedTypeSymbol fieldOwner, string name)
    {
        var setterName = "Set" + name;
        var setters = owner.GetMembers(setterName);
        if (setters.IsEmpty)
        {
            foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
            {
                if (SymbolEqualityComparer.Default.Equals(type, fieldOwner))
                {
                    setters = type.GetMembers(setterName);
                    break;
                }
                // An inherited alias must leave the attached member contract on the field owner.
                if (!type.GetMembers(name).IsEmpty || !type.GetMembers("Get" + name).IsEmpty ||
                    !type.GetMembers(setterName).IsEmpty)
                    return false;
            }
        }
        return setters.OfType<IMethodSymbol>().Any(method =>
            method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Parameters.Length == 2);
    }

    private static bool IsRuntimeShaped(INamedTypeSymbol type, bool explicitSource)
    {
        if (explicitSource && type.TypeKind == TypeKind.Interface) return true;
        for (var current = type; current is not null; current = current.BaseType)
        {
            var name = current.ToDisplayString();
            if (name == "System.Windows.DependencyObject")
            {
                // WPF's own type-description provider is part of native binding semantics.
                if (!explicitSource && !IsReactiveComponent(type)) return true;
                continue;
            }
            if (name == "System.Windows.Data.DataSourceProvider" ||
                current.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeDescriptionProviderAttribute"))
                return true;
        }
        return type.AllInterfaces.Any(candidate => candidate.ToDisplayString() is
            "System.ComponentModel.ICustomTypeDescriptor" or "System.Reflection.ICustomTypeProvider" or
            "System.Dynamic.IDynamicMetaObjectProvider" ||
            !explicitSource && candidate.ToDisplayString() == "System.Collections.IEnumerable");
    }

    internal static DiagnosticInfo Report(BindingContext context, int line, int column, string message)
    {
        var diagnostic = new DiagnosticInfo("TX0215", "Compiled binding: " + message,
            context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        return diagnostic;
    }
}
