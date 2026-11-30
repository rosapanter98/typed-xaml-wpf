using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.MiniLanguageParsing.Bindings;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Checks statically known native paths without rewriting their runtime binding.</summary>
internal static class WpfBindingPathValidator
{
    internal const string DiagnosticId = "WXSG0210";
    private static readonly MarkupExpressionParser MarkupParser = new();

    public static ImmutableArray<DiagnosticInfo> ValidateDocument(XamlDocumentModel document, Compilation compilation, CancellationToken cancellationToken)
    {
        if (!document.IsValid || !document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: false);
    }

    public static ImmutableArray<DiagnosticInfo> ValidateNativeDocument(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (!document.IsValid || !document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: false, nativeRowTypes: true);
    }
    public static ImmutableArray<DiagnosticInfo> ValidateResourceDictionary(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (!document.IsValid || document.IsClassBacked) return ImmutableArray<DiagnosticInfo>.Empty;
        return ValidateCore(document, compilation, cancellationToken, resourceDictionary: true);
    }

    private static ImmutableArray<DiagnosticInfo> ValidateCore(XamlDocumentModel document, Compilation compilation,
        CancellationToken cancellationToken, bool resourceDictionary, bool nativeRowTypes = false)
    {
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            diagnostics, false, false, false);
        if (resourceDictionary)
        {
            var root = document.RootObject;
            var rootType = TypeResolver.ResolveTypeSymbol(root.XmlNamespace, root.XmlTypeName, root.TypeArguments,
                context.WithXmlNamespaces(root.XmlNamespaces));
            if (!WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", compilation, out var dictionaryType) ||
                dictionaryType is null || !SymbolEqualityComparer.Default.Equals(rootType, dictionaryType))
                return ImmutableArray<DiagnosticInfo>.Empty;
        }
        var allowedDeclarations = resourceDictionary
            ? WpfNativeDictionaryTypeScopes.CollectAllowedDeclarations(document, context, cancellationToken) : null;
        Walk(document.RootObject, context);
        return diagnostics.Where(diagnostic => diagnostic.Id == DiagnosticId).ToImmutableArray();

        void Walk(XamlObjectNode node, BindingContext parent, INamedTypeSymbol? columnRowType = null, WpfNativeStyleScope? styleScope = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, parent.WithXmlNamespaces(node.XmlNamespaces));
            // Unsupported scope annotations are diagnosed by native preparation.
            // This entry point must never open such scopes on its own.
            if (resourceDictionary && !string.IsNullOrWhiteSpace(node.DataType) &&
                !allowedDeclarations!.Contains(node)) return;

