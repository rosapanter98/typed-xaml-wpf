using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

// Native-specific checks use WPF's authored namescope and stock control metadata.
internal static partial class WpfBindingPathValidator
{
    internal const string ElementPathDiagnosticId = "TX0219";
    internal const string DefaultTwoWayDiagnosticId = "TX0224";
    internal const string ItemPathDiagnosticId = "TX0230";
    private const string DataContextPrefix = "DataContext.";

    private static bool UsesFindAncestor(XamlObjectNode binding, INamedTypeSymbol canonicalBinding, BindingContext context)
    {
        var sourceAttributes = binding.PropertyAssignments.Where(assignment => HasExplicitSource(LocalProperty(assignment.PropertyName))).ToArray();
        var sourceElements = binding.PropertyElements.Where(property => HasExplicitSource(LocalProperty(property.PropertyName))).ToArray();
        if (sourceAttributes.Length == 1 && sourceElements.Length == 0 &&
            sourceAttributes[0] is { PropertyName: "RelativeSource", XmlNamespace: "", Condition: null } source)
            return IsFindAncestorMarkup(source.Value, context);
        if (sourceAttributes.Length != 0 || sourceElements.Length != 1) return false;
        var sourceElement = sourceElements[0];
        if (sourceElement.Condition is not null || sourceElement.ObjectValues.Length != 1 ||
            !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(sourceElement.PropertyName, out var owner, out var member) ||
            member != "RelativeSource" ||
            !SymbolEqualityComparer.Default.Equals(canonicalBinding, TypeResolver.ResolveOwnerQualifiedTypeSymbol(owner,
                sourceElement.XmlNamespace, binding.XmlNamespace, context.WithXmlNamespaces(sourceElement.XmlNamespaces)))) return false;

        var relative = sourceElement.ObjectValues[0];
        var relativeType = TypeResolver.ResolveTypeSymbol(relative.XmlNamespace, relative.XmlTypeName, relative.TypeArguments,
            context.WithXmlNamespaces(relative.XmlNamespaces));
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Data", "RelativeSource", context.Compilation, out var canonical) ||
            relativeType is null || !SymbolEqualityComparer.Default.Equals(relativeType, canonical) ||
            !relative.ConstructorArguments.IsEmpty ||
            relative.PropertyElements.Any(property => LocalProperty(property.PropertyName) == "Mode")) return false;
        var ancestorType = relative.PropertyAssignments.Any(assignment => assignment.PropertyName == "AncestorType" &&
            assignment.XmlNamespace.Length == 0 && assignment.Condition is null);
        var mode = relative.PropertyAssignments.FirstOrDefault(assignment => assignment.PropertyName == "Mode" &&
            assignment.XmlNamespace.Length == 0);
        return ancestorType && (mode is null || mode.Condition is null && Literal(mode.Value) == "FindAncestor");

