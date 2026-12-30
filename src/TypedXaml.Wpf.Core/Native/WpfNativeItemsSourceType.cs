using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Proves the item type of a direct ItemsSource path.</summary>
internal static class WpfNativeItemsSourceType
{
    private static readonly MarkupExpressionParser Parser = new();

    internal sealed class BindingCapture(XamlPropertyAssignment assignment, Compilation compilation)
    {
        internal XamlPropertyAssignment Assignment { get; } = assignment;
        internal INamedTypeSymbol? ItemType { get; private set; }
        internal ITypeSymbol? CollectionType { get; private set; }

        internal void Record(WpfCompiledBinding.BoundValueType value)
        {
            CollectionType = value.Type;
            if (GetItemType(value.Type, value.Compilation) is { } item &&
                WpfValidationTargetTypes.TryMap(item, value.Compilation, compilation, out var mapped))
                ItemType = mapped as INamedTypeSymbol;
        }
    }

    internal static INamedTypeSymbol? Infer(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context) =>
        Infer(node, type, context, out _, out _);

    internal static INamedTypeSymbol? Infer(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context,
        out BindingCapture? bindingCapture, out ITypeSymbol? collectionType)
    {
        bindingCapture = null;
        collectionType = null;
        if (!context.CompiledBindingsAllowed || node.Condition is not null || type is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ItemsControl", context.Compilation, out var itemsControl) ||
            itemsControl is null || !TypeMemberFinder.IsSameOrDerivedFrom(type, itemsControl)) return null;

        var attributes = node.PropertyAssignments.Where(attribute => WpfNativeMarkupRewriter.IsCanonicalProperty(
            attribute.PropertyName, attribute.XmlNamespace, node.XmlNamespace, type, context,
            "System.Windows.Controls", "ItemsControl", "ItemsSource")).Take(2).ToArray();
        var properties = node.PropertyElements.Where(property =>
            IsStockPropertyElement(property, node, type, context, "ItemsSource")).Take(2).ToArray();
        if (attributes.Length + properties.Length == 0 && type.Arity == 1 && WpfNativeGenericTypes.HasDirective(node))
            return WpfNativeGenericInference.InferCustomItems(node, type, context, out collectionType);
        if (attributes.Length + properties.Length != 1) return null;
        if (attributes.Length == 1 && attributes[0].Condition is null)
        {
            var assignment = attributes[0];
            // WPF can load a class-backed root into a derived instance. An
            // ordinary inline element is constructed as its authored type.
            var hasExactSelf = context.NativeBindingArguments is not null && context.Document.IsClassBacked &&
                node.FactoryMethod is null &&
                (!ReferenceEquals(node, context.Document.RootObject) ||
                    context.Document.ClassFullName is { } className &&
                    context.Compilation.GetTypeByMetadataName(className) is { IsSealed: true });
            var captureExplicitSource = hasExactSelf
                ? WpfCompiledBinding.HasExplicitSource(assignment.Value, context)
                : context.NativeElementNamesAllowed && WpfCompiledBinding.HasElementName(assignment.Value, context);
            if (captureExplicitSource)
            {
                bindingCapture = new BindingCapture(assignment, context.Compilation);
                return null;
            }
        }
        if (context.DataType is not { } source) return null;

        var usesStockLookup = true;
        var path = attributes.Length == 1
            ? ReadAttributePath(attributes[0], context, out usesStockLookup)
            : ReadBindingPath(properties[0], context);
        if (path is null) return null;
        if (usesStockLookup && (path.Length == 0 || path == "."))
        {
            if (WpfNativePaging.IsPagedRows(source)) collectionType = source;
            return GetItemType(source, context.Compilation, wholeSource: true);
        }
        if (!usesStockLookup)
        {
            // A custom ItemsControl can coerce ItemsSource to another collection.
            var stockTarget = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, itemsControl.ContainingAssembly) &&
                node.FactoryMethod is null && !(context.Document.IsClassBacked && ReferenceEquals(node, context.Document.RootObject));
            if (path.IndexOf('[') >= 0 || stockTarget && WpfCompiledBinding.IsAmbientDependencyObject(source, context.Compilation))
            {
                // The binder resolves typed indexers and proves the runtime identity of named DP paths.
                bindingCapture = new BindingCapture(attributes[0], context.Compilation);
                return null;
            }
        }
        collectionType = ResolvePath(source, path, usesStockLookup);
        return collectionType is null ? null : GetItemType(collectionType, context.Compilation);
    }

    internal static ITypeSymbol? TypedCollection(XamlPropertyAssignment assignment, BindingContext context) =>
        context.DataType is { } source && ReadAttributePath(assignment, context, out var stock) is { Length: > 0 } path &&
        !stock ? ResolvePath(source, path, usesStockLookup: false) : null;

    // Content and ItemsSource have the same restrictions on ordinary WPF property lookup.
    internal static INamedTypeSymbol? InferStockContent(XamlObjectNode node, BindingContext context, string property)
    {
        if (context.DataType is not { } source) return null;
        var content = node.PropertyAssignments.FirstOrDefault(a =>
            a.PropertyName == property && a is { XmlNamespace.Length: 0, Condition: null, IsAttached: false });
        if (content is null || ReadAttributePath(content, context, out var stock) is not { } path || !stock)
            return null;
        return path is "" or "." ? source : ResolvePath(source, path, true) as INamedTypeSymbol;
    }

    internal static ITypeSymbol? ResolvePath(INamedTypeSymbol source, string path, bool usesStockLookup)
    {
        if (!CompiledBindingPathParser.TryParse(path, out var segments, out var notCount, out _) ||
            notCount != 0 || segments.IsEmpty ||
            segments.Any(segment => !segment.Indexers.IsEmpty || segment.CastTypeToken is not null ||
                segment.IsMethodCall || segment.AcceptsNull || segment.IsAttachedProperty || segment.StreamCount != 0) ||
            path != string.Join(".", segments.Select(segment => segment.MemberName))) return null;

        ITypeSymbol result = source;
        foreach (var segment in segments)
        {
            if (result is not INamedTypeSymbol receiver || WpfBindingPathValidator.IsRuntimeShaped(receiver)) return null;
            // Stock Binding resolves names against runtime object types. An x:DataType
            // declares the DataContext contract without fixing its runtime subtype.
            if (usesStockLookup && receiver.IsReferenceType && !receiver.IsSealed) return null;
            var property = TypeMemberFinder.FindProperty(receiver, segment.MemberName);
            if (property is not { IsStatic: false, IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public })
                return null;
            result = property.Type;
        }
        return result;
    }

    internal static bool IsInlineItemTemplate(XamlPropertyElement property, XamlObjectNode owner,
        INamedTypeSymbol? ownerType, BindingContext context, WpfNativeResourceLookup? resources)
    {
        if (property.Condition is not null || property.ObjectValues.Length != 1 || ownerType is null ||
            !IsStockPropertyElement(property, owner, ownerType, context, "ItemTemplate")) return false;
        if (MayRedirectItemTemplate(owner, ownerType, context, resources,
                requireKnownStyle: ownerType.IsGenericType && WpfNativeGenericTypes.HasDirective(owner))) return false;

        var template = property.ObjectValues[0];
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "HierarchicalDataTemplate", context.Compilation, out var hierarchy) ||
            hierarchy is null || TypeResolver.ResolveTypeSymbol(template.XmlNamespace, template.XmlTypeName,
                template.TypeArguments, context.WithXmlNamespaces(template.XmlNamespaces)) is not { } templateType ||
            !TypeMemberFinder.IsSameOrDerivedFrom(templateType, hierarchy)) return true;

        // Stock tree and menu containers reuse hierarchical templates for descendants. Their
        // styles can also replace Header independently of the parent collection's item type.
        return !HasHierarchicalContainers(ownerType, context);
    }

    // These containers are themselves ItemsControls. A nearest-ancestor command
    // binding inside the template would see the container instead of the list.
    internal static bool HasHierarchicalContainers(INamedTypeSymbol ownerType, BindingContext context)
    {
        return IsControl("TreeView") || IsControl("TreeViewItem") || IsControl("Menu") ||
            IsControl("MenuItem") || IsControl("ContextMenu");

        bool IsControl(string name) =>
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", name, context.Compilation, out var type) &&
            type is not null && TypeMemberFinder.IsSameOrDerivedFrom(ownerType, type);
    }

    internal static bool MayRedirectItemTemplate(XamlObjectNode owner, INamedTypeSymbol ownerType, BindingContext context,
        WpfNativeResourceLookup? resources, bool requireKnownStyle = false) =>
        MayRedirectStyle(owner, ownerType, context, resources, requireKnownStyle, source: null);

    internal static bool MayRedirectGenericSource(XamlObjectNode owner, INamedTypeSymbol ownerType, BindingContext context,
        WpfNativeResourceLookup? resources, string source) =>
        (source != "ItemsSource" || string.IsNullOrWhiteSpace(owner.DataType)) &&
        MayRedirectStyle(owner, ownerType, context, resources, requireKnownStyle: true, source);

    private static bool MayRedirectStyle(XamlObjectNode owner, INamedTypeSymbol ownerType, BindingContext context,
        WpfNativeResourceLookup? resources, bool requireKnownStyle, string? source)
    {
        // WPF applies the container style before assigning the collection item and its template.
        // A style can provide the content or header that the template actually displays.
        var ownerContext = context.WithXmlNamespaces(owner.XmlNamespaces);
        var member = source is null ? "ItemContainerStyle" : "Style";
        var styleProperty = owner.PropertyElements.FirstOrDefault(property =>
            IsStockPropertyElement(property, owner, ownerType, ownerContext, member));
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var stockStyle) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "Setter", context.Compilation, out var stockSetter))
            return MayUseStyleSelector();

        if (source is null && ReadInlineStyle(styleProperty, ownerContext) is { } style)
            return MayRedirectThroughStyle(style, ownerContext);
        var attribute = styleProperty is null ? owner.PropertyAssignments.FirstOrDefault(assignment =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace,
                owner.XmlNamespace, ownerType, ownerContext, "System.Windows.Controls", "ItemsControl", member,
                respectExplicitOwner: true)) : null;
        if (source is null && MayUseStyleSelector()) return true;
        if (source is not null || styleProperty is null && attribute is null)
        {
            // Without a local ItemContainerStyle the list's own Style can supply it.
            if (!requireKnownStyle) return false;
            styleProperty = owner.PropertyElements.FirstOrDefault(p =>
                IsStockPropertyElement(p, owner, ownerType, ownerContext, "Style"));
            attribute = owner.PropertyAssignments.FirstOrDefault(a => a.PropertyName == "Style" && !IsNullSelector(a.Value));
            if (styleProperty is null && attribute is null) return false;
            if (!ownerType.IsGenericType || !WpfNativeGenericTypes.HasDirective(owner)) return true;
            resources ??= new WpfNativeResourceLookup(context);
            var controlStyle = ReadInlineStyle(styleProperty, ownerContext) ?? ReadKeyedStyle();
            return controlStyle is null || MayRedirectThroughStyle(controlStyle, ownerContext, onControl: true);
        }
        if (attribute is not null && IsNullSelector(attribute.Value)) return false;
        // Inline inference stays document-local. A mismatch diagnostic needs proof
        // that even a style supplied by another dictionary preserves the item.
        return ReadKeyedStyle() is { } keyedStyle ? MayRedirectThroughStyle(keyedStyle, ownerContext) : requireKnownStyle;

        XamlObjectNode? ReadKeyedStyle()
        {
            if (resources is null) return null;
            string? key;
            XamlPropertyAssignment position;
            if (styleProperty is null)
            {
                if (attribute is not { Condition: null } || !WpfMarkupExtensionSemantics.IsMarkupAttribute(attribute.Value) ||
                    !Parser.TryParseMarkupExtension(attribute.Value, out var markup) ||
                    WpfMarkupExtensionSemantics.Classify(markup.Name, ownerContext) != XamlMarkupExtensionKind.StaticResource ||
                    markup.Arguments.Length != 1 || markup.Arguments[0] is { IsNamed: true, Name: not "ResourceKey" }) return null;
                var token = markup.Arguments[0];
                key = WpfNativeResourceLookup.ReadLiteralKey(XamlQuotedValueSemantics.TrimAndUnquote(token.RawValue ?? token.Value));
                position = attribute;
            }
            else
            {
                if (styleProperty is not { Condition: null, ObjectValues.Length: 1 }) return null;
                var value = styleProperty.ObjectValues[0];
                if (value is not { Condition: null, Name: null, Key: null, FactoryMethod: null,
                        ConstructorArguments.IsEmpty: true, ChildObjects.IsEmpty: true, PropertyElements.IsEmpty: true } ||
                    !string.IsNullOrWhiteSpace(value.TextContent) ||
                    value.PropertyAssignments.Length != 1 ||
                    value.PropertyAssignments[0] is not { PropertyName: "ResourceKey", XmlNamespace.Length: 0,
                        Condition: null, IsAttached: false } resourceKey ||
                    !WpfKnownTypeResolver.TryResolve("System.Windows", "StaticResourceExtension", context.Compilation, out var staticResource) ||
                    staticResource is null || !SymbolEqualityComparer.Default.Equals(staticResource,
                        WpfMarkupExtensionSemantics.ResolveObjectExtension(value, ownerContext.WithXmlNamespaces(value.XmlNamespaces)))) return null;
                key = WpfNativeResourceLookup.ReadLiteralKey(resourceKey.Value);
                position = resourceKey;
            }

            if (key is null) return null;
            return ReadStockStyle(requireKnownStyle ? resources.FindStableStaticResource(owner, key, position)
                : resources.FindAuthoredStaticResource(owner, key, position), ownerContext);
        }

        bool MayUseStyleSelector()
        {
            const string selector = "ItemContainerStyleSelector";
            return owner.PropertyAssignments.Any(assignment => WpfNativeMarkupRewriter.IsCanonicalProperty(
                    assignment.PropertyName, assignment.XmlNamespace, owner.XmlNamespace, ownerType, ownerContext,
                    "System.Windows.Controls", "ItemsControl", selector, respectExplicitOwner: true) &&
                    (assignment.Condition is not null || !IsNullSelector(assignment.Value))) ||
                owner.PropertyElements.Any(property => IsStockPropertyElement(property, owner, ownerType, ownerContext, selector) &&
                    !(property is { Condition: null, ObjectValues.Length: 1 } &&
                        WpfNativeMarkupRewriter.IsBareLanguageObject(property.ObjectValues[0], "Null")));
        }

        bool IsNullSelector(string value) =>
            Parser.TryParseMarkupExtension(value, out var marker) && marker.Arguments.IsDefaultOrEmpty &&
            WpfMarkupExtensionSemantics.Classify(marker.Name, ownerContext) == XamlMarkupExtensionKind.Null;

        XamlObjectNode? ReadInlineStyle(XamlPropertyElement? property, BindingContext parentContext) =>
            property is { Condition: null, ObjectValues.Length: 1 } ? ReadStockStyle(property.ObjectValues[0], parentContext) : null;

        XamlObjectNode? ReadStockStyle(XamlObjectNode? value, BindingContext parentContext) =>
            value is { Condition: null, FactoryMethod: null, ConstructorArguments.IsDefaultOrEmpty: true } &&
            SymbolEqualityComparer.Default.Equals(ResolveType(value, parentContext.WithXmlNamespaces(value.XmlNamespaces)), stockStyle)
                ? value : null;

        bool MayRedirectThroughStyle(XamlObjectNode current, BindingContext parentContext, bool onControl = false)
        {
            var styleContext = parentContext.WithXmlNamespaces(current.XmlNamespaces);
            if (WpfNativeStyleScope.Create(current, stockStyle, styleContext, normalizedObjectTarget: null) is not { } styleScope)
                return requireKnownStyle;
            if (requireKnownStyle && current.PropertyAssignments.Any(a => a.PropertyName == "BasedOn")) return true;
            return current.ChildObjects.Any(MayRedirectThroughSetter) ||
                current.PropertyElements.Any(MayRedirectThroughStyleProperty);

            bool MayRedirectThroughStyleProperty(XamlPropertyElement property)
            {
                var propertyContext = styleContext.WithXmlNamespaces(property.XmlNamespaces);
                bool IsStyleProperty(string member) => WpfNativeStyleScope.IsStyleProperty(
                    property.PropertyName, property.XmlNamespace, current, stockStyle, propertyContext, member);
                if (IsStyleProperty("Setters")) return property.ObjectValues.Any(MayRedirectThroughSetter);
                if (IsStyleProperty("Triggers")) return property.ObjectValues.Any(MayRedirectThroughTrigger);
                return IsStyleProperty("BasedOn") && (ReadInlineStyle(property, propertyContext) is { } basedOn
                    ? MayRedirectThroughStyle(basedOn, propertyContext, onControl) : requireKnownStyle);
            }

            bool MayRedirectThroughSetter(XamlObjectNode setter)
            {
                var setterContext = styleContext.WithXmlNamespaces(setter.XmlNamespaces);
                if (!SymbolEqualityComparer.Default.Equals(ResolveType(setter, setterContext), stockSetter)) return false;
                if (source is null)
                    return styleScope.MaySetItemTemplateContent(setter, stockSetter, setterContext, onControl);
                return string.IsNullOrWhiteSpace(owner.DataType) &&
                        styleScope.MaySetProperty(setter, stockSetter, setterContext, "DataContext") ||
                    source != "ItemsSource" && styleScope.MaySetProperty(setter, stockSetter, setterContext, "ItemsSource");
            }

            bool MayRedirectThroughTrigger(XamlObjectNode trigger)
            {
                var triggerContext = styleContext.WithXmlNamespaces(trigger.XmlNamespaces);
                var triggerType = ResolveType(trigger, triggerContext);
                if (triggerType is null || !SymbolEqualityComparer.Default.Equals(triggerType.ContainingAssembly, stockStyle?.ContainingAssembly) ||
                    triggerType.Name is not ("Trigger" or "DataTrigger" or "MultiTrigger" or "MultiDataTrigger")) return false;
                return trigger.ChildObjects.Any(MayRedirectThroughSetter) ||
                    trigger.PropertyElements.Any(property =>
                        WpfNativeStyleScope.IsTriggerProperty(property.PropertyName, property.XmlNamespace, trigger, triggerType,
                            triggerContext.WithXmlNamespaces(property.XmlNamespaces), triggerType.Name, "Setters") &&
                        property.ObjectValues.Any(MayRedirectThroughSetter));
            }
        }

        static INamedTypeSymbol? ResolveType(XamlObjectNode node, BindingContext activeContext) =>
            TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, activeContext);
    }

    private static bool IsStockPropertyElement(XamlPropertyElement property, XamlObjectNode owner,
        INamedTypeSymbol? ownerType, BindingContext context, string member)
    {
        if (property.XmlNamespace.Length == 0) return false;
        // A generic child names its property elements with the authored, unspecialized owner.
        // Verify the member against the closed type rather than looking up a second control.
        var genericOwner = ownerType is { IsGenericType: true } && property.XmlNamespace == owner.XmlNamespace &&
            property.PropertyName == owner.XmlTypeName + "." + member && WpfNativeGenericTypes.HasDirective(owner);
        return WpfNativeMarkupRewriter.IsCanonicalProperty(genericOwner ? member : property.PropertyName,
            genericOwner ? "" : property.XmlNamespace, owner.XmlNamespace, ownerType,
            context.WithXmlNamespaces(property.XmlNamespaces), "System.Windows.Controls", "ItemsControl", member,
            respectExplicitOwner: true);
    }

    internal static string? ReadAttributePath(XamlPropertyAssignment assignment, BindingContext context, out bool usesStockLookup)
    {
        usesStockLookup = true;
        if (assignment.Condition is not null ||
            !Parser.TryParseMarkupExtension(assignment.Value, out var markup)) return null;
        usesStockLookup = WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Binding;
        if (usesStockLookup ? !WpfMarkupExtensionSemantics.IsMarkupAttribute(assignment.Value) :
            !WpfCompiledBinding.IsDirectMarker(assignment.Value, context)) return null;

        string? path = null;
        var sawMode = false;
        HashSet<string>? transferOptions = null;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed || argument.Name == "Path")
            {
                if (path is not null) return null;
                path = argument.Value;
            }
            else if (argument.Name == "Mode")
            {
                if (sawMode || !IsReadMode(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value))) return null;
                sawMode = true;
            }
            else if (argument.Name is not { } option || !WpfCompiledBinding.IsTransferNotificationOption(option) ||
                !bool.TryParse(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value), out _) ||
                !(transferOptions ??= new HashSet<string>(StringComparer.Ordinal)).Add(option))
                return null;
        }
        if (path is null) return usesStockLookup ? string.Empty : null;
        return XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
    }

    private static string? ReadBindingPath(XamlPropertyElement property, BindingContext context)
    {
        if (property.Condition is not null || property.ObjectValues.Length != 1 || !property.Attributes.IsDefaultOrEmpty ||
            !string.IsNullOrWhiteSpace(property.TextContent)) return null;
        var binding = property.ObjectValues[0];
        if (binding.Condition is not null || binding.Name is not null || binding.Key is not null ||
            binding.FactoryMethod is not null || !binding.TypeArguments.IsDefaultOrEmpty ||
            !binding.ChildObjects.IsDefaultOrEmpty || !binding.ConstructorArguments.IsDefaultOrEmpty ||
            !binding.PropertyElements.IsDefaultOrEmpty || !string.IsNullOrWhiteSpace(binding.TextContent) ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Data", "Binding", context.Compilation, out var stockBinding) ||
            stockBinding is null || !SymbolEqualityComparer.Default.Equals(stockBinding, TypeResolver.ResolveTypeSymbol(
                binding.XmlNamespace, binding.XmlTypeName, binding.TypeArguments, context.WithXmlNamespaces(binding.XmlNamespaces))))
            return null;

        string? path = null;
        var sawMode = false;
        foreach (var assignment in binding.PropertyAssignments)
        {
            if (assignment.Condition is not null || assignment.XmlNamespace.Length != 0 || assignment.IsAttached)
                return null;
            if (assignment.PropertyName == "Path")
            {
                if (path is not null || assignment.Value.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
                path = assignment.Value;
            }
            else if (assignment.PropertyName == "Mode")
            {
                if (sawMode || !IsReadMode(assignment.Value)) return null;
                sawMode = true;
            }
            else if (!WpfCompiledBinding.IsTransferNotificationOption(assignment.PropertyName) ||
                !bool.TryParse(assignment.Value, out _))
                return null;
        }
        return path?.Trim() ?? string.Empty;
    }

    private static bool IsReadMode(string value) =>
        value.Trim() is "Default" or "OneWay" or "OneTime";

    internal static INamedTypeSymbol? GetItemType(ITypeSymbol collection, Compilation compilation, bool wholeSource = false)
    {
        ITypeSymbol? item;
        if (collection is IArrayTypeSymbol { IsSZArray: true } array)
            item = array.ElementType;
        else if (WpfNativePaging.GetRowType(collection) is { } paged)
            item = paged;
        else
        {
            if (collection is not INamedTypeSymbol named || named.SpecialType == SpecialType.System_String) return null;
            var frameworkList = FrameworkListBase(named);
            // For a whole DataContext, prove both the concrete type and framework-owned storage.
            // ObservableCollection and List construct their own typed backing lists.
            if (wholeSource && (!named.IsSealed || frameworkList?.Name is not ("ObservableCollection" or "List")))
                return null;
            if (frameworkList is not null && !SymbolEqualityComparer.Default.Equals(frameworkList, named) &&
                !KeepsFrameworkDisplayMembers(named, frameworkList)) return null;
            // WPF uses the supplied view before choosing an ItemsSource enumerator or list.
            if (named.AllInterfaces.Any(contract => contract.ContainingAssembly.Name == "WindowsBase" &&
                contract.ToDisplayString() is "System.ComponentModel.ICollectionView" or "System.ComponentModel.ICollectionViewFactory"))
                return null;

            var listSource = named.AllInterfaces.FirstOrDefault(contract =>
                contract.Name == "IListSource" && contract.ContainingAssembly.Name is "System.ComponentModel.TypeConverter" or "System" &&
                contract.ToDisplayString() == "System.ComponentModel.IListSource");
            if (listSource is not null) return GetListSourceItemType(named, listSource);

            var enumerable = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
            item = null;
            foreach (var candidate in named.AllInterfaces.Prepend(named))
            {
                if (!SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, enumerable)) continue;
                var element = candidate.TypeArguments[0];
                if (item is not null && !SymbolEqualityComparer.Default.Equals(item, element)) return null;
                item = element;
            }
        }
        return item is INamedTypeSymbol model && model.SpecialType != SpecialType.System_Object &&
            IsClosed(model) && compilation.IsSymbolAccessibleWithin(model, compilation.Assembly) ? model : null;
    }

    private static INamedTypeSymbol? FrameworkListBase(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Arity != 1 || current.ContainingAssembly.Name is not
                ("System.ObjectModel" or "System.Collections" or "System.Runtime" or "System.Private.CoreLib" or
                 "System" or "mscorlib" or "netstandard")) continue;
            if (current.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.List<T>" or
                "System.Collections.ObjectModel.ObservableCollection<T>" or "System.Collections.ObjectModel.Collection<T>" or
                "System.Collections.ObjectModel.ReadOnlyCollection<T>") return current;
        }
        return null;
    }

    private static bool KeepsFrameworkDisplayMembers(INamedTypeSymbol type, INamedTypeSymbol frameworkList)
    {
        // WPF can obtain a row by its non-generic IList indexer or IEnumerable enumerator.
        // A subclass can reimplement either while still advertising the inherited IEnumerable<T>.
        var enumerator = frameworkList.AllInterfaces.FirstOrDefault(i => i.SpecialType == SpecialType.System_Collections_IEnumerable)?
            .GetMembers("GetEnumerator").FirstOrDefault();
        var indexer = frameworkList.AllInterfaces.FirstOrDefault(i => i.ToDisplayString() == "System.Collections.IList")?
            .GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p => p.IsIndexer);
        // Synchronized views can build a shadow copy through ICollection.CopyTo.
        var copy = frameworkList.AllInterfaces.FirstOrDefault(i => i.ToDisplayString() == "System.Collections.ICollection")?
            .GetMembers("CopyTo").FirstOrDefault();
        return Inherits(enumerator) && Inherits(indexer) && Inherits(copy);

        bool Inherits(ISymbol? member) => member is not null &&
            frameworkList.FindImplementationForInterfaceMember(member) is { } inherited &&
            SymbolEqualityComparer.Default.Equals(inherited, type.FindImplementationForInterfaceMember(member));
    }
    private static INamedTypeSymbol? GetListSourceItemType(INamedTypeSymbol collection, INamedTypeSymbol listSource)
    {
        // WPF builds its view over IListSource.GetList(), not the generic enumerator.
        // DataTable returns its DataView unless the collection supplies another view or list.
        if (!collection.IsSealed) return null;

        var getList = listSource.GetMembers("GetList").OfType<IMethodSymbol>().SingleOrDefault();
        if (getList is null || collection.FindImplementationForInterfaceMember(getList)?.ContainingType is not { } owner ||
            owner.ContainingAssembly.Name is not ("System.Data" or "System.Data.Common") ||
            owner.ToDisplayString() != "System.Data.DataTable") return null;
        return owner.ContainingAssembly.GetTypeByMetadataName("System.Data.DataRowView");
    }

    private static bool IsClosed(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol named => named.TypeKind != TypeKind.Error && !named.IsUnboundGenericType &&
            named.TypeArguments.All(IsClosed) && (named.ContainingType is null || IsClosed(named.ContainingType)),
        IArrayTypeSymbol array => IsClosed(array.ElementType),
        _ => false
    };
}