            // These objects receive an eventual target/row context, not the lexical view model.
            if (IsA(type, "System.Windows.Style") || IsA(type, "System.Windows.ResourceDictionary") ||
                (nativeRowTypes ? WpfDataGridRowType.IsDataGridColumn(type, parent) : IsA(type, "System.Windows.Controls.DataGridColumn")) ||
                (resourceDictionary || nativeRowTypes) && IsA(type, "System.Windows.FrameworkTemplate"))
                parent = parent.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            var scope = WpfSemanticBinder.ResolveObjectScope(node, parent);
            var current = scope.Context;
            // A classless ControlTemplate annotation applies to its triggers.
            var controlTriggerType = resourceDictionary && node.DataType is not null &&
                WpfNativeDictionaryTypeScopes.IsControlTemplate(type, current) ? current.DataType : null;
            if (controlTriggerType is not null)
                current = current.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
            var ownStyleScope = WpfNativeStyleScope.Create(node, type, current, normalizedObjectTarget: null);
            if (ownStyleScope is not null) styleScope = ownStyleScope;
            else if (IsA(type, "System.Windows.ResourceDictionary") || IsA(type, "System.Windows.FrameworkTemplate")) styleScope = null;
            // A Style's contract describes the eventual target context. A binding
            // that sets canonical DataContext instead reads the framework parent.
            // Explicit local Setter/Binding annotations remain authoritative.
            var setterValueContext = string.IsNullOrWhiteSpace(node.DataType) &&
                WpfNativeStyleScope.IsSetterProperty("Value", string.Empty, node, type, current, "Value") &&
                WpfNativeStyleScope.UsesInheritedDataContext(node, type, current, styleScope) is not false
                ? current.WithDataType(null, MissingDataTypeReason.ScopeBoundary) : current;
            var declaredRowType = nativeRowTypes
                ? WpfDataGridRowType.ResolveDeclaredType(node, type, current, reportDiagnostics: false) : null;
            // A column annotation is authoritative, including an explicit empty
            // annotation that preserves the existing untyped boundary.
            var useColumnHint = nativeRowTypes && columnRowType is not null && node.DataType is null &&
                WpfDataGridRowType.IsDataGridColumn(type, current);
            if (IsA(type, "System.Windows.Data.Binding"))
            {
                if (!node.PropertyAssignments.Any(assignment => HasExplicitSource(LocalProperty(assignment.PropertyName))) &&
                    !node.PropertyElements.Any(property => HasExplicitSource(LocalProperty(property.PropertyName))))
                {
                    var path = node.PropertyAssignments.FirstOrDefault(assignment => LocalProperty(assignment.PropertyName) == "Path");
                    var mode = node.PropertyAssignments.FirstOrDefault(assignment => LocalProperty(assignment.PropertyName) == "Mode")?.Value ??
                        node.PropertyElements.FirstOrDefault(property => LocalProperty(property.PropertyName) == "Mode")?.TextContent;
                    var pathElement = node.PropertyElements.FirstOrDefault(property => LocalProperty(property.PropertyName) == "Path");
                    // Object-valued Path/Mode are dynamic and remain native.
                    if ((pathElement is null || pathElement.ObjectValues.IsEmpty) &&
                        !node.PropertyElements.Any(property => LocalProperty(property.PropertyName) == "Mode" && !property.ObjectValues.IsEmpty))
                        ValidatePath(path?.Value ?? pathElement?.TextContent ?? "", mode, current,
                            path?.Line ?? pathElement?.Line ?? node.Line, path?.Column ?? pathElement?.Column ?? node.Column);
                }
            }
            foreach (var assignment in node.PropertyAssignments)
            {
                if (nativeRowTypes && WpfDataGridRowType.IsDeclaration(assignment)) continue;
                var assignmentContext = WpfSemanticBinder.ResolvePropertyValueContext(assignment.PropertyName, assignment.XmlNamespace,
                    node.XmlNamespace, type, current, scope.InheritedContext);
                if (WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
                        node, type, current, "Value"))
                    assignmentContext = setterValueContext;
                if (useColumnHint && WpfDataGridRowType.IsRowBindingProperty(assignment.PropertyName, assignment.XmlNamespace,
                        node.XmlNamespace, type, current))
                    assignmentContext = current.WithDataType(columnRowType);
                ValidateMarkup(assignment.Value, assignmentContext, assignment.Line, assignment.Column);
            }
            foreach (var property in node.PropertyElements)
            {
                var valueContext = WpfSemanticBinder.ResolvePropertyValueContext(property.PropertyName, property.XmlNamespace,
                    node.XmlNamespace, type, current.WithXmlNamespaces(property.XmlNamespaces),
                    scope.InheritedContext.WithXmlNamespaces(property.XmlNamespaces));
                var nestedStyleScope = styleScope;
                if (WpfNativeStyleScope.IsSetterProperty(property.PropertyName, property.XmlNamespace,
                        node, type, current.WithXmlNamespaces(property.XmlNamespaces), "Value"))
                {
                    valueContext = setterValueContext;
                    nestedStyleScope = null;
                }
                if (WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, current) ||
                    WpfNativeStyleScope.IsStyleProperty(property.PropertyName,
                        property.XmlNamespace, node, type, current.WithXmlNamespaces(property.XmlNamespaces), "Resources"))
                {
                    valueContext = valueContext.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
                    nestedStyleScope = null;
                }
                valueContext = valueContext.WithXmlNamespaces(property.XmlNamespaces);
                if (controlTriggerType is not null && WpfNativeMarkupRewriter.IsCanonicalProperty(
                        property.PropertyName, property.XmlNamespace, node.XmlNamespace, type, valueContext,
                        "System.Windows.Controls", "ControlTemplate", "Triggers"))
                    valueContext = valueContext.WithDataType(controlTriggerType);
                if (useColumnHint && WpfDataGridRowType.IsRowBindingProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, valueContext))
                    valueContext = valueContext.WithDataType(columnRowType);
                var directColumnHint = declaredRowType is not null &&
                    WpfDataGridRowType.IsColumnsProperty(property, node.XmlNamespace, type,
                        current.WithXmlNamespaces(property.XmlNamespaces)) ? declaredRowType : null;
                foreach (var value in property.ObjectValues) Walk(value, valueContext, directColumnHint, nestedStyleScope);
            }
            foreach (var child in node.ConstructorArguments) Walk(child, current);
            foreach (var child in node.ChildObjects) Walk(child, current, styleScope: styleScope);
        }

        bool IsA(INamedTypeSymbol? type, string metadataName)
        {
            if (type is null) return false;
            INamedTypeSymbol? expected;
            if (resourceDictionary || nativeRowTypes)
            {
                if (metadataName == "System.Windows.Controls.DataGridColumn")
                {
                    // DataGridColumn is outside BAML's fixed known-type table.
                    // Anchor this boundary to the target PresentationFramework,
                    // rather than a source type with the same metadata name.
                    if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", compilation,
                            out var frameworkElement) || frameworkElement is null) return false;
                    var assembly = frameworkElement.ContainingAssembly;
                    expected = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
                }
                else
                {
                    var separator = metadataName.LastIndexOf('.');
                    if (!WpfKnownTypeResolver.TryResolve(metadataName.Substring(0, separator),
                            metadataName.Substring(separator + 1), compilation, out expected)) return false;
                }
            }
            else expected = compilation.GetTypeByMetadataName(metadataName);
            return expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);
        }
    }

    private static string LocalProperty(string name)
        => XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out _, out var local) ? local : name;

    private static bool HasExplicitSource(string name) => name is "Source" or "RelativeSource" or "ElementName" or "XPath";

    private static void ValidateMarkup(string value, BindingContext context, int line, int column)
    {
        if (context.DataType is null || !MarkupParser.TryParseMarkupExtension(value, out var markup) ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding ||
            markup.NamedArguments.Keys.Any(HasExplicitSource)) return;
        var path = markup.PositionalArguments.Length > 0 ? markup.PositionalArguments[0] : "";
        // Path is assigned after construction. Malformed options retain their owning diagnostics.
        var hasNamedPath = false;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed || !string.Equals(argument.Name, "Path", StringComparison.OrdinalIgnoreCase)) continue;
            if (hasNamedPath || argument.Name != "Path") return;
            hasNamedPath = true;
            path = argument.Value;
        }
        markup.NamedArguments.TryGetValue("Mode", out var mode);
        ValidatePath(path, mode, context, line, column);
    }

    private static void ValidatePath(string path, string? mode, BindingContext context, int line, int column)
    {
        if (context.DataType is null) return;
        path = XamlQuotedValueSemantics.TrimAndUnquote(path).Trim();
        mode = mode is null ? "Default" : XamlQuotedValueSemantics.TrimAndUnquote(mode).Trim();
        if (mode is not ("Default" or "OneWay" or "OneTime" or "TwoWay" or "OneWayToSource")) return;
        if (!CompiledBindingPathParser.TryParse(path, out var segments, out var notCount, out _) || notCount != 0 || segments.IsEmpty ||
            segments.Any(segment => !segment.Indexers.IsEmpty || segment.CastTypeToken is not null || segment.IsMethodCall ||
                segment.AcceptsNull || segment.IsAttachedProperty || segment.StreamCount != 0) ||
            path != string.Join(".", segments.Select(segment => segment.MemberName))) return;
        ITypeSymbol source = context.DataType;
        for (var index = 0; index < segments.Length; index++)
        {
            if (IsRuntimeShaped(source)) return;
            var name = segments[index].MemberName;
            var property = TypeMemberFinder.FindProperty(source as INamedTypeSymbol, name);
            if (property?.IsStatic == true) return; // Native static-property semantics remain outside instance-path validation.
            var endpoint = index == segments.Length - 1;
            var reads = !endpoint || mode != "OneWayToSource";
            var writes = endpoint && mode is "TwoWay" or "OneWayToSource";
            string? error = null;
            if (property is null || property.IsIndexer)
                error = "'" + name + "' is not an instance property on '" + source.ToDisplayString() + "'.";
            else if (reads && property.GetMethod?.DeclaredAccessibility != Accessibility.Public)
                error = "Property '" + name + "' on '" + source.ToDisplayString() + "' requires a public getter.";
            else if (writes && (property.SetMethod?.DeclaredAccessibility != Accessibility.Public))
                error = "Property '" + name + "' on '" + source.ToDisplayString() + "' requires a public setter for " + mode + ".";
            if (error is not null)
            {
                context.Diagnostics.Add(new DiagnosticInfo(DiagnosticId, "Binding path '" + path + "': " + error,
                    context.Document.FilePath, line, column, true));
                return;
            }
            source = property!.Type;
        }
    }

    private static bool IsRuntimeShaped(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object || type.TypeKind is TypeKind.Dynamic or TypeKind.TypeParameter ||
            type is not INamedTypeSymbol named) return true;
        if (named.SpecialType == SpecialType.System_Nullable_T) return true;
        if (named.SpecialType == SpecialType.System_String) return false;
        for (var current = named; current is not null; current = current.BaseType)
            if (current.ToDisplayString() is "System.Windows.Data.DataSourceProvider" or "System.Windows.Data.CollectionViewSource" or "System.Windows.DependencyObject" ||
                current.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeDescriptionProviderAttribute"))
                return true;
        return new[] { named }.Concat(named.AllInterfaces).Any(candidate => candidate.ToDisplayString() is
            "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList" or
            "System.Collections.IEnumerable<System.Object>" or "System.ComponentModel.ICollectionView" or
            "System.ComponentModel.ITypedList" or "System.ComponentModel.ICustomTypeDescriptor" or
            "System.Reflection.ICustomTypeProvider" or "System.Dynamic.IDynamicMetaObjectProvider");
    }
}
