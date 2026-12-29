using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

public sealed record WpfNativeReferencedResourceDictionary(string AssemblyName, XamlDocumentModel Document);

internal sealed partial class WpfNativeResourceLookup
{
    private const string ApplicationPackPrefix = "pack://application:,,,/";
    private readonly MarkupExpressionParser parser = new();
    private readonly BindingContext context;
    private readonly IReadOnlyList<XamlDocumentModel> documents;
    private readonly IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources;
    private readonly ImmutableHashSet<string> resourceConstants;
    private readonly Dictionary<XamlObjectNode, (XamlObjectNode Parent, XamlPropertyElement? Property)> parents = new();
    private string? presentationPrefix;
    private bool? applicationResourcesCanChange;
    private bool? hasAuthoredImplicitStyles;
    private WpfNativeResourceLookup? authoredDocumentOnly;
    internal Action<DiagnosticInfo, XamlPropertyAssignment, string>? RecordLiteralKey { get; init; }
    internal WpfNativeCompactStyles? CompactStyles { get; init; }
    internal Func<XamlPropertyAssignment, bool>? RequiresNonNullValue { get; init; }

    internal WpfNativeResourceLookup(BindingContext context)
        : this(context, Array.Empty<XamlDocumentModel>(), Array.Empty<WpfNativeReferencedResourceDictionary>())
    {
    }

    internal WpfNativeResourceLookup(BindingContext context, IReadOnlyList<XamlDocumentModel> documents,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources, ImmutableHashSet<string>? resourceConstants = null)
    {
        this.resourceConstants = resourceConstants ?? ImmutableHashSet<string>.Empty;
        this.context = context;
        this.documents = documents;
        this.referencedResources = referencedResources;
    }

    internal XamlObjectNode? FindAuthoredImplicitStyle(XamlObjectNode owner, INamedTypeSymbol type)
    {
        // Migration visits every element. Skip the scope walk on pages without type-keyed styles.
        if (parents.Count == 0) IndexParents(context.Document.RootObject);
        hasAuthoredImplicitStyles ??= parents.Keys.Any(n => n.XmlTypeName == "Style" &&
            (n.Key is null || n.Key.TrimStart().StartsWith("{", StringComparison.Ordinal)));
        if (!hasAuthoredImplicitStyles.Value || !IsFrameworkElementType(type)) return null;
        var position = new XamlPropertyAssignment("Style", "", "", false, owner.Line, owner.Column);
        var result = FindResource(owner, new LookupKey(null, type), context.Document, position,
            TargetKind.Style, requestingSetterStyle: null);
        return result.State == LookupState.Found ? result.Entry : null;
    }

    internal XamlObjectNode? FindAuthoredStaticResource(XamlObjectNode requester, string key, XamlPropertyAssignment position)
    {
        // Ordinary binding diagnostics and migration can see the current document
        // even when the project or referenced dictionary catalog is unavailable.
        var lookup = documents.Count == 0 && referencedResources.Count == 0
            ? this : authoredDocumentOnly ??= new WpfNativeResourceLookup(context);
        var result = lookup.FindResource(requester, key, context.Document, position, TargetKind.Property, requestingSetterStyle: null);
        return result.State == LookupState.Found ? result.Entry : null;
    }

