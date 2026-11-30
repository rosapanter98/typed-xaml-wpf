using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Explicit compiler-only, typed property access with native WPF binding lifetime.</summary>
internal static class WpfCompiledBinding
{
    internal const string XmlNamespace = "urn:wxsg";
    internal const string BindingKind = "TypedOneWay";
    internal const string TwoWayBindingKind = "TypedTwoWay";
    private static readonly MarkupExpressionParser Parser = new();

    private sealed record PathStep(ITypeSymbol Receiver, ITypeSymbol ValueType, IPropertySymbol? Property, string? IndexArgument);

    private enum ColumnUse
    {
        None,
        Primary,
        PrimaryMultiBindingChild,
        Clipboard,
        HyperlinkLabel
    }

    private static bool IsMarker(MarkupExtensionInfo markup, BindingContext context)
        => XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var local) &&
            local == "Bind" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && uri == XmlNamespace;

    internal static bool IsDirectMarker(string raw, BindingContext context)
        => Parser.TryParseMarkupExtension(raw.Trim(), out var markup) && IsMarker(markup, context);

    internal static bool HasElementName(string raw, BindingContext context)
        => Parser.TryParseMarkupExtension(raw.Trim(), out var markup) && IsMarker(markup, context) &&
            markup.NamedArguments.ContainsKey("ElementName");

    internal static bool HasExplicitSource(string raw, BindingContext context)
        => Parser.TryParseMarkupExtension(raw.Trim(), out var markup) && IsMarker(markup, context) &&
            (markup.NamedArguments.ContainsKey("ElementName") || markup.NamedArguments.ContainsKey("RelativeSource"));

    internal static bool ContainsMarker(string raw, BindingContext context)
        => Parser.TryParseMarkupExtension(raw.Trim(), out var markup) &&
            (IsMarker(markup, context) || markup.Arguments.Any(argument => ContainsMarker(argument.RawValue ?? argument.Value, context)));

    internal static bool IsDeferredScope(INamedTypeSymbol? type, BindingContext context)
        => new[] { "System.Windows.Style", "System.Windows.ResourceDictionary", "System.Windows.Controls.DataGridColumn" }
            .Any(name => type is not null && context.Compilation.GetTypeByMetadataName(name) is { } expected &&
                TypeMemberFinder.IsSameOrDerivedFrom(type, expected));

    public static bool TryBind(XamlPropertyAssignment assignment, INamedTypeSymbol targetOwner, string targetProperty,
        bool attached, INamedTypeSymbol? targetObjectType, BindingContext context, out string expression,
        out string bindingKind, bool allowTwoWay = false)
        => TryBindCore(assignment, targetOwner, targetProperty, attached, targetObjectType, context,
            requiresDependencyPropertyTarget: true, allowTwoWay, out expression, out _, out bindingKind);

    internal static bool TryBindNativeColumn(XamlPropertyAssignment assignment, XamlObjectNode node,
        INamedTypeSymbol? columnType, BindingContext context, out string expression, out string sortPath, out string bindingKind)
    {
        expression = string.Empty;
        sortPath = string.Empty;
        bindingKind = BindingKind;
        if (!context.Document.IsClassBacked) return false;

        if (WpfDataGridRowType.IsClipboardContentBindingProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, columnType, context))
        {
            // ClipboardContentBinding is independent of a column's display and sort path.
            return TryBindCore(assignment, columnType!, "ClipboardContentBinding", false, columnType, context,
                requiresDependencyPropertyTarget: false, allowTwoWay: true, out expression, out _, out bindingKind,
                columnUse: ColumnUse.Clipboard);
        }

        if (WpfDataGridRowType.IsHyperlinkContentBindingProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, columnType, context))
        {
            // WPF uses the label only for display. Sort and the URI editor use Binding.
            return TryBindCore(assignment, columnType!, "ContentBinding", false, columnType, context,
                requiresDependencyPropertyTarget: false, allowTwoWay: true, out expression, out _, out bindingKind,
                columnUse: ColumnUse.HyperlinkLabel);
        }

        var bindingMember = WpfDataGridRowType.GetPrimaryBindingMember(assignment.PropertyName, assignment.XmlNamespace,
            node.XmlNamespace, columnType, context);
        if (bindingMember is null) return false;

        // WPF stores this BindingBase and applies it to each generated cell.
        if (!TryBindCore(assignment, columnType!, bindingMember,
                false, columnType, context, requiresDependencyPropertyTarget: false, allowTwoWay: true,
                out expression, out sortPath, out bindingKind, columnUse: ColumnUse.Primary))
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

    internal static bool TryBindNativeTrigger(XamlPropertyAssignment assignment, INamedTypeSymbol owner,
        BindingContext context, out string expression)
        // The caller has identified a native read sink on a directly owned trigger or condition.
        => TryBindCore(assignment, owner, "Binding", false, owner, context,
            requiresDependencyPropertyTarget: false, allowTwoWay: false, out expression, out _, out _);

    internal static bool TryBindNativeDeferredRead(XamlPropertyAssignment assignment, XamlObjectNode node,
        INamedTypeSymbol owner, string propertyName, ITypeSymbol propertyType, INamedTypeSymbol? lookupType,
        BindingContext context, out string expression)
    {
        expression = string.Empty;
        var isGridViewDisplay = propertyName == "DisplayMemberBinding" && context.Document.IsClassBacked;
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
        if (isGridViewDisplay && string.IsNullOrWhiteSpace(node.DataType))
            context = context.WithDataType(null, MissingDataTypeReason.ScopeBoundary);

        return TryBindCore(assignment, owner, propertyName, false, null, context,
            requiresDependencyPropertyTarget: false, allowTwoWay: false, out expression, out _, out _);
    }

    internal static void BindNativeCollectionChild(XamlPropertyAssignment path,
        ImmutableArray<XamlPropertyAssignment> assignments, BindingContext context,
        bool allowTwoWay, bool retainClipboardWriter, out string expression, out string bindingKind)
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
            objectForm: true);
    }

    private static bool TryBindCore(XamlPropertyAssignment assignment, INamedTypeSymbol targetOwner, string targetProperty,
        bool attached, INamedTypeSymbol? targetObjectType, BindingContext context, bool requiresDependencyPropertyTarget,
        bool allowTwoWay, out string expression, out string sortPath, out string bindingKind,
        ColumnUse columnUse = ColumnUse.None)
    {
        if (Parser.TryParseMarkupExtension(assignment.Value.Trim(), out var markup) && IsMarker(markup, context))
            return BindCore(markup, assignment, targetOwner, targetProperty, attached, targetObjectType, context,
                requiresDependencyPropertyTarget, allowTwoWay, out expression, out sortPath, out bindingKind, columnUse);
        expression = string.Empty;
        sortPath = string.Empty;
        bindingKind = BindingKind;
        return false;
    }

    private static bool BindCore(MarkupExtensionInfo markup, XamlPropertyAssignment assignment, INamedTypeSymbol? targetOwner,
        string targetProperty, bool attached, INamedTypeSymbol? targetObjectType, BindingContext context,
        bool requiresDependencyPropertyTarget, bool allowTwoWay, out string expression, out string sortPath, out string bindingKind,
        ColumnUse columnUse = ColumnUse.None, bool objectForm = false)
    {
        sortPath = string.Empty;
        bindingKind = BindingKind;
        expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneWay }";
        var mode = markup.NamedArguments.TryGetValue("Mode", out var modeText)
            ? XamlQuotedValueSemantics.TrimAndUnquote(modeText).Trim() : "OneWay";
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
        var explicitSource = WpfExplicitBindingSource.TryResolve(markup, targetObjectType, context,
            requiresDependencyPropertyTarget, out var sourceType, out var sourceOption, out var sourceError);
        if (explicitSource)
        {
            failure ??= sourceError;
            context = context.WithDataType(sourceType);
            // Stock WPF observes dependency properties and explicit sources using its native paths.
            requiresNotifications = false;
        }
        var path = markup.PositionalArguments.Length == 1 ? markup.PositionalArguments[0] :
            markup.NamedArguments.TryGetValue("Path", out var namedPath) ? namedPath : "";
        path = XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
        var hasIndexers = path.IndexOf('[') >= 0;
        var startsWithIndexer = hasIndexers && path[0] == '[';
        var dataType = context.DataType;
        if (context.Compilation.Language != LanguageNames.CSharp ||
            !context.Document.IsClassBacked && context.NativeTemplateFactoryOwner is null)
            failure ??= "This prototype requires a C# class-backed generated view.";
        else if (!context.CompiledBindingsAllowed)
            failure ??= "This deferred resource, style or column target requires native Binding.";
        else if (dataType is null)
            failure ??= "This scope requires an explicit, resolvable x:DataType; use Binding for dynamic contexts.";
        else if (!startsWithIndexer && !IsReadSource(dataType, requiresNotifications, explicitSource))
            failure ??= explicitSource
                ? "The selected WPF source must have a statically resolvable CLR type; use Binding for dynamic sources."
                : "x:DataType must be an ordinary reference-type " +
                  (requiresNotifications ? "INotifyPropertyChanged " : "") + "source; use Binding for providers or collections.";
        else if (requiresDependencyPropertyTarget &&
            (targetObjectType is null || context.Compilation.GetTypeByMetadataName("System.Windows.DependencyObject") is not { } dependencyObject ||
             !TypeMemberFinder.IsSameOrDerivedFrom(targetObjectType, dependencyObject) ||
             !HasWritableDependencyProperty(targetOwner!, targetProperty, attached, context)))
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
                if (!WpfCompiledIndexer.TryParse(XamlQuotedValueSemantics.TrimAndUnquote(raw).Trim(),
                        startsWithIndexer, out indexedAccess))
                    failure ??= "Use a single nonnegative integer or double-quoted string literal in each indexer.";
            }
        }
        else if (!TryParsePath(path, out memberNames))
            failure ??= "Use a dotted chain of readable properties; conditional access, calls and operators require another binding form.";
        if (markup.Arguments.Where(argument => argument.IsNamed).GroupBy(argument => argument.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            failure ??= "Repeated options are not supported.";
        var options = new List<string>();
        if (sourceOption is not null) options.Add(sourceOption);
        List<(int Position, string Name, string Value)>? nativeArguments = null;
        // ImmutableDictionary enumeration can differ across compiler processes.
        // Options are literals; emit a stable order without changing evaluation.
        foreach (var option in markup.Arguments.Where(option => option.IsNamed).OrderBy(option => option.Name, StringComparer.Ordinal))
        {
            var name = option.Name!;
            var isConversionOption = name is "Converter" or "ConverterParameter";
            // XML attributes have already been unquoted by the XML reader.
            var preserveXmlValue = objectForm && isConversionOption;
            var value = preserveXmlValue ? option.Value : XamlQuotedValueSemantics.TrimAndUnquote(option.Value);
            if (name is "Path" or "Mode" or "ElementName" or "RelativeSource") continue;
            if (allowsSourceOptions && name == "UpdateSourceTrigger")
            {
                if (value is "Default" or "PropertyChanged" or "LostFocus" or "Explicit")
                    options.Add("UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger." + value);
                else
                    failure ??= "UpdateSourceTrigger must be Default, PropertyChanged, LostFocus or Explicit.";
                continue;
            }
            if (allowsSourceOptions && name == "Delay")
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay) && delay >= 0)
                    options.Add("Delay = " + delay.ToString(CultureInfo.InvariantCulture));
                else
                    failure ??= "Delay requires a nonnegative 32-bit integer in milliseconds.";
                continue;
            }
            if (name is ("NotifyOnSourceUpdated" or "NotifyOnTargetUpdated") ||
                name == "IsAsync" && context.NativeBindingArguments is not null ||
                name is ("ValidatesOnDataErrors" or "ValidatesOnNotifyDataErrors" or "NotifyOnValidationError") &&
                    (allowsSourceOptions || context.NativeBindingArguments is not null) ||
                allowsSourceOptions && name == "ValidatesOnExceptions")
            {
                if (bool.TryParse(value, out var flag))
                    options.Add(name + " = " + (flag ? "true" : "false"));
                else
                    failure ??= "Option '" + name + "' requires a Boolean literal.";
                continue;
            }
            if (isConversionOption ? context.NativeBindingArguments is null :
                name is not ("FallbackValue" or "TargetNullValue" or "StringFormat" or "BindingGroupName" or "ConverterCulture"))
            { failure ??= "Option '" + name + "' is not supported; use Binding for this behavior."; continue; }
            // Normalization can turn an escaped opening brace into a literal brace.
            var rawValue = preserveXmlValue ? option.Value :
                XamlQuotedValueSemantics.TrimAndUnquote(option.RawValue ?? option.Value);
            if (rawValue.StartsWith("{}", StringComparison.Ordinal)) value = value.Substring(2);
            else if (rawValue.StartsWith("{", StringComparison.Ordinal))
            {
                if (name != "StringFormat" && Parser.TryParseMarkupExtension(rawValue, out var nested))
                {
                    var kind = WpfMarkupExtensionSemantics.Classify(nested.Name, context);
                    if (kind == XamlMarkupExtensionKind.Null && nested.Arguments.IsEmpty)
                    { options.Add(name + " = null"); continue; }
                    if (isConversionOption && TryGetNativeConversionMarkup(rawValue, nested, kind, context, out var nativeMarkup))
                    {
                        (nativeArguments ??= new()).Add((option.Position, name, nativeMarkup));
                        continue;
                    }
                }
                failure ??= name switch
                {
                    "Converter" => "Converter requires StaticResource, x:Static, or x:Null.",
                    "ConverterParameter" => "ConverterParameter requires a literal, StaticResource, x:Static, or x:Null.",
                    _ => "Option '" + name + "' accepts a literal or x:Null only in this prototype."
                };
                continue;
            }
            if (name == "Converter")
            { failure ??= "Converter requires StaticResource, x:Static, or x:Null."; continue; }
            var literal = CodeGenUtilities.EscapeStringLiteral(value);
            var optionExpression = name == "ConverterCulture"
                ? "global::System.Globalization.CultureInfo.GetCultureInfoByIetfLanguageTag(" + literal + ")"
                : literal;
            options.Add(name + " = " + optionExpression);
        }
        var steps = new List<PathStep>();
        WpfDependencyPropertyRegistration? sourceRegistration = null;
        if (failure is null && !TryResolvePath(memberNames, indexedAccess, context, requiresNotifications, explicitSource,
                allowSetterOnlyLeaf: mode == "OneWayToSource", allowReadOnlyValues: explicitSource && mode is ("OneWay" or "OneTime"),
                out steps, out sourceRegistration, out var pathError))
            failure = "Path '" + path + "': " + pathError;
        var emitsWriter = false;
        if (failure is null && canWriteSource && (!explicitSource || writesSource || steps[steps.Count - 1].IndexArgument is not null))
        {
            var writeFailure = GetWriteFailure(context, steps[steps.Count - 1], path, mode, sourceRegistration);
            emitsWriter = writeFailure is null;
            // WPF resolves Default from the runtime target's metadata. A
            // read-only leaf is valid when that metadata selects OneWay.
            if (writesSource)
                failure = writeFailure;
        }
        if (failure is not null) { Report(context, assignment.Line, assignment.Column, failure); return true; }
        if (nativeArguments is not null)
            context.NativeBindingArguments![(assignment.Line, assignment.Column)] = nativeArguments
                .OrderBy(argument => argument.Position).Select(argument => (argument.Name, argument.Value)).ToImmutableArray();
        var emitsDescriptorWriter = emitsWriter && (!explicitSource || steps[steps.Count - 1].IndexArgument is not null);
        if (emitsDescriptorWriter) bindingKind = TwoWayBindingKind;
        sortPath = string.Join(".", memberNames);
        var pathParts = new List<string>();
        var pathParameters = new List<string>();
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
                    AddPathParameter(EmitObservedAccessor(step.Receiver, step.Receiver, notificationName, "__source => __source"));
                    accessorName = CodeGenUtilities.EscapeStringLiteral("[" + argument + "]");
                }
                var access = "__source[" + argument + "]";
                AddPathParameter(EmitObservedAccessor(step.Receiver, step.ValueType, accessorName, "__source => " + access,
                    writable ? access + " = __value" : null));
            }
            else if (explicitSource)
                pathParts.Add(step.Property!.Name);
            else
                AddPathParameter(EmitObservedProperty((INamedTypeSymbol)step.Receiver, step.Property!, writable));
        }
        var pathFormat = string.Join(".", pathParts);
        var parameters = pathParameters.Count == 0 ? "(object[])null" : string.Join(", ", pathParameters);
        expression = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode." + mode + ", " +
            "Path = new global::System.Windows.PropertyPath(" + CodeGenUtilities.EscapeStringLiteral(pathFormat) + ", " +
            parameters + ")" + (options.Count == 0 ? "" : ", " + string.Join(", ", options)) + " }";
        return true;

        void AddPathParameter(string parameter)
        {
            pathParts.Add("(" + pathParameters.Count + ")");
            pathParameters.Add(parameter);
        }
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
            (IsMarker(markup, context) || WpfExpressionOptions.IsMarker(value, context) ||
             markup.Arguments.Any(argument => ContainsCompilerMarkup(argument.RawValue ?? argument.Value, context)));
    }

    internal static string EmitObservedProperty(INamedTypeSymbol receiver, IPropertySymbol property, bool writable = false)
    {
        var read = writable && property.GetMethod is null
            ? "_ => throw new global::System.ArgumentException(\"The source property has no getter.\")"
            : "__source => __source.@" + property.Name;
        return EmitObservedAccessor(receiver, property.Type, CodeGenUtilities.EscapeStringLiteral(property.Name),
            read, writable ? SetterExpression(property) : null);
    }

    private static string EmitObservedAccessor(ITypeSymbol receiver, ITypeSymbol valueType, string name,
        string read, string? write = null)
        => (write is not null ? "new __WXSG_WritableProperty<" : "new __WXSG_ObservedProperty<") +
            receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ", " +
            valueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(" +
            name + ", " + read +
            (write is not null ? ", (__source, __value) => " + write : "") + ")";

    private static string? GetWriteFailure(BindingContext context,
        PathStep destination, string path, string mode,
        WpfDependencyPropertyRegistration? sourceRegistration)
    {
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

    private static bool TryParsePath(string path, out string[] names)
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

    private static bool TryResolvePath(string[] names, string? indexedAccess, BindingContext context, bool requiresNotifications, bool explicitSource,
        bool allowSetterOnlyLeaf, bool allowReadOnlyValues,
        out List<PathStep> steps,
        out WpfDependencyPropertyRegistration? sourceRegistration, out string? error)
    {
        steps = new List<PathStep>();
        sourceRegistration = null;
        error = null;
        // A missing root cannot form a supported property path. Prefer the serial
        // page immediately; Roslyn still owns the full diagnostic and its wording.
        if (indexedAccess is null && context.ValidationSession is { } session &&
            TypeMemberFinder.FindProperty(context.DataType!, names[0]) is null)
            session.RequireSerial();
        // Validate C# member identity once, preserving the project's language/features.
        // This tree is never evaluated: WPF reads each segment separately at runtime.
        var parameters = context.DataType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " source";
        var access = indexedAccess ?? ("source." + string.Join(".", names.Select(name => "@" + name)));
        var validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateTypedPath", parameters, access);
        var diagnostic = validation.Diagnostics.FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        // CS0154 is a missing getter. A source-only path still reads every receiver
        // leading to the final member, so validate the full assignment in context.
        if (allowSetterOnlyLeaf && diagnostic?.Id == "CS0154")
        {
            validation = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateTypedWritePath",
                parameters, access + " = default", returnType: "void");
            diagnostic = validation.Diagnostics.FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
        }
        if (diagnostic is not null) { error = diagnostic.GetMessage(); return false; }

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
            if (receiverType is null || !IsReadSource(receiverType, requiresNotifications, explicitSource, allowReadOnlyValues))
            {
                error = explicitSource
                    ? "Receiver of '" + member.Name + "' cannot be resolved by a statically checked WPF path; use Binding for this source."
                    : "Receiver of '" + member.Name + "' must be an ordinary reference-type " +
                      (requiresNotifications ? "INotifyPropertyChanged " : "") + "source; use Binding for providers, collections or value receivers.";
                return false;
            }
            if (model.GetSymbolInfo(member).Symbol is not IPropertySymbol property || property.IsStatic || property.IsIndexer ||
                (property.GetMethod?.DeclaredAccessibility != Accessibility.Public &&
                 !(allowSetterOnlyLeaf && ReferenceEquals(member, leaf) && property.GetMethod is null)) ||
                property.ReturnsByRef || property.ReturnsByRefReadonly ||
                property.Type.IsRefLikeType || property.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            { error = "'" + member.Name + "' must be a public readable instance property on '" + receiverType.ToDisplayString() + "'."; return false; }
            if (explicitSource &&
                WpfExplicitBindingSource.FindDependencyProperty(receiverType, property, validation.Compilation, out var registration) is { } field)
            {
                if (!SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType) ||
                    registration is not null && !SymbolEqualityComparer.Default.Equals(registration.ValueType, property.Type))
                {
                    error = "'" + property.Name + "' may resolve to a different WPF dependency property at runtime; use Binding for this source.";
                    return false;
                }
                if (ReferenceEquals(member, leaf)) sourceRegistration = registration;
            }
            // Receiver type, rather than declaring owner, retains x:DataType guards,
            // inherited/hidden member identity and explicit interface dispatch.
            steps.Add(new PathStep(receiverType, property.Type, property, null));
        }
        return true;
    }

    private static bool IsReadSource(INamedTypeSymbol type, bool requiresNotifications, bool explicitSource,
        bool allowReadOnlyValues = false)
        => (type.IsReferenceType || allowReadOnlyValues && type.IsValueType && !type.IsRefLikeType &&
            // WPF receives a boxed T or null and cannot access members declared on Nullable<T>.
            type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) &&
            (!requiresNotifications || type.ToDisplayString() == "System.ComponentModel.INotifyPropertyChanged" ||
             type.AllInterfaces.Any(candidate => candidate.ToDisplayString() == "System.ComponentModel.INotifyPropertyChanged")) &&
            !IsRuntimeShaped(type, explicitSource);

    internal static bool HasWritableDependencyProperty(INamedTypeSymbol owner, string name, bool attached, BindingContext context)
    {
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
        return !WpfDependencyPropertyRegistrationResolver.TryResolve(field, context, out var registration, out _) ||
            registration.IsReadOnly is not true;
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
                if (!explicitSource) return true;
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

    internal static void Report(BindingContext context, int line, int column, string message)
        => context.Diagnostics.Add(new DiagnosticInfo("WXSG0215", "Compiled binding: " + message,
            context.Document.FilePath, line, column, true));
}