        static string Literal(string value) => XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
    }

    internal static string LowerAncestorMarkup(string value, BindingContext context, int line, int column)
    {
        if (value.IndexOf(":DataType", StringComparison.Ordinal) < 0 ||
            !MarkupParser.TryParseMarkupExtension(value, out var markup) ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding) return value;

        var annotations = markup.Arguments.Where(argument => IsDataTypeOption(argument, context)).ToArray();
        if (annotations.Length == 0) return value;
        if (!context.Document.IsClassBacked || annotations.Length != 1 || !TryGetAncestorPath(markup, context, out _))
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0218",
                "Binding x:DataType requires a single declaration, a FindAncestor RelativeSource and a DataContext property path in a class-backed Native view.",
                context.Document.FilePath, line, column, true));
            return value;
        }
        var token = XamlQuotedValueSemantics.TrimAndUnquote(annotations[0].Value).Trim();
        if (TypeResolver.ResolveTypeToken(token, context) is not INamedTypeSymbol { TypeKind: not TypeKind.Error })
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0200", "Cannot resolve Binding x:DataType '" + token + "'.",
                context.Document.FilePath, line, column, true));
            return value;
        }
        return MarkupExtensionResolver.RewriteMarkupArguments(value, markup, replacements: null, omitPosition: annotations[0].Position);
    }

    internal static bool IsDataTypeOption(MarkupExtensionArgument argument, BindingContext context) =>
        argument.IsNamed && argument.Name is { } name &&
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var localName) &&
        localName == "DataType" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && uri == WpfXmlNamespaces.Xaml;

    private static bool TryGetAncestorPath(MarkupExtensionInfo markup, BindingContext context, out string path)
    {
        path = string.Empty;
        var sources = markup.Arguments.Where(argument => argument.IsNamed && HasExplicitSource(argument.Name!)).ToArray();
        if (sources.Length != 1 || sources[0].Name != "RelativeSource" ||
            !IsFindAncestorMarkup(sources[0].RawValue ?? sources[0].Value, context) ||
            !TryGetMarkupPath(markup, out path)) return false;
        var normalized = XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
        return markup.PositionalArguments.Length <= 1 &&
            normalized.StartsWith(DataContextPrefix, StringComparison.Ordinal) &&
            TryParseSimplePath(normalized.Substring(DataContextPrefix.Length), out _);
    }

    private static bool IsFindAncestorMarkup(string value, BindingContext context)
    {
        if (!MarkupParser.TryParseMarkupExtension(value, out var markup) ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.RelativeSource ||
            !markup.NamedArguments.ContainsKey("AncestorType")) return false;
        var modes = markup.Arguments.Where(argument => !argument.IsNamed || argument.Name == "Mode").ToArray();
        return modes.Length == 0 ||
            modes.Length == 1 && XamlQuotedValueSemantics.TrimAndUnquote(modes[0].Value).Trim() == "FindAncestor";
    }

    private static void ValidateMarkup(XamlPropertyAssignment assignment, BindingContext context, XamlObjectNode node,
        INamedTypeSymbol? elementTarget, Lazy<PageNames>? pageNames, INamedTypeSymbol? itemsSourceType)
    {
        var value = assignment.Value;
        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(value)) return;
        var mayHaveAnnotation = pageNames is not null && value.IndexOf(":DataType", StringComparison.Ordinal) >= 0;
        var mayHaveElementSource = elementTarget is not null && !assignment.IsAttached && assignment.XmlNamespace.Length == 0 &&
            assignment.Condition is null && (value.IndexOf("RelativeSource", StringComparison.Ordinal) >= 0 ||
                value.IndexOf("ElementName", StringComparison.Ordinal) >= 0 ||
                value.IndexOf(":Self", StringComparison.Ordinal) >= 0);
        if ((context.DataType is null && !mayHaveAnnotation && !mayHaveElementSource) ||
            !MarkupParser.TryParseMarkupExtension(value, out var markup)) return;
        if (pageNames is not null && GetRelativeSourceShorthand(markup, context) == "Self")
        {
            if (mayHaveElementSource && elementTarget is not null && !HasRelativeShorthandSourceOption(markup, context))
                ValidateElementPath(markup, assignment, node, elementTarget, context, pageNames, impliedSelf: true);
            return;
        }
        if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding) return;
        markup.NamedArguments.TryGetValue("Mode", out var mode);
        var defaultTwoWayTarget = GetStockDefaultTwoWayTarget(assignment, elementTarget, context);
        if (mayHaveAnnotation)
        {
            var annotations = markup.Arguments.Where(argument => IsDataTypeOption(argument, context)).ToArray();
            if (annotations.Length != 0)
            {
                if (annotations.Length == 1 && TryGetAncestorPath(markup, context, out var ancestorPath) &&
                    TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(annotations[0].Value).Trim(), context)
                        is INamedTypeSymbol { TypeKind: not TypeKind.Error } model)
                    ValidatePath(ancestorPath, mode, context.WithDataType(model), assignment.Line, assignment.Column,
                        ancestorDataContext: true, defaultTwoWayTarget: defaultTwoWayTarget, authoredAssignment: assignment);
                return;
            }
        }
        if (!markup.NamedArguments.Keys.Any(HasExplicitSource) && TryGetMarkupPath(markup, out var path))
        {
            var sourceType = ValidatePath(path, mode, context, assignment.Line, assignment.Column,
                defaultTwoWayTarget: defaultTwoWayTarget, authoredAssignment: assignment,
                allowTypoRepair: node.Condition is null &&
                    !markup.NamedArguments.Keys.Any(name => string.Equals(name, "BindsDirectlyToSource", StringComparison.OrdinalIgnoreCase)));
            if (assignment.PropertyName == "ItemsSource" && itemsSourceType is not null && elementTarget is not null &&
                sourceType is not null && !IsWpfView(sourceType))
                ValidateItemPaths(assignment, node, elementTarget, itemsSourceType, context);
        }
        else if (mayHaveElementSource && elementTarget is not null &&
            (markup.NamedArguments.ContainsKey("RelativeSource") || markup.NamedArguments.ContainsKey("ElementName")))
            ValidateElementPath(markup, assignment, node, elementTarget, context, pageNames);
    }

    private static void ValidateItemPaths(XamlPropertyAssignment itemsSource, XamlObjectNode node,
        INamedTypeSymbol target, INamedTypeSymbol itemType, BindingContext context)
    {
        if (target.MetadataName is not ("ComboBox" or "ListBox" or "ListView") ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", target.MetadataName, context.Compilation, out var stock) ||
            !SymbolEqualityComparer.Default.Equals(stock, target) ||
            !ReferenceEquals(GetDirectAssignment(node, "ItemsSource"), itemsSource))
            return;

        var display = GetDirectAssignment(node, "DisplayMemberPath");
        var selectedValue = GetDirectAssignment(node, "SelectedValuePath");
        if (display is not null) ValidateItemPath(display, itemType, context);
        if (selectedValue is not null) ValidateItemPath(selectedValue, itemType, context);
    }

    private static XamlPropertyAssignment? GetDirectAssignment(XamlObjectNode node, string propertyName)
    {
        var matches = node.PropertyAssignments.Where(assignment => LocalProperty(assignment.PropertyName) == propertyName).Take(2).ToArray();
        return matches.Length == 1 && matches[0] is { XmlNamespace: "", IsAttached: false, Condition: null } assignment &&
            assignment.PropertyName == propertyName &&
            !node.PropertyElements.Any(property => LocalProperty(property.PropertyName) == propertyName) ? assignment : null;
    }

    // Views and typed lists can replace the members visible to WPF.
    private static bool IsWpfView(ITypeSymbol collection) =>
        collection is INamedTypeSymbol named && named.AllInterfaces.Prepend(named).Any(type =>
            type.ToDisplayString() is "System.ComponentModel.ICollectionView" or "System.ComponentModel.ITypedList");

    private static void ValidateItemPath(XamlPropertyAssignment assignment, ITypeSymbol item, BindingContext context)
    {
        var path = assignment.Value.Trim();
        if (!TryParseSimplePath(path, out var segments)) return;
        var source = item;
        foreach (var segment in segments)
        {
            if (source is not INamedTypeSymbol named || IsRuntimeShaped(named)) return;
            var property = TypeMemberFinder.FindProperty(named, segment.MemberName);
            if (property?.IsStatic == true) return; // Keep native static-property semantics.
            if (property is not { IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public })
            {
                if (named.IsSealed)
                    context.Diagnostics.Add(new DiagnosticInfo(ItemPathDiagnosticId,
                        assignment.PropertyName + " '" + path + "': '" + segment.MemberName +
                        "' is not a readable property on '" + named.ToDisplayString() + "'.",
                        context.Document.FilePath, assignment.Line, assignment.Column, false));
                return;
            }
            source = property.Type;
        }
    }

    private static string? GetStockDefaultTwoWayTarget(XamlPropertyAssignment assignment, INamedTypeSymbol? target, BindingContext context)
    {
        if (target is null || assignment.Condition is not null) return null;
        if (assignment.IsAttached)
            return WpfCompiledBinding.IsStockSelectorSelectionTarget(assignment, target, context)
                ? "Selector.IsSelected" : null;
        if (assignment.XmlNamespace.Length != 0) return null;

        var property = assignment.PropertyName;
        return WpfCompiledBinding.IsStockEditableTarget(target, property, context.Compilation)
            ? target.MetadataName + "." + property
            : null;
    }

    private static void ValidateElementPath(MarkupExtensionInfo markup, XamlPropertyAssignment assignment,
        XamlObjectNode node, INamedTypeSymbol target, BindingContext context, Lazy<PageNames>? pageNames,
        bool impliedSelf = false)
    {
        var sources = markup.Arguments.Where(argument => argument.IsNamed && HasExplicitSource(argument.Name!)).Take(2).ToArray();
        if ((!impliedSelf && sources.Length != 1) || markup.PositionalArguments.Length > 1 ||
            !TryGetMarkupPath(markup, out var path)) return;
        path = XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
        if (!TryParseSimplePath(path, out var segments) ||
            !WpfCompiledBinding.HasWritableDependencyProperty(target, assignment.PropertyName, attached: false, context: context)) return;

        var argument = impliedSelf ? default : sources[0];
        INamedTypeSymbol? source;
        var pageRootSource = false;
        string description;
        if (impliedSelf || argument.Name == "RelativeSource" && IsSelfMarkup(argument.RawValue ?? argument.Value, context))
        {
            source = target;
            description = "RelativeSource Self";
        }
        else if (argument.Name == "ElementName" && pageNames is not null)
        {
            var name = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
            var names = pageNames.Value;
            if (!names.Targets.Contains(node) || !names.Sources.TryGetValue(name, out var namedSource)) return;
            (source, pageRootSource) = namedSource;
            description = "ElementName '" + name + "'";
        }
        else return;

        if (source is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element) ||
            element is null || !TypeMemberFinder.IsSameOrDerivedFrom(source, element)) return;
        if (pageRootSource)
        {
            if (HasCustomPropertyProvider(source, context)) return;
        }
        else if (!WpfKnownTypeResolver.TryResolve(source.ContainingNamespace.ToDisplayString(), source.MetadataName,
                     context.Compilation, out var knownType) || !SymbolEqualityComparer.Default.Equals(source, knownType)) return;

        var member = segments[0].MemberName;
        if (TypeMemberFinder.FindProperty(source, member) is not null ||
            WpfSemanticBinder.FindDependencyPropertyFieldName(source, member) is not null) return;

        // WPF can supply properties through runtime registration and descriptors. Later
        // segments can also cross into a derived type or a dynamic DataContext.
        var diagnostic = new DiagnosticInfo(ElementPathDiagnosticId,
            description + " binding path '" + path + "': '" + member + "' was not found on '" + source.ToDisplayString() + "'.",
            context.Document.FilePath, assignment.Line, assignment.Column, false);
        context.Diagnostics.Add(diagnostic);
        context.RecordMissingBindingMember?.Invoke(diagnostic, assignment, 0, member);
    }

    internal static string? GetRelativeSourceShorthand(MarkupExtensionInfo markup, BindingContext context) =>
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var local) &&
        local is "Self" or "TemplatedParent" && markup.Name == prefix + ":" + local &&
        context.XmlNamespaces.TryGetValue(prefix, out var uri) && uri == WpfXmlNamespaces.TypedXaml ? local : null;

    internal static bool HasRelativeShorthandSourceOption(MarkupExtensionInfo markup, BindingContext context) =>
        markup.NamedArguments.Keys.Any(HasExplicitSource) ||
        markup.Arguments.Any(argument => IsDataTypeOption(argument, context));

    private static bool IsSelfMarkup(string value, BindingContext context) =>
        MarkupParser.TryParseMarkupExtension(value, out var relative) &&
        WpfMarkupExtensionSemantics.Classify(relative.Name, context) == XamlMarkupExtensionKind.RelativeSource &&
        relative.Arguments.Length == 1 && relative.Arguments[0].Name is null or "Mode" &&
        XamlQuotedValueSemantics.TrimAndUnquote(relative.Arguments[0].Value).Trim() == "Self";

    private static bool HasCustomPropertyProvider(INamedTypeSymbol source, BindingContext context)
    {
        if (source.AllInterfaces.Any(type => type.ToDisplayString() is "System.ComponentModel.ICustomTypeDescriptor" or
                "System.Reflection.ICustomTypeProvider" or "System.Dynamic.IDynamicMetaObjectProvider"))
            return true;
        WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyObject", context.Compilation, out var dependencyObject);
        for (var type = source; type is not null; type = type.BaseType)
        {
            // The stock DependencyObject provider supplies the native DP surface already considered below.
            if (!SymbolEqualityComparer.Default.Equals(type, dependencyObject) &&
                type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeDescriptionProviderAttribute"))
                return true;
        }
        return false;
    }

    private static PageNames CollectPageNames(BindingContext context, CancellationToken cancellationToken, bool genericChildren)
    {
        var names = new PageNames(new HashSet<XamlObjectNode>(),
            new Dictionary<string, (INamedTypeSymbol? Type, bool IsPageRoot)>(StringComparer.Ordinal));
        WpfElementSource.VisitPageScope(context, (node, type, nodeContext, conditional) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isPageRoot = ReferenceEquals(node, context.Document.RootObject);
            var rootClass = isPageRoot && type is not null &&
                WpfSemanticBinder.ResolveMemberReceiverType(node, type, nodeContext) is { } receiver &&
                TypeMemberFinder.IsSameOrDerivedFrom(receiver, type) ? receiver : null;
            if (rootClass is not null && WpfElementSource.IsBoundary(node, rootClass, nodeContext))
                return false;

            var uncertain = conditional || node.FactoryMethod is not null || type is null;
            if (!uncertain) names.Targets.Add(node);
            var name = WpfRuntimeNameSemantics.Resolve(node, type, nodeContext).Name;
            if (name is not null)
            {
                var sourceType = uncertain || names.Sources.ContainsKey(name) ||
                    node.PropertyAssignments.Any(assignment => assignment.Condition is not null) ? null : isPageRoot ? rootClass : type;
                names.Sources[name] = (sourceType, isPageRoot);
            }
            return node.FactoryMethod is null && type is not null;
        }, genericChildren);
        return names;
    }

    private sealed record PageNames(HashSet<XamlObjectNode> Targets, Dictionary<string, (INamedTypeSymbol? Type, bool IsPageRoot)> Sources);

    private static bool TryGetMarkupPath(MarkupExtensionInfo markup, out string path)
    {
        path = markup.PositionalArguments.Length > 0 ? markup.PositionalArguments[0] : "";
        // Path is assigned after construction. Malformed options retain their owning diagnostics.
        var hasNamedPath = false;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed || !string.Equals(argument.Name, "Path", StringComparison.OrdinalIgnoreCase)) continue;
            if (hasNamedPath || argument.Name != "Path") return false;
            hasNamedPath = true;
            path = argument.Value;
        }
        return true;
    }

    internal static bool TryParseSimplePath(string path, out ImmutableArray<CompiledBindingPathSegment> segments) =>
        CompiledBindingPathParser.TryParse(path, out segments, out var notCount, out _) && notCount == 0 && !segments.IsEmpty &&
        !segments.Any(segment => !segment.Indexers.IsEmpty || segment.CastTypeToken is not null || segment.IsMethodCall ||
            segment.AcceptsNull || segment.IsAttachedProperty || segment.StreamCount != 0) &&
        path == string.Join(".", segments.Select(segment => segment.MemberName));

}