    internal bool TryRewrite(XElement root, XamlObjectNode node, INamedTypeSymbol? nodeType, XamlPropertyAssignment assignment,
        BindingContext valueContext, WpfNativeStyleScope? setterScope, out string? replacement)
    {
        replacement = null;
        string? verifiedToken = null;
        if (WpfNativeThemeParity.IsDeclaration(assignment))
        {
            if (!ReferenceEquals(node, context.Document.RootObject))
                AddDiagnostic("TX0218", "tx:ThemeGroup belongs on the root ResourceDictionary.", true);
            else if (GetDictionaryKind(nodeType) == DictionaryKind.None)
                AddDiagnostic("TX0218", "tx:ThemeGroup requires a ResourceDictionary root.", true);
            else if (assignment.Condition is not null)
                AddDiagnostic("TX0218", "Conditional tx:ThemeGroup declarations are not supported.", true);
            else if (string.IsNullOrWhiteSpace(assignment.Value))
                AddDiagnostic("TX0218", "tx:ThemeGroup requires a non-empty theme group name.", true);
            else
            {
                root.Attributes().Where(attribute => WpfNativeThemeParity.IsDeclaration(attribute.Name)).Remove();
                if (TemplateQuery is null && valueContext.NativePathQuery is null && documents.Count > 0)
                {
                    foreach (var diagnostic in WpfNativeThemeParity.AnalyzeForDocument(
                        context.Document, documents, referencedResources, context.Compilation, resourceConstants))
                        valueContext.Diagnostics.Add(diagnostic);
                }
            }
            return true;
        }
        var raw = assignment.Value.Trim();
        var mentionsResource = raw.IndexOf(":Resource", StringComparison.Ordinal) >= 0;
        var typed = mentionsResource && IsResourceHead(raw, valueContext);
        if (!typed)
        {
            if (mentionsResource && ContainsNestedResource(raw, valueContext))
            {
                Report("Use Typed XAML Resource directly on an attribute. Use StaticResource inside another markup extension.");
                return true;
            }
            if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(assignment.Value) ||
                raw.IndexOf("StaticResource", StringComparison.Ordinal) < 0 ||
                valueContext.NativePathQuery is not null || assignment.Condition is not null || node.Condition is not null)
                return false;
        }
        if (!parser.TryParseMarkupExtension(raw, out var markup) || markup.Arguments.Length != 1 ||
            markup.Arguments[0].IsNamed && markup.Arguments[0].Name != (typed ? "Key" : "ResourceKey"))
        {
            if (!typed) return false;
            Report("Resource requires one literal string key, positionally or as Key=.");
            return true;
        }
        if (!typed && WpfMarkupExtensionSemantics.Classify(markup.Name, valueContext) != XamlMarkupExtensionKind.StaticResource)
            return false;
        var argument = markup.Arguments[0];
        var token = (argument.RawValue ?? argument.Value).Trim();
        var rawKey = XamlQuotedValueSemantics.TrimAndUnquote(token);
        if (rawKey.Length == 0 || rawKey[0] == '{')
        {
            if (!typed) return false;
            Report("Resource requires a literal string key. Use StaticResource for a key supplied by another extension.");
            return true;
        }
        var key = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value.Trim());

        verifiedToken = token;
        var requestingDocument = context.Document;
        var isSetterValue = WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
            node, nodeType, valueContext, "Value");
        XamlObjectNode? owningStyle = null;
        TemplateSetterTarget? templateSetter = null;
        var setterValueType = isSetterValue
            ? GetSetterValueType(node, nodeType, assignment, valueContext, setterScope, out owningStyle, out templateSetter)
            : null;
        if (!isSetterValue && CompactStyles?.SetterReceiver(node, assignment, valueContext) is { } receiver &&
            WpfNativeStyleScope.FindDependencyProperty(receiver, assignment.PropertyName, valueContext) is { } identifier)
        {
            isSetterValue = true;
            setterValueType = TypeMemberFinder.FindProperty(identifier.ContainingType, assignment.PropertyName)?.Type;
            if (WpfNativeStyleScope.Create(node, nodeType, valueContext, null) is { } scope)
            {
                owningStyle = node;
                if (identifier.Name == "TemplateProperty" && IsWpfType(identifier.ContainingType, "Control", "System.Windows.Controls"))
                    templateSetter = new TemplateSetterTarget(receiver, scope, node.ChildObjects);
            }
        }
        var kind = isSetterValue ? TargetKind.Property : GetTargetKind(node, nodeType, assignment, valueContext);
        if (TemplateQuery is { CompleteResources: true } query && nodeType is not null &&
            node.Condition is null && node.FactoryMethod is null && assignment.Condition is null &&
            query.TrySelect(assignment, token, out var span) &&
            (isSetterValue ? setterValueType : ResolveTargetType(node, nodeType, assignment, valueContext))
                is { TypeKind: not TypeKind.Error } target)
            CompleteKeys(query, span, key, node, nodeType, assignment, valueContext, target, kind, owningStyle, templateSetter);
        var result = FindResource(node, key, requestingDocument, assignment, kind, owningStyle);
        // Stock StaticResource is also used for host-provided keys. Only diagnose
        // an incompatible concrete value. Never rewrite it or warn about gaps.
        if (!typed && result.State != LookupState.Found) return false;
        if (result.State == LookupState.Missing)
        {
            if (!ApplicationResourcesCanChange(result))
            {
                Report("Resource key '" + key + "' was not found in the XAML dictionaries in scope.");
                return true;
            }
            Warn("Resource key '" + key + "' was not found in the XAML dictionaries in scope. " +
                "Application initialization can supply the key. WPF resolves it at load time.");
        }
        else if (result.State == LookupState.CacheDependentNull)
            Warn("Resource '" + key + "' may resolve to a merged value after WPF caches its primary null. The result depends on lookup order.");
        else if (result.State == LookupState.Unknown)
            Warn("Resource key '" + key + "' could not be verified because a higher-priority dictionary or the application's resources are unavailable at build time. WPF resolves it at load time.");
        else
        {
            var targetType = isSetterValue ? setterValueType : ResolveTargetType(node, nodeType, assignment, valueContext);
            if (targetType is null || targetType.TypeKind == TypeKind.Error ||
                !TryGetResourceType(result.Entry!, result.AssemblyName, out var sourceType))
            {
                if (!typed) return false;
                Warn("The value type of Resource '" + key + "' or its target property could not be verified. WPF assigns it at load time.");
            }
            else
            {
                string? mismatch = null;
                if (sourceType is null && RequiresNonNullValue?.Invoke(assignment) == true)
                    mismatch = "Resource '" + key + "' is null. A tx:Match branch requires a DataTemplate.";
                else if (!IsAssignable(sourceType, targetType))
                    mismatch = "Resource '" + key + "' has value type '" + (sourceType?.ToDisplayString() ?? "null") +
                        "', which cannot be assigned to '" + targetType.ToDisplayString() + "'.";
                else if (kind != TargetKind.Property || templateSetter is not null)
                    mismatch = FindTargetMismatch(node, nodeType, valueContext, kind, result, sourceType as INamedTypeSymbol,
                        key, templateSetter, out _);

                if (mismatch is not null)
                {
                    if (!ApplicationResourcesCanChange(result))
                    {
                        if (!typed)
                        {
                            AddDiagnostic("TX0239", mismatch, true);
                            return false;
                        }
                        Report(mismatch);
                        return true;
                    }
                    if (typed) Warn(mismatch + " Application initialization can replace the resource. WPF resolves it at load time.");
                }
            }
        }

        if (!typed) return false;
        replacement = "{" + StaticResourceName(root, valueContext) + " ResourceKey=" + token + "}";
        return true;

        void Report(string message) => AddDiagnostic("TX0227", message, true);
        void Warn(string message) => AddDiagnostic("TX0228", message, false);
        void AddDiagnostic(string id, string message, bool error)
        {
            var diagnostic = new DiagnosticInfo(id, message, valueContext.Document.FilePath, assignment.Line, assignment.Column, error);
            valueContext.Diagnostics.Add(diagnostic);
            if (verifiedToken is not null) RecordLiteralKey?.Invoke(diagnostic, assignment, verifiedToken);
        }
    }

    private void CompleteKeys(WpfNativeTemplateQuery query, Microsoft.CodeAnalysis.Text.TextSpan span, string key,
        XamlObjectNode node, INamedTypeSymbol nodeType, XamlPropertyAssignment assignment, BindingContext scope,
        ITypeSymbol target, TargetKind kind, XamlObjectNode? owningStyle, TemplateSetterTarget? templateSetter)
    {
        // Only ValidateTemplateConsumer can prove which model reaches a DataTemplate.
        if (target is INamedTypeSymbol named && IsWpfType(named, "DataTemplate")) return;
        query.RecordResources(context.Document, documents, referencedResources, span, key, candidate =>
        {
            var found = FindResource(node, candidate, context.Document, assignment, kind, owningStyle);
            if (found.State != LookupState.Found || ApplicationResourcesCanChange(found) ||
                !TryGetResourceType(found.Entry!, found.AssemblyName, out var source) ||
                source is null || !IsAssignable(source, target)) return false;
            if (kind == TargetKind.Property && templateSetter is null) return true;
            FindTargetMismatch(node, nodeType, scope, kind, found, source as INamedTypeSymbol,
                candidate, templateSetter, out var compatible);
            return compatible;
        });
    }

    private bool ContainsNestedResource(string raw, BindingContext valueContext)
    {
        if (!parser.TryParseMarkupExtension(raw, out var markup)) return false;
        foreach (var argument in markup.Arguments)
        {
            var value = (argument.RawValue ?? argument.Value).Trim();
            if (XamlQuotedValueSemantics.IsWrapped(value)) continue;
            if (IsResourceHead(value, valueContext) || ContainsNestedResource(value, valueContext)) return true;
        }
        return false;
    }

    private static bool IsResourceHead(string raw, BindingContext valueContext) =>
        raw.Length > 1 && raw[0] == '{' && !raw.StartsWith("{}", StringComparison.Ordinal) &&
        XamlMarkupArgumentSemantics.TryParseHead(raw.Substring(1, raw[raw.Length - 1] == '}' ? raw.Length - 2 : raw.Length - 1),
            out var name, out _) &&
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
        local == "Resource" && valueContext.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    private string StaticResourceName(XElement root, BindingContext valueContext)
    {
        if (valueContext.XmlNamespaces.TryGetValue(string.Empty, out var defaultNamespace) &&
            defaultNamespace == WpfXmlNamespaces.Presentation)
            return "StaticResource";
        if (presentationPrefix is null)
        {
            presentationPrefix = WpfNativeBindingCompiler.FindUnusedPrefix(root, context.XmlNamespaces.Keys);
            root.SetAttributeValue(XNamespace.Xmlns + presentationPrefix, WpfXmlNamespaces.Presentation);
        }
        return presentationPrefix + ":StaticResource";
    }

    private static ITypeSymbol? ResolveTargetType(XamlObjectNode node, INamedTypeSymbol? nodeType,
        XamlPropertyAssignment assignment, BindingContext valueContext) =>
        WpfNativeBindingCompiler.TryResolveTarget(node, nodeType, assignment.PropertyName,
            assignment.XmlNamespace, valueContext, out _, out _, out var targetType, out _, out _) ? targetType : null;

    private ITypeSymbol? GetSetterValueType(XamlObjectNode node, INamedTypeSymbol? nodeType, XamlPropertyAssignment assignment,
        BindingContext valueContext, WpfNativeStyleScope? setterScope, out XamlObjectNode? owningStyle,
        out TemplateSetterTarget? templateSetter)
    {
        owningStyle = null;
        templateSetter = null;
        if (parents.Count == 0) IndexParents(context.Document.RootObject);
        var hasParent = parents.TryGetValue(node, out var parent);
        var styleType = hasParent ? ResolveType(parent.Parent) : null;
        var styleContext = hasParent ? context.WithXmlNamespaces(parent.Parent.XmlNamespaces) : context;
        var belongsToSetters = hasParent && (parent.Property is null || WpfNativeStyleScope.IsStyleProperty(
            parent.Property.PropertyName, parent.Property.XmlNamespace, parent.Parent, styleType,
            styleContext.WithXmlNamespaces(parent.Property.XmlNamespaces), "Setters"));
        if (setterScope is null && belongsToSetters)
            setterScope = WpfNativeStyleScope.Create(parent.Parent, styleType, styleContext, normalizedObjectTarget: null);
        setterScope ??= FindStockStyleTriggerSetterScope(node, nodeType, out owningStyle);
        if (setterScope is null) return null;
        var quiet = new BindingContext(valueContext.Document, valueContext.Compilation, valueContext.XmlnsMap,
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), valueContext.StrictMode,
            valueContext.CSharpExpressionsEnabled, valueContext.ImplicitCSharpExpressionsEnabled,
            xmlNamespaces: valueContext.XmlNamespaces);
        if (!setterScope.TryResolveValueType(node, nodeType, assignment, quiet, out var valueType, out _, out var identifier))
            return null;

        if (belongsToSetters && IsWpfType(styleType, "Style") && IsWpfType(nodeType, "Setter") &&
            WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, nodeType, valueContext, "System.Windows", "Setter", "Value", respectExplicitOwner: true) &&
            (parent.Property is not { } property || WpfNativeMarkupRewriter.IsCanonicalProperty(
                property.PropertyName, property.XmlNamespace, parent.Parent.XmlNamespace, styleType,
                styleContext.WithXmlNamespaces(property.XmlNamespaces), "System.Windows", "Style", "Setters", respectExplicitOwner: true)) &&
            node is { Condition: null, FactoryMethod: null } && node.ConstructorArguments.IsDefaultOrEmpty &&
            parent.Parent is { Condition: null, FactoryMethod: null } && parent.Parent.ConstructorArguments.IsDefaultOrEmpty &&
            (!context.Document.IsClassBacked || !ReferenceEquals(parent.Parent, context.Document.RootObject)))
        {
            var setters = parent.Property?.ObjectValues ?? parent.Parent.ChildObjects;
            if (!setters.Any(setter => ReferenceEquals(setter, node))) return valueType;
            owningStyle = parent.Parent;
            if (identifier is { Name: "TemplateProperty" } && IsWpfType(identifier.ContainingType, "Control", "System.Windows.Controls") &&
                setterScope.TargetType is { TypeKind: TypeKind.Class } target &&
                TypeMemberFinder.IsSameOrDerivedFrom(target, identifier.ContainingType))
                templateSetter = new TemplateSetterTarget(target, setterScope, setters);
        }

        return valueType;
    }

    private WpfNativeStyleScope? FindStockStyleTriggerSetterScope(XamlObjectNode setter, INamedTypeSymbol? setterType,
        out XamlObjectNode? owningStyle)
    {
        owningStyle = null;
        if (!IsWpfType(setterType, "Setter") || setter is not { Condition: null, FactoryMethod: null } ||
            !setter.ConstructorArguments.IsDefaultOrEmpty ||
            !parents.TryGetValue(setter, out var setterParent) ||
            !parents.TryGetValue(setterParent.Parent, out var triggerParent) ||
            triggerParent.Property is not { Condition: null } triggers)
            return null;

        var trigger = setterParent.Parent;
        var style = triggerParent.Parent;
        var triggerType = ResolveType(trigger);
        var styleType = ResolveType(style);
        if (triggerType?.Name is not ("Trigger" or "DataTrigger" or "MultiTrigger" or "MultiDataTrigger") ||
            !IsWpfType(triggerType, triggerType.Name) || !IsWpfType(styleType, "Style") ||
            trigger is not { Condition: null, FactoryMethod: null } || !trigger.ConstructorArguments.IsDefaultOrEmpty ||
            style is not { Condition: null, FactoryMethod: null } || !style.ConstructorArguments.IsDefaultOrEmpty ||
            context.Document.IsClassBacked && ReferenceEquals(style, context.Document.RootObject))
            return null;

        if (!WpfNativeMarkupRewriter.IsCanonicalProperty(triggers.PropertyName, triggers.XmlNamespace, style.XmlNamespace,
                styleType, context.WithXmlNamespaces(triggers.XmlNamespaces), "System.Windows", "Style", "Triggers", respectExplicitOwner: true))
            return null;

        if (setterParent.Property is { } setters &&
            (setters.Condition is not null || !WpfNativeMarkupRewriter.IsCanonicalProperty(
                setters.PropertyName, setters.XmlNamespace, trigger.XmlNamespace, triggerType, context.WithXmlNamespaces(setters.XmlNamespaces),
                "System.Windows", triggerType.Name, "Setters", respectExplicitOwner: true)))
            return null;

        owningStyle = style;
        return WpfNativeStyleScope.Create(style, styleType, context.WithXmlNamespaces(style.XmlNamespaces), normalizedObjectTarget: null);
    }

    private bool HasLaterTemplateSetter(XamlObjectNode node, TemplateSetterTarget target)
    {
        // A compact Template attribute precedes all explicit child setters.
        var afterCurrent = node.XmlTypeName == "Style";
        foreach (var setter in target.Setters)
        {
            if (!afterCurrent)
            {
                afterCurrent = ReferenceEquals(setter, node);
                continue;
            }
            if (setter.XmlNamespace == WpfXmlNamespaces.TypedXaml && setter.XmlTypeName == "When") continue;
            var type = ResolveType(setter);
            if (IsWpfType(type, "EventSetter")) continue;
            if (!IsWpfType(type, "Setter") || setter.Condition is not null || setter.FactoryMethod is not null ||
                !setter.ConstructorArguments.IsDefaultOrEmpty ||
                target.Scope.MaySetProperty(setter, type, context.WithXmlNamespaces(setter.XmlNamespaces), "Template"))
                return true;
        }
        return false;
    }

    internal bool TryGetResourceType(XamlObjectNode entry, string? assemblyName, out ITypeSymbol? symbol)
    {
        symbol = null;
        if (IsNullResource(entry)) return true;
        if (entry.FactoryMethod is not null) return false;
        symbol = ResolveType(entry, assemblyName);
        if (symbol is not INamedTypeSymbol resourceType || symbol.TypeKind == TypeKind.Error || IsMarkupExtensionType(resourceType))
            return false;
        return true;
    }

    private static bool IsNullResource(XamlObjectNode? entry) =>
        entry is { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Null" };

    private TargetKind GetTargetKind(XamlObjectNode node, INamedTypeSymbol? nodeType,
        XamlPropertyAssignment assignment, BindingContext valueContext)
    {
        if (node.FactoryMethod is null && node.ConstructorArguments.IsDefaultOrEmpty &&
            WpfNativeStyleScope.IsStyleProperty(assignment.PropertyName, assignment.XmlNamespace, node, nodeType, valueContext, "BasedOn") &&
            IsWpfType(nodeType, "Style"))
            return TargetKind.BasedOn;
        if (WpfNativeMarkupRewriter.IsInlineStyleProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, nodeType, valueContext) ||
            WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace,
                node.XmlNamespace, nodeType, valueContext, "System.Windows", "FrameworkContentElement", "Style"))
            return TargetKind.Style;
        return WpfNativeMarkupRewriter.IsCanonicalProperty(assignment.PropertyName, assignment.XmlNamespace,
            node.XmlNamespace, nodeType, valueContext, "System.Windows.Controls", "Control", "Template", respectExplicitOwner: true)
            ? TargetKind.ControlTemplate : TargetKind.Property;
    }

    private string? FindTargetMismatch(XamlObjectNode node, INamedTypeSymbol? nodeType, BindingContext valueContext,
        TargetKind kind, Lookup result, INamedTypeSymbol? sourceType, string key, TemplateSetterTarget? templateSetter,
        out bool compatible)
    {
        compatible = false;
        if (nodeType is null || sourceType is null) return null;
        var (sourceNamespace, sourceName) = kind == TargetKind.ControlTemplate || templateSetter is not null
            ? ("System.Windows.Controls", "ControlTemplate")
            : ("System.Windows", "Style");
        if (!IsWpfType(sourceType, sourceName, sourceNamespace)) return null;

        var isBasedOn = kind == TargetKind.BasedOn;
        var isClassRoot = ReferenceEquals(node, context.Document.RootObject) && context.Document.IsClassBacked;
        INamedTypeSymbol? receiver;
        if (templateSetter is { } styleSetter)
            receiver = styleSetter.ControlType;
        else if (isBasedOn)
            receiver = WpfNativeMarkupRewriter.ResolveTargetType(node, nodeType, valueContext, sourceNamespace, sourceName);
        else
        {
            if (node.FactoryMethod is not null) return null;

            receiver = nodeType;
            // A class-backed root uses the actual x:Class rather than the tag's base type.
            if (isClassRoot)
            {
                receiver = context.Compilation.Assembly.GetTypeByMetadataName(context.Document.ClassFullName!);
                if (receiver is null || !TypeMemberFinder.IsSameOrDerivedFrom(receiver, nodeType)) return null;
            }
        }

        var entry = WpfNativeCompactStyles.NormalizeOwner(result.Entry!, CompactStyles?.ImplicitProperties == true);
        var entryContext = context.WithXmlNamespaces(entry.XmlNamespaces);
        var required = result.AssemblyName is null
            ? WpfNativeMarkupRewriter.ResolveTargetType(entry, sourceType, entryContext, sourceNamespace, sourceName)
            : ResolveReferencedTargetType(entry);
        // A missing or runtime TargetType is not evidence of a mismatch. WPF also treats
        // its default IFrameworkInputElement target specially, so only enforce proven element types.
        if (receiver is null || required is null || !IsFrameworkElementType(receiver) || !IsFrameworkElementType(required))
            return null;
        if (TypeMemberFinder.IsSameOrDerivedFrom(receiver, required))
        {
            compatible = true;
            return null;
        }
        // A Style targeting a base control can still apply the template to one of its derived controls.
        // WPF also allows a later Setter for the same dependency property to replace this value.
        if (templateSetter is { } template &&
            (TypeMemberFinder.IsSameOrDerivedFrom(required, receiver) || HasLaterTemplateSetter(node, template)))
            return null;
        // InitializeComponent can load root BAML into an already constructed subtype of x:Class.
        if (!isBasedOn && isClassRoot && !receiver.IsSealed && TypeMemberFinder.IsSameOrDerivedFrom(required, receiver))
            return null;

        var detail = isBasedOn ? "cannot be used as BasedOn for a Style targeting " :
            templateSetter is not null ? "cannot be used by a Template setter in a Style targeting " : "cannot be applied to ";
        return "Resource '" + key + "' is a " + sourceName + " targeting '" + required.ToDisplayString() + "', which " +
            detail + "'" + receiver.ToDisplayString() + "'.";
    }

    private INamedTypeSymbol? ResolveReferencedTargetType(XamlObjectNode entry)
    {
        var metadata = entry.PropertyAssignments.FirstOrDefault(assignment =>
            assignment is { XmlNamespace: WpfBamlResourceMetadata.XmlNamespace, PropertyName: WpfBamlResourceMetadata.TargetTypeId, Condition: null });
        if (metadata is null || !short.TryParse(metadata.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id) ||
            WpfKnownTypeCatalog.GetBamlTypeName(id) is not { } name)
            return null;

        var known = WpfKnownTypeCatalog.Entries[name];
        return WpfKnownTypeResolver.TryResolve(known.ClrNamespace, name, context.Compilation, out var type) ? type : null;
    }

    private bool IsFrameworkElementType(INamedTypeSymbol type)
    {
        return type is { TypeKind: TypeKind.Class } &&
            (DerivesFrom("FrameworkElement") || DerivesFrom("FrameworkContentElement"));

        bool DerivesFrom(string name) =>
            WpfKnownTypeResolver.TryResolve("System.Windows", name, context.Compilation, out var known) &&
            known is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, known);
    }

    private bool IsAssignable(ITypeSymbol? source, ITypeSymbol target)
    {
        if (source is null) return target.IsReferenceType ||
            target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var conversion = context.Compilation.ClassifyCommonConversion(source, target);
        return conversion.IsImplicit && !conversion.IsNumeric && !conversion.IsUserDefined;
    }

    // Implicit styles are keyed by the control type. They must follow the same
    // ancestor, merged dictionary and application precedence as named resources.
    private readonly record struct LookupKey(string? Name, INamedTypeSymbol? StyleTarget)
    {
        public static implicit operator LookupKey(string name) => new(name, null);
    }

    private Lookup FindResource(XamlObjectNode node, LookupKey key, XamlDocumentModel document,
        XamlPropertyAssignment assignment, TargetKind kind, XamlObjectNode? requestingSetterStyle)
    {
        if (parents.Count == 0) IndexParents(document.RootObject);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DictionaryIdentity(document, null) };
        XamlObjectNode? child = null;
        XamlPropertyElement? childProperty = null;
        var trackElementOrder = kind == TargetKind.Property;
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkTemplate", context.Compilation, out var frameworkTemplate);
        var insideTemplate = false;
        for (var current = node; ; current = parents[current].Parent)
        {
            var type = ResolveType(current);
            var isRequester = ReferenceEquals(current, node);
            insideTemplate = insideTemplate || (type is not null && frameworkTemplate is not null &&
                TypeMemberFinder.IsSameOrDerivedFrom(type, frameworkTemplate));
            // A template or other non-element owner can defer construction of its children.
            trackElementOrder = trackElementOrder && current.Condition is null && childProperty?.Condition is null &&
                type is not null && IsFrameworkElementType(type);
            (int Line, int Column)? requestPosition = trackElementOrder
                ? childProperty is not null ? (childProperty.Line, childProperty.Column)
                    : child is not null ? (child.Line, child.Column)
                    : (assignment.Line, assignment.Column)
                : null;
            var dictionary = GetDictionaryKind(type);
            var fromMergedChild = dictionary == DictionaryKind.Stock && childProperty is not null &&
                IsDictionaryProperty(current, type, childProperty.PropertyName, childProperty.XmlNamespace,
                    childProperty.XmlNamespaces, "MergedDictionaries");
            var result = dictionary switch
            {
                // Template expansion can choose a resource after the containing
                // dictionary has finished loading, even when WPF prefetched an earlier sibling.
                DictionaryKind.Stock when insideTemplate && fromMergedChild => Lookup.Unknown,
                DictionaryKind.Stock => FindInDictionary(document, current, key, child, visited,
                    beforePrimaryEntries: fromMergedChild),
                DictionaryKind.Custom => Lookup.Unknown,
                _ => FindInOwnerResources(document, current, key, child, childProperty, visited,
                    isRequester && kind == TargetKind.BasedOn ? assignment : null,
                    isRequester && kind is TargetKind.Style or TargetKind.ControlTemplate,
                    ReferenceEquals(current, requestingSetterStyle) ? node : null,
                    requestPosition)
            };

            if (result.State != LookupState.Missing) return result;
            if (!parents.TryGetValue(current, out var parent)) break;
            child = current;
            childProperty = parent.Property;
        }

        if (IsApplication(document.RootObject)) return Lookup.Missing;
        XamlDocumentModel? application = null;
        foreach (var candidate in documents)
        {
            if (!candidate.IsValid || !IsApplication(candidate.RootObject)) continue;
            if (application is not null) return Lookup.Unknown;
            application = candidate;
        }
        // A library or an editor snapshot may acquire resources from a host application.
        if (application is null) return Lookup.Unknown;
        return FindInOwnerResources(application, application.RootObject, key, null, null, visited) with { Application = application };
    }

    // Only an otherwise conclusive missing or incompatible application lookup
    // needs this check. Keep successful authored type checks quiet.
    private bool ApplicationResourcesCanChange(Lookup result) =>
        result.Application is { } app && (applicationResourcesCanChange ??= HasCustomApplicationInitialization(app));

    private bool HasCustomApplicationInitialization(XamlDocumentModel app)
    {
        if (!app.IsClassBacked) return false;
        if (!CodeBlockRegistry.Get(app).IsEmpty) return true;
        if (app.RootObject.PropertyAssignments.Any(assignment => !assignment.IsAttached &&
                assignment.XmlNamespace.Length == 0 && assignment.PropertyName is "Startup" or "Activated"))
            return true;

        var compilation = context.Compilation;
        var owner = compilation.Assembly.GetTypeByMetadataName(app.ClassFullName!);
        return owner is not null &&
            (owner.GetMembers().Any(member => CanRunTypeInitializationCode(member) ||
                member is IMethodSymbol { Name: "OnStartup" or "OnActivated", IsOverride: true }) ||
            owner.InstanceConstructors.Any(constructor => !constructor.IsImplicitlyDeclared &&
                !HasProvenResourceConstruction(compilation, owner, constructor, allowCodeAfterMarkup: false)));
    }

    private Lookup FindInOwnerResources(XamlDocumentModel document, XamlObjectNode node, LookupKey key,
        XamlObjectNode? child, XamlPropertyElement? childProperty, HashSet<string> visited,
        XamlPropertyAssignment? requestingBasedOn = null, bool deferOwnResources = false,
        XamlObjectNode? requestingStyleSetter = null, (int Line, int Column)? requestPosition = null)
    {
        var type = ResolveType(node);
        if (node.PropertyAssignments.Any(value => IsResources(node, type, value.PropertyName,
                value.XmlNamespace, node.XmlNamespaces)))
            return Lookup.Unknown;
        var resources = node.PropertyElements.Where(value => IsResources(node, type, value.PropertyName,
            value.XmlNamespace, value.XmlNamespaces)).ToArray();
        // The current Style.Resources element may not have been assigned when its BasedOn attribute is evaluated.
        if (resources.Length > 1 || resources.Length != 0 && requestingBasedOn is not null) return Lookup.Unknown;
        var local = Lookup.Missing;
        if (resources.Length != 0)
        {
            var resourceProperty = resources[0];
            if (!IsLaterElementResources(resourceProperty))
            {
                local = FindInResources(document, resourceProperty, key,
                    ReferenceEquals(childProperty, resourceProperty) ? child : null, visited, out var replaced);
                // Inline entries populate the current dictionary. A direct Style or Template can run before replacement.
                if (local.State == LookupState.Missing && (!replaced || deferOwnResources) && MayHaveConstructedResources())
                    return Lookup.Unknown;
            }
            else if ((document.IsClassBacked && ReferenceEquals(node, document.RootObject)) ||
                     !HasNoExplicitConstruction() || !IsStockElementAssembly(type))
                return Lookup.Unknown;
        }
        else if (MayHaveConstructedResources())
            return Lookup.Unknown;
        // Direct Style and Template attributes can resolve before the element's Resources are assigned.
        // A setter can likewise resolve before its owning Style declares its Resources.
        if (local.State != LookupState.Missing)
        {
            var laterStyleResources = requestingStyleSetter is not null &&
                (resources[0].Line, resources[0].Column).CompareTo((requestingStyleSetter.Line, requestingStyleSetter.Column)) > 0;
            return deferOwnResources || laterStyleResources ? Lookup.Unknown : local;
        }
        var scoped = context.WithXmlNamespaces(node.XmlNamespaces);
        // A style's declared base may contribute a resource closer than an ancestor dictionary.
        if (node.PropertyAssignments.Any(value => !ReferenceEquals(value, requestingBasedOn) &&
                WpfNativeStyleScope.IsStyleProperty(value.PropertyName, value.XmlNamespace, node, type, scoped, "BasedOn")) ||
            node.PropertyElements.Any(value => WpfNativeStyleScope.IsStyleProperty(value.PropertyName,
                value.XmlNamespace, node, type, scoped.WithXmlNamespaces(value.XmlNamespaces), "BasedOn")))
            return Lookup.Unknown;
        return Lookup.Missing;

        bool HasNoExplicitConstruction() =>
            node.FactoryMethod is null && node.ConstructorArguments.IsDefaultOrEmpty;

        bool IsStockElementAssembly(INamedTypeSymbol? candidate) =>
            WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element) &&
            element is not null && SymbolEqualityComparer.Default.Equals(candidate?.ContainingAssembly, element.ContainingAssembly);

        bool MayHaveConstructedResources() =>
            type is not null && IsFrameworkElementType(type) && !HasEmptyResourcesAfterConstruction(type);

        bool HasEmptyResourcesAfterConstruction(INamedTypeSymbol elementType)
        {
            if (!HasNoExplicitConstruction()) return false;
            var hydratedRoot = document.IsClassBacked && ReferenceEquals(node, document.RootObject);
            if (!hydratedRoot && IsStockElementAssembly(elementType)) return true;

            // WPF loads class-backed markup into the x:Class instance instead of constructing the tag's stock type.
            var constructedType = hydratedRoot
                ? context.Compilation.Assembly.GetTypeByMetadataName(document.ClassFullName!)
                : elementType;
            if (constructedType is null || constructedType.DeclaringSyntaxReferences.IsDefaultOrEmpty ||
                !IsStockElementAssembly(constructedType.BaseType) ||
                (hydratedRoot && !SymbolEqualityComparer.Default.Equals(constructedType.BaseType, elementType)) ||
                constructedType.InstanceConstructors.Length != 1 ||
                constructedType.InstanceConstructors[0] is not
                    { DeclaredAccessibility: Accessibility.Public } constructor ||
                // WPF base constructors can call overrides and use metadata initialized by the subclass.
                constructedType.GetMembers().Any(member => !member.IsStatic && member.IsOverride || CanRunTypeInitializationCode(member)))
                return false;
            return constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty ||
                hydratedRoot && HasProvenResourceConstruction(context.Compilation, constructedType, constructor, allowCodeAfterMarkup: true);
        }

        bool IsLaterElementResources(XamlPropertyElement property)
        {
            if (requestPosition is not { } position || property.Condition is not null ||
                ReferenceEquals(childProperty, property) || (property.Line, property.Column).CompareTo(position) <= 0)
                return false;

            var propertyContext = context.WithXmlNamespaces(property.XmlNamespaces);
            return IsCanonicalResources("FrameworkElement") || IsCanonicalResources("FrameworkContentElement");

            bool IsCanonicalResources(string owner) =>
                WpfNativeMarkupRewriter.IsCanonicalProperty(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, type, propertyContext, "System.Windows", owner, "Resources", respectExplicitOwner: true);
        }
    }

    private static bool CanRunTypeInitializationCode(ISymbol member) =>
        member is IMethodSymbol { MethodKind: MethodKind.StaticConstructor, IsImplicitlyDeclared: false } ||
        member is not IFieldSymbol { IsConst: true } && member.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax() switch
            {
                VariableDeclaratorSyntax variable => variable.Initializer is not null,
                PropertyDeclarationSyntax property => property.Initializer is not null,
                EventFieldDeclarationSyntax field => field.Declaration.Variables.Any(variable => variable.Initializer is not null),
                _ => false,
            });

    private static bool HasProvenResourceConstruction(Compilation compilation, INamedTypeSymbol owner,
        IMethodSymbol constructor, bool allowCodeAfterMarkup)
    {
        if (constructor.DeclaringSyntaxReferences.Length != 1 ||
            constructor.DeclaringSyntaxReferences[0].GetSyntax() is not ConstructorDeclarationSyntax declaration ||
            declaration.Initializer is { } initializer &&
            (initializer.ThisOrBaseKeyword.ValueText != "base" || initializer.ArgumentList.Arguments.Count != 0))
            return false;

        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        if (declaration.ExpressionBody is { } expressionBody)
            return IsMarkupInitialization(expressionBody.Expression);
        if (declaration.Body is null) return false;

        foreach (var statement in declaration.Body.Statements)
        {
            if (statement is not ExpressionStatementSyntax expression) return false;
            if (IsMarkupInitialization(expression.Expression))
            {
                if (allowCodeAfterMarkup) return true;
            }
            else if (!IsParameterFieldStore(expression)) return false;
        }
        // An Application can change resources after its own markup loads, before
        // a later view uses them. An empty or field-store-only constructor is safe.
        return !allowCodeAfterMarkup;

        bool IsMarkupInitialization(ExpressionSyntax expression)
        {
            if (expression is not InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } invocation ||
                invocation.Expression is not (IdentifierNameSyntax { Identifier.ValueText: "InitializeComponent" } or
                    MemberAccessExpressionSyntax
                    { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax { Identifier.ValueText: "InitializeComponent" } }))
                return false;

            var target = model.GetSymbolInfo(invocation);
            if (target.Symbol is { } symbol)
                return SymbolEqualityComparer.Default.Equals(symbol.ContainingType, owner) && symbol is IMethodSymbol
                    { MethodKind: MethodKind.Ordinary, IsStatic: false, Arity: 0, Parameters.IsEmpty: true, ReturnsVoid: true } method &&
                    IsGeneratedMarkupMethod(method);

            // Before WPF generates InitializeComponent, an ordinary self call can be unresolved.
            return target.CandidateSymbols.IsEmpty && owner.GetMembers("InitializeComponent").IsEmpty;
        }

        bool IsParameterFieldStore(ExpressionStatementSyntax statement) =>
            model.GetOperation(statement) is IExpressionStatementOperation
            {
                Operation: ISimpleAssignmentOperation
                {
                    IsRef: false,
                    Target: IFieldReferenceOperation
                    {
                        Field: { IsStatic: false, DeclaredAccessibility: Accessibility.Private, RefKind: RefKind.None } field,
                        Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance },
                    },
                    Value: IParameterReferenceOperation { Parameter: { RefKind: RefKind.None } parameter },
                },
            } &&
            SymbolEqualityComparer.Default.Equals(field.ContainingType, owner) &&
            SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, constructor) &&
            compilation.ClassifyCommonConversion(parameter.Type, field.Type).IsIdentity;
    }

    private static bool IsGeneratedMarkupMethod(IMethodSymbol method) =>
        method.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute" &&
            attribute.ConstructorArguments.Length == 2 &&
            attribute.ConstructorArguments[0].Value is "PresentationBuildTasks" or WpfNativeDesignTimeCompiler.GeneratorName);

    private Lookup FindInResources(XamlDocumentModel document, XamlPropertyElement resources, LookupKey key,
        XamlObjectNode? before, HashSet<string> visited, out bool replaced)
    {
        replaced = false;
        if (resources.Condition is not null) return Lookup.Unknown;
        if (resources.ObjectValues.Length == 1)
        {
            var value = resources.ObjectValues[0];
            var type = ResolveType(value);
            var dictionary = GetDictionaryKind(type);
            // WPF assigns a sole ResourceDictionary object to Resources, even
            // if it has x:Key. Inside a dictionary, keyed objects are entries.
            if (dictionary == DictionaryKind.Stock)
            {
                replaced = !ReferenceEquals(before, value);
                return replaced ? FindInDictionary(document, value, key, null, visited) : Lookup.Missing;
            }
            if (dictionary == DictionaryKind.Custom ||
                value.Key is null && (type is null || IsMarkupExtensionType(type)))
                return ReferenceEquals(before, value) ? Lookup.Missing : Lookup.Unknown;
        }
        return FindEntry(resources.ObjectValues, key, before);
    }

    private Lookup FindInDictionary(XamlDocumentModel document, XamlObjectNode dictionary, LookupKey key,
        XamlObjectNode? before, HashSet<string> visited, string? assemblyName = null,
        bool beforePrimaryEntries = false, DictionaryPart part = DictionaryPart.All)
    {
        if (dictionary.Condition is not null) return Lookup.Unknown;
        // While WPF reads a merged child, the containing dictionary's authored
        // primary entries are still deferred. A Source value may already be loaded.
        if (!beforePrimaryEntries && part != DictionaryPart.Merges)
        {
            var local = FindEntry(dictionary.ChildObjects, key, before, assemblyName);
            if (local.State != LookupState.Missing)
            {
                if (part == DictionaryPart.Primary || !IsLiteralNullResource(local))
                    return local;
                var fallback = TryGetDictionaryLinks(dictionary, out var localMerges, out var localSource) &&
                    localSource is null
                    ? FindInMergedDictionaries(document, localMerges, key, before, visited, assemblyName)
                    : Lookup.Unknown;
                return ResolvePrimaryNull(local, fallback);
            }
        }

        if (!TryGetDictionaryLinks(dictionary, out var merges, out var source))
            return Lookup.Unknown;
        if (source is null)
            return part == DictionaryPart.Primary ? Lookup.Missing :
                FindInMergedDictionaries(document, merges, key, before, visited, assemblyName);

        if (!TryResolveDictionary(document, assemblyName, source, out var target, out var targetAssembly) ||
            !HasKnownSourcedEntries(target, targetAssembly))
            return Lookup.Unknown;

        // A simple Source forwards the whole search. With appended merges, check
        // the sourced primary first, then the appended merges and the sourced merges.
        if (part == DictionaryPart.Primary || part == DictionaryPart.All && merges.IsEmpty)
            return FindInSource(part);
        if (part == DictionaryPart.All)
        {
            var primary = FindInSource(DictionaryPart.Primary);
            if (primary.State != LookupState.Missing)
                return IsLiteralNullResource(primary) ? ResolvePrimaryNull(primary, FindMergedValues()) : primary;
        }

        return FindMergedValues();

        Lookup FindMergedValues()
        {
            // The sourced primary search has finished. An appended sibling can load
            // that same file again without being in a recursive dictionary cycle.
            var appended = FindInMergedDictionaries(document, merges, key, before, visited, assemblyName);
            if (appended.State != LookupState.Missing && !appended.StableNull) return appended;
            var sourcedMerges = FindInSource(DictionaryPart.Merges);
            return sourcedMerges.State == LookupState.Missing ? appended : sourcedMerges;
        }

        Lookup FindInSource(DictionaryPart sourcePart)
        {
            var identity = DictionaryIdentity(target, targetAssembly);
            if (!visited.Add(identity)) return Lookup.Unknown;
            var result = FindInDictionary(target, target.RootObject, key, null, visited, targetAssembly, part: sourcePart);
            visited.Remove(identity);
            return result;
        }
    }

    private static bool IsLiteralNullResource(Lookup lookup) =>
        lookup.Entry is { FactoryMethod: null } entry && IsNullResource(entry) &&
        entry.ConstructorArguments.IsDefaultOrEmpty;

    private static Lookup ResolvePrimaryNull(Lookup primary, Lookup merged)
    {
        // The first read can inflate a deferred primary entry to null. Once
        // it is cached as null, WPF may continue the search through the merges.
        return primary.Entry?.IsShared == false || merged.State == LookupState.Missing || merged.StableNull
            ? primary with { StableNull = true }
            : Lookup.CacheDependentNull;
    }

    private bool HasKnownSourcedEntries(XamlDocumentModel document, string? assemblyName)
    {
        if (!document.IsClassBacked) return true;
        // Source loads the x:Class instance. Its constructor can replace even a primary entry
        // after InitializeComponent. Referenced catalogs carry XAML without the author's C#.
        if (assemblyName is not null || !CodeBlockRegistry.Get(document).IsEmpty) return false;
        var compilation = context.Compilation;
        var owner = compilation.Assembly.GetTypeByMetadataName(document.ClassFullName!);
        return owner is not null && !owner.DeclaringSyntaxReferences.IsDefaultOrEmpty &&
            (GetDictionaryKind(owner.BaseType) == DictionaryKind.Stock || owner.BaseType?.SpecialType == SpecialType.System_Object) &&
            // EndInit, XAML event handlers and other authored callbacks can also change entries.
            !owner.GetMembers().Any(member => CanRunTypeInitializationCode(member) || member is IMethodSymbol
                { IsImplicitlyDeclared: false, MethodKind: not MethodKind.Constructor } method && !IsGeneratedMarkupMethod(method)) &&
            owner.InstanceConstructors.All(constructor => constructor.IsImplicitlyDeclared ||
                HasProvenResourceConstruction(compilation, owner, constructor, allowCodeAfterMarkup: false));
    }

    private Lookup FindInMergedDictionaries(XamlDocumentModel document, ImmutableArray<XamlObjectNode> merges, LookupKey key,
        XamlObjectNode? before, HashSet<string> visited, string? assemblyName)
    {
        var nullMatch = Lookup.Missing;
        for (var i = merges.Length - 1; i >= 0; i--)
        {
            var child = merges[i];
            if (!IsBefore(child, before)) continue;
            if (!IsResourceDictionary(child)) return Lookup.Unknown;
            var found = FindInDictionary(document, child, key, null, visited, assemblyName);
            if (found.State == LookupState.Missing) continue;
            if (!found.StableNull) return IsNullResource(found.Entry) ? Lookup.Unknown : found;

            // A merged value of null does not stop WPF's search, but the key
            // still belongs to this dictionary if no non-null sibling supplies it.
            nullMatch = found;
        }
        return nullMatch;
    }

    internal bool TryGetDictionaryLinks(XamlObjectNode dictionary, out ImmutableArray<XamlObjectNode> merged,
        out string? source)
    {
        merged = ImmutableArray<XamlObjectNode>.Empty;
        source = null;
        var type = ResolveType(dictionary);
        var merges = dictionary.PropertyElements.Where(value => IsDictionaryProperty(dictionary, type,
            value.PropertyName, value.XmlNamespace, value.XmlNamespaces, "MergedDictionaries")).ToArray();
        var sources = dictionary.PropertyAssignments.Where(value => IsDictionaryProperty(dictionary, type,
            value.PropertyName, value.XmlNamespace, dictionary.XmlNamespaces, "Source")).ToArray();
        var sourceElements = dictionary.PropertyElements.Where(value => IsDictionaryProperty(dictionary, type,
            value.PropertyName, value.XmlNamespace, value.XmlNamespaces, "Source")).ToArray();
        if (merges.Length > 1 || sources.Length + sourceElements.Length > 1 ||
            merges.Length != 0 && sourceElements.Length != 0)
            return false;
        if (merges.Length == 1)
        {
            if (merges[0].Condition is not null) return false;
            merged = merges[0].ObjectValues;
        }
        if (sources.Length == 0 && sourceElements.Length == 0) return true;
        source = sources.Length == 1 && sources[0].Condition is null ? sources[0].Value :
            sourceElements.Length == 1 && sourceElements[0].Condition is null && sourceElements[0].ObjectValues.IsEmpty
                ? sourceElements[0].TextContent : null;
        return source is not null;
    }

    internal bool TryResolveDictionary(XamlDocumentModel document, string? assemblyName, string source,
        out XamlDocumentModel target, out string? targetAssembly)
    {
        target = null!;
        if (!TryResolveDictionaryPath(document.TargetPath, assemblyName, source, out var targetPath, out targetAssembly))
            return false;
        var requestedAssembly = targetAssembly;
        var candidates = requestedAssembly is null
            ? documents.Select(candidate => (Document: candidate, Assembly: (string?)null))
            : referencedResources.Where(candidate => string.Equals(candidate.AssemblyName, requestedAssembly, StringComparison.OrdinalIgnoreCase))
                .Select(candidate => (candidate.Document, Assembly: (string?)candidate.AssemblyName));
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.Document.TargetPath.Replace('\\', '/'), targetPath, StringComparison.OrdinalIgnoreCase)) continue;
            if (target is not null) return false;
            target = candidate.Document;
            targetAssembly = candidate.Assembly;
        }
        return target is { IsValid: true } && IsResourceDictionary(target.RootObject);
    }

    private static string DictionaryIdentity(XamlDocumentModel document, string? assemblyName) =>
        assemblyName is null ? document.FilePath : assemblyName + "|" + document.TargetPath;

    // WPF's {} escape makes the rest of an x:Key literal, including an empty string.
    internal static string? ReadLiteralKey(string raw) =>
        raw.StartsWith("{}", StringComparison.Ordinal) ? raw.Substring(2) :
        raw.StartsWith("{", StringComparison.Ordinal) ? null : raw;

    private Lookup FindEntry(IEnumerable<XamlObjectNode> entries, LookupKey key, XamlObjectNode? before, string? assemblyName = null)
    {
        XamlObjectNode? found = null;
        var unknownKey = false;
        foreach (var entry in entries)
        {
            if (!IsBefore(entry, before)) continue;
            if (key.StyleTarget is { } target)
            {
                var namespaces = entry.XmlNamespaces;
                if (assemblyName is not null && namespaces is not null)
                {
                    var qualified = namespaces.ToBuilder();
                    foreach (var pair in namespaces)
                        if (pair.Value.StartsWith("clr-namespace:", StringComparison.Ordinal) &&
                            pair.Value.IndexOf(";assembly=", StringComparison.Ordinal) < 0)
                            qualified[pair.Key] = pair.Value + ";assembly=" + assemblyName;
                    namespaces = qualified.ToImmutable();
                }
                var entryContext = context.WithXmlNamespaces(namespaces);
                INamedTypeSymbol? explicitKeyType = null;
                if (entry.Key is not null)
                {
                    var trimmedKey = entry.Key.Trim();
                    if (!trimmedKey.StartsWith("{", StringComparison.Ordinal))
                        continue;
                    if (!parser.TryParseMarkupExtension(trimmedKey, out var keyMarkup) ||
                        WpfMarkupExtensionSemantics.Classify(keyMarkup.Name, entryContext) != XamlMarkupExtensionKind.Type)
                    {
                        unknownKey = true;
                        continue;
                    }
                    var typeArg = keyMarkup.Arguments.FirstOrDefault(a => !a.IsNamed || a.Name == "TypeName").Value;
                    if (string.IsNullOrWhiteSpace(typeArg))
                    {
                        unknownKey = true;
                        continue;
                    }
                    explicitKeyType = TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(typeArg), entryContext) as INamedTypeSymbol;
                    if (explicitKeyType is null)
                    {
                        unknownKey = true;
                        continue;
                    }
                }
                var style = WpfNativeCompactStyles.NormalizeOwner(entry, CompactStyles?.ImplicitProperties == true);
                var styleType = ResolveType(style, assemblyName);
                if (styleType is null || !IsWpfType(styleType, "Style")) continue;
                var required = explicitKeyType ?? (assemblyName is null
                    ? WpfNativeMarkupRewriter.ResolveTargetType(style, styleType,
                        context.WithXmlNamespaces(style.XmlNamespaces), "System.Windows", "Style")
                    : ResolveReferencedTargetType(style));
                if (SymbolEqualityComparer.Default.Equals(required, target))
                    return entry.Condition is not null ? Lookup.Unknown : new Lookup(LookupState.Found, entry, assemblyName);
                continue;
            }
            if (entry.Key is not { } raw) continue;
            var (entryKey, unresolved) = ReadStringKey(raw, entry.XmlNamespaces, assemblyName);
            unknownKey |= unresolved;
            if (!string.Equals(entryKey, key.Name, StringComparison.Ordinal)) continue;
            if (found is not null || entry.Condition is not null) return Lookup.Unknown;
            found = entry;
        }
        if (found is not null) return new Lookup(LookupState.Found, found, assemblyName);
        return unknownKey ? Lookup.Unknown : Lookup.Missing;
    }

    internal (string? Text, bool Unresolved) ReadStringKey(string raw, ImmutableDictionary<string, string>? namespaces,
        string? assemblyName)
    {
        if (ReadLiteralKey(raw) is { } literal) return (literal, false);
        if (!parser.TryParseMarkupExtension(raw, out var markup)) return (null, true);

        var scoped = context.WithXmlNamespaces(namespaces);
        if (ReadStaticMember(markup, scoped) is { } member)
        {
            if (IsSystemColorResourceKey(member.Owner, member.Name, scoped)) return (null, false);
            if (assemblyName is null && ReadStaticStringConstant(member.Owner, member.Name, scoped) is { } constant)
                return (constant, false);
        }
        return (null, !IsNonStringKey(markup.Name, scoped));
    }

    internal static (string Owner, string Name)? ReadStaticMember(MarkupExtensionInfo markup, BindingContext context)
    {
        if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var extensionAlias, out var extension) ||
            extension is not ("Static" or "StaticExtension") || !context.XmlNamespaces.TryGetValue(extensionAlias, out var extensionNamespace) ||
            extensionNamespace is not (WpfXmlNamespaces.Xaml or "http://schemas.microsoft.com/winfx/2009/xaml") || markup.Arguments.Length != 1 ||
            markup.Arguments[0] is { IsNamed: true, Name: not "Member" })
            return null;

        var member = XamlQuotedValueSemantics.TrimAndUnquote(markup.Arguments[0].Value);
        var dot = member.LastIndexOf('.');
        if (dot <= 0 || dot >= member.Length - 1) return null;
        var owner = member.Substring(0, dot).Trim();
        var name = member.Substring(dot + 1).Trim();
        return owner.Length > 0 && name.Length > 0 ? (owner, name) : null;
    }

    private static bool IsSystemColorResourceKey(string owner, string name, BindingContext context)
    {
        // WPF's SystemColors keys compare by system resource ID and cannot match a string.
        if (!WpfNativeMarkupRewriter.TryResolveTypeQName(owner, context, out var xmlNamespace, out var typeName, out var type) ||
            typeName != "SystemColors" || type is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceKey", context.Compilation, out var keyType) || keyType is null ||
            !SymbolEqualityComparer.Default.Equals(type, keyType.ContainingAssembly.GetTypeByMetadataName("System.Windows.SystemColors")))
            return false;

        if (xmlNamespace != WpfXmlNamespaces.Presentation &&
            !(XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clr, out var assembly) &&
              clr == "System.Windows" && string.Equals(assembly, keyType.ContainingAssembly.Name, StringComparison.OrdinalIgnoreCase)))
            return false;

        return type.GetMembers(name).OfType<IPropertySymbol>().Any(property =>
            property is { IsStatic: true, GetMethod.DeclaredAccessibility: Accessibility.Public } &&
            SymbolEqualityComparer.Default.Equals(property.Type, keyType));
    }

    private string? ReadStaticStringConstant(string owner, string fieldName, BindingContext context)
    {
        if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(owner, ':', out var ownerAlias, out var ownerName) ||
            !context.XmlNamespaces.TryGetValue(ownerAlias, out var ownerNamespace) ||
            !ownerNamespace.StartsWith("clr-namespace:", StringComparison.Ordinal) ||
            !XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(ownerNamespace, out var clrNamespace, out var assembly))
            return null;

        var ownerAssembly = context.Compilation.Assembly;
        var external = assembly is not null && !string.Equals(assembly, ownerAssembly.Name, StringComparison.OrdinalIgnoreCase);
        if (external)
        {
            if (resourceConstants.IsEmpty) return null;
            var references = context.Compilation.SourceModule.ReferencedAssemblySymbols
                .Where(reference => string.Equals(reference.Name, assembly, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (references.Length != 1) return null;
            ownerAssembly = references[0];
        }

        var metadataName = string.IsNullOrEmpty(clrNamespace) ? ownerName : clrNamespace + "." + ownerName;
        if (ownerAssembly.GetTypeByMetadataName(metadataName) is not { DeclaredAccessibility: Accessibility.Public, Arity: 0 } ownerType ||
            !SymbolEqualityComparer.Default.Equals(ownerAssembly, ownerType.ContainingAssembly)) return null;
        var members = ownerType.GetMembers(fieldName);
        if (members.Length != 1 || members[0] is not IFieldSymbol
            { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_String, ConstantValue: string value }) return null;
        if (!external) return value;

        using var hash = System.Security.Cryptography.SHA256.Create();
        return ownerType.ContainingType is null &&
            WpfResourceConstantFingerprint.Compute(hash, ownerAssembly.Identity.GetDisplayName(), metadataName, fieldName, value) is { } proof &&
            resourceConstants.Contains(proof) ? value : null;
    }

    private static bool IsNonStringKey(string extensionName, BindingContext context)
    {
        if (WpfMarkupExtensionSemantics.Classify(extensionName, context) == XamlMarkupExtensionKind.Type) return true;

        // Only the stock extension returns this key object unconditionally. A
        // custom extension, including a derived key, can return a string.
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "ComponentResourceKey", context.Compilation, out var componentKey) ||
            componentKey is null || !SymbolEqualityComparer.Default.Equals(componentKey,
                WpfMarkupExtensionSemantics.ResolveCustom(extensionName, context).Type))
            return false;

        // The general extension resolver can prefer a known framework type by
        // CLR namespace alone. Here a lookalike from an app assembly is unknown.
        var prefix = XamlTokenSplitSemantics.TrySplitAtFirstSeparator(extensionName, ':', out var alias, out _)
            ? alias : string.Empty;
        if (!context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace)) return false;
        if (xmlNamespace == WpfXmlNamespaces.Presentation) return true;

        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly))
            return IsComponentKeyNamespace(clrNamespace, assembly);

        return context.XmlnsMap.TryGetNamespaces(xmlNamespace, out var mappings) && mappings.Count != 0 &&
            mappings.All(mapping => IsComponentKeyNamespace(mapping.ClrNamespace, mapping.DeclaringAssemblyName));

        bool IsComponentKeyNamespace(string candidate, string? assemblyName) => candidate == "System.Windows" &&
            string.Equals(assemblyName, componentKey.ContainingAssembly.Name, StringComparison.OrdinalIgnoreCase);
    }

    private bool TryResolveDictionaryPath(string ownerPath, string? ownerAssembly, string source, out string path, out string? assembly)
    {
        path = string.Empty;
        assembly = ownerAssembly;
        var value = source.Trim().Replace('\\', '/');
        var rooted = value.StartsWith("/", StringComparison.Ordinal);
        if (value.StartsWith(ApplicationPackPrefix, StringComparison.OrdinalIgnoreCase))
        {
            rooted = true;
            value = value.Substring(ApplicationPackPrefix.Length);
        }
        if (value.Length == 0 || value.StartsWith("{", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal) ||
            value.IndexOfAny(new[] { ':', '?', '#' }) >= 0)
            return false;
        value = value.TrimStart('/');
        int component = value.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (component >= 0)
        {
            // With a relative Source, WPF retains the directory of the containing
            // pack URI. An embedded ;component segment is not an assembly root.
            if (!rooted || !TryResolveComponentAssembly(value.Substring(0, component), out assembly)) return false;
            rooted = true;
            value = value.Substring(component + ";component/".Length);
        }
        else if (rooted && ownerAssembly is not null)
        {
            // An unqualified application pack path uses WPF's application resource
            // assembly, which a referenced dictionary does not identify.
            return false;
        }

        // Local pages and referenced BAML catalogs expose an MSBuild logical path.
        // Decode URI spaces once; other escapes can change path structure or identify a literal percent.
        value = value.Replace("%20", " ");
        if (value.IndexOf('%') >= 0) return false;

        var owner = ownerPath.Replace('\\', '/');
        int lastSeparator = owner.LastIndexOf('/');
        var segments = !rooted && lastSeparator >= 0
            ? owner.Substring(0, lastSeparator).Split('/').ToList()
            : new List<string>();
        foreach (var segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) return false;
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        path = string.Join("/", segments);
        return path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryResolveComponentAssembly(string segment, out string? assembly)
    {
        assembly = null;
        var parts = segment.Split(';');
        var name = parts[0].Replace("%20", " ");
        if (name.Length == 0 || name.IndexOfAny(new[] { '/', '%' }) >= 0 || parts.Length > 3) return false;

        bool local = string.Equals(name, context.Compilation.AssemblyName, StringComparison.OrdinalIgnoreCase);
        assembly = local ? null : name;
        // Relative paths already have an owner. An explicit component name asks WPF
        // to resolve a neutral assembly even when it names the compiling project.
        if (parts.Length == 1) return !local || string.IsNullOrEmpty(context.Compilation.Assembly.Identity.CultureName);

        var matches = context.Compilation.SourceModule.ReferencedAssemblySymbols
            .Where(reference => string.Equals(reference.Name, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (local ? matches.Length != 0 : matches.Length != 1) return false;
        var identity = (local ? context.Compilation.Assembly : matches[0]).Identity;
        // Pack component URIs request the neutral assembly, even for localized resource dictionaries.
        if (!string.IsNullOrEmpty(identity.CultureName)) return false;

        bool hasVersion = false, hasToken = false;
        foreach (var qualifier in parts.Skip(1))
        {
            if (qualifier.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                if (hasVersion || !Version.TryParse(qualifier.Substring(1), out var version) || !identity.Version.Equals(version))
                    return false;
                hasVersion = true;
            }
            else
            {
                if (hasToken || identity.PublicKeyToken.IsDefaultOrEmpty || !string.Equals(qualifier,
                    BitConverter.ToString(identity.PublicKeyToken.ToArray()).Replace("-", ""), StringComparison.OrdinalIgnoreCase))
                    return false;
                hasToken = true;
            }
        }
        return true;
    }

    private bool IsResources(XamlObjectNode node, INamedTypeSymbol? type, string name, string xmlNamespace,
        ImmutableDictionary<string, string>? namespaces)
    {
        var scoped = context.WithXmlNamespaces(namespaces ?? node.XmlNamespaces);
        return WpfSemanticBinder.IsResourcesProperty(name, xmlNamespace, node.XmlNamespace, type, scoped) ||
            WpfNativeStyleScope.IsStyleProperty(name, xmlNamespace, node, type, scoped, "Resources") ||
            WpfNativeDictionaryTypeScopes.IsTemplateResources(name, xmlNamespace, node.XmlNamespace, type, scoped) ||
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace,
                type, scoped, "System.Windows", "Application", "Resources");
    }

    private bool IsDictionaryProperty(XamlObjectNode node, INamedTypeSymbol? type, string name, string xmlNamespace,
        ImmutableDictionary<string, string>? namespaces, string member) =>
        WpfNativeMarkupRewriter.IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, type,
            context.WithXmlNamespaces(namespaces), "System.Windows", "ResourceDictionary", member, respectExplicitOwner: true);

    private bool IsResourceDictionary(XamlObjectNode node) => GetDictionaryKind(ResolveType(node)) == DictionaryKind.Stock;

    internal DictionaryKind GetDictionaryKind(INamedTypeSymbol? type)
    {
        if (type is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", context.Compilation, out var expected) ||
            expected is null)
            return DictionaryKind.None;
        if (SymbolEqualityComparer.Default.Equals(type, expected)) return DictionaryKind.Stock;
        return TypeMemberFinder.IsSameOrDerivedFrom(type, expected) ? DictionaryKind.Custom : DictionaryKind.None;
    }

    private bool IsMarkupExtensionType(INamedTypeSymbol type) =>
        WpfKnownTypeResolver.TryResolve("System.Windows.Markup", "MarkupExtension", context.Compilation, out var expected) &&
        expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);

    internal enum DictionaryKind { None, Stock, Custom }
    private bool IsApplication(XamlObjectNode node) => IsWpfType(node, "Application");

    private bool IsWpfType(XamlObjectNode node, string name) => IsWpfType(ResolveType(node), name);

    private bool IsWpfType(INamedTypeSymbol? type, string name, string typeNamespace = "System.Windows") =>
        type is not null && WpfKnownTypeResolver.TryResolve(typeNamespace, name, context.Compilation, out var expected) &&
        SymbolEqualityComparer.Default.Equals(type, expected);

    internal INamedTypeSymbol? ResolveType(XamlObjectNode node, string? assemblyName = null)
    {
        node = WpfNativeCompactStyles.NormalizeOwner(node, CompactStyles?.ImplicitProperties == true);
        var namespaces = node.XmlNamespaces;
        if (assemblyName is not null && namespaces is not null)
            namespaces = namespaces.ToImmutableDictionary(pair => pair.Key, pair => Qualify(pair.Value), namespaces.KeyComparer);
        return TypeResolver.ResolveTypeSymbol(Qualify(node.XmlNamespace), node.XmlTypeName, node.TypeArguments,
            context.WithXmlNamespaces(namespaces));

        string Qualify(string uri)
        {
            if (assemblyName is null || !uri.StartsWith("clr-namespace:", StringComparison.Ordinal)) return uri;
            if (uri.IndexOf(';') < 0) return uri + ";assembly=" + assemblyName;
            return uri.EndsWith(";assembly=", StringComparison.OrdinalIgnoreCase) ? uri + assemblyName : uri;
        }
    }

    private static bool IsBefore(XamlObjectNode node, XamlObjectNode? before) =>
        before is null || node.Line < before.Line || node.Line == before.Line && node.Column < before.Column;

    private void IndexParents(XamlObjectNode node)
    {
        foreach (var child in node.ChildObjects.Concat(node.ConstructorArguments))
        {
            parents[child] = (node, null);
            IndexParents(child);
        }
        foreach (var property in node.PropertyElements)
            foreach (var child in property.ObjectValues)
            {
                parents[child] = (node, property);
                IndexParents(child);
            }
    }

    private enum DictionaryPart { All, Primary, Merges }

    private readonly record struct TemplateSetterTarget(INamedTypeSymbol ControlType,
        WpfNativeStyleScope Scope, ImmutableArray<XamlObjectNode> Setters);

    private enum TargetKind { Property, Style, BasedOn, ControlTemplate }

    private enum LookupState { Missing, Found, Unknown, CacheDependentNull }

    private readonly record struct Lookup(LookupState State, XamlObjectNode? Entry, string? AssemblyName = null,
        XamlDocumentModel? Application = null, bool StableNull = false)
    {
        internal static Lookup Missing => new(LookupState.Missing, null);
        internal static Lookup Unknown => new(LookupState.Unknown, null);
        internal static Lookup CacheDependentNull => new(LookupState.CacheDependentNull, null);
    }
}
