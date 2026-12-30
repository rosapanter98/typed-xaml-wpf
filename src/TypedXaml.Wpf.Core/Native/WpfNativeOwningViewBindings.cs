using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Admits explicit lexical-root bindings in a Native UserControl's eager namescope.</summary>
internal sealed class WpfNativeOwningViewBindings(BindingContext pageContext, bool genericChildren = false)
{
    private const string ScopeRequirement =
        "tx:Control requires a direct writable dependency property on a child in a class-backed Native UserControl's own eager namescope.";
    private static readonly MarkupExpressionParser Parser = new();
    private readonly HashSet<(int Line, int Column)> locations = new();
    private HashSet<XamlObjectNode>? eagerElements;

    internal sealed record Source(INamedTypeSymbol Receiver, IPropertySymbol Property, IFieldSymbol Field, bool IsWritable);

    internal bool HasBindings => locations.Count > 0;

    internal bool UsesOwningViewSource(int line, int column) => locations.Contains((line, column));

    internal static bool IsObject(XamlObjectNode node) =>
        node.XmlTypeName == "Control" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace);

    internal bool TryBind(XamlObjectNode node, INamedTypeSymbol? targetType, XamlPropertyAssignment assignment,
        BindingContext context, bool supportedScope, out ResolvedPropertyAssignment? binding)
    {
        binding = null;
        if (assignment.Value.IndexOf(":Control", StringComparison.Ordinal) < 0 ||
            !Parser.TryParseMarkupExtension(assignment.Value.Trim(), out var markup))
            return false;
        if (!IsMarker(markup, context))
        {
            if (!ContainsControl(markup, context)) return false;
            Report(context, assignment, "Use tx:Control directly on a writable dependency-property attribute.");
            return true;
        }

        var root = ResolveRoot();
        if (!supportedScope || targetType is null || root is null ||
            !IsEagerElement(node) ||
            !WpfNativeBindingCompiler.TryResolveTarget(node, targetType, assignment.PropertyName, assignment.XmlNamespace,
                context, out var targetOwner, out var targetProperty, out var targetValueType, out var attached, out _))
        {
            Report(context, assignment, ScopeRequirement);
            return true;
        }

        if (markup.NamedArguments.Keys.Any(name => name is "Source" or "ElementName" or "RelativeSource" or "BindBack"))
        {
            Report(context, assignment, "tx:Control already supplies the owning view as the source. Source, ElementName, RelativeSource and BindBack are unsupported.");
            return true;
        }

        var source = ResolveSource(root, markup, context, out var error);
        if (source is null)
        {
            Report(context, assignment, error!);
            return true;
        }

        WpfCompiledBinding.BindOwningView(markup, assignment, targetOwner!, targetProperty, attached, targetType,
            context, source, out var expression, out var bindingKind);
        var ownerName = targetOwner!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        binding = new ResolvedPropertyAssignment(
            PropertyName: targetProperty, ValueExpression: expression, ClrPropertyOwnerTypeName: ownerName,
            ClrPropertyTypeName: targetValueType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Line: assignment.Line, Column: assignment.Column, Condition: assignment.Condition,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: ownerName,
                PropertyFieldName: null, BindingKind: bindingKind));
        locations.Add((assignment.Line, assignment.Column));
        return true;
    }

    private INamedTypeSymbol? ResolveRoot()
    {
        if (pageContext.Document.ClassFullName is not { } fullName ||
            pageContext.Compilation.GetTypeByMetadataName(fullName) is not { TypeKind: TypeKind.Class } root ||
            !WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "UserControl", pageContext.Compilation, out var userControl) ||
            userControl is null || !TypeMemberFinder.IsSameOrDerivedFrom(root, userControl))
            return null;
        return root;
    }

    private bool IsEagerElement(XamlObjectNode node)
    {
        eagerElements ??= CollectEagerElements();
        return eagerElements.Contains(node);
    }

    private HashSet<XamlObjectNode> CollectEagerElements()
    {
        var elements = new HashSet<XamlObjectNode>();
        var compilation = pageContext.Compilation;
        var elementType = Known("System.Windows", "FrameworkElement");
        var contentElementType = Known("System.Windows", "FrameworkContentElement");
        var userControl = Known("System.Windows.Controls", "UserControl");
        var popup = Known("System.Windows.Controls.Primitives", "Popup");
        var menu = Known("System.Windows.Controls", "ContextMenu");
        var tooltip = Known("System.Windows.Controls", "ToolTip");

        WpfElementSource.VisitPageScope(pageContext, (node, type, _, conditional) =>
        {
            if (ReferenceEquals(node, pageContext.Document.RootObject)) return true;
            if (conditional || node.Key is not null || node.FactoryMethod is not null || !node.ConstructorArguments.IsDefaultOrEmpty ||
                IsDerived(type, popup) || IsDerived(type, menu) || IsDerived(type, tooltip))
                return false;
            if (IsDerived(type, elementType) || IsDerived(type, contentElementType))
                elements.Add(node);
            // Attributes on a nested control belong to this file, but its
            // content is not part of the owning view's admitted scope.
            return !IsDerived(type, userControl);
        }, genericChildren);
        return elements;

        INamedTypeSymbol? Known(string nameSpace, string name) =>
            WpfKnownTypeResolver.TryResolve(nameSpace, name, compilation, out var type) ? type : null;
    }

    private static bool IsDerived(INamedTypeSymbol? type, INamedTypeSymbol? expected) =>
        type is not null && expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);

    private static Source? ResolveSource(INamedTypeSymbol root, MarkupExtensionInfo markup, BindingContext context, out string? error)
    {
        var hasPath = markup.NamedArguments.TryGetValue("Path", out var namedPath);
        if (markup.PositionalArguments.Length > 1 || hasPath && markup.PositionalArguments.Length > 0)
        {
            error = "Specify one owning-view dependency property as a positional argument or Path.";
            return null;
        }

        var path = hasPath ? namedPath! : markup.PositionalArguments.FirstOrDefault() ?? "";
        if (!WpfCompiledBinding.TryParsePath(XamlQuotedValueSemantics.TrimAndUnquote(path).Trim(), out var names) ||
            names.Length != 1)
        {
            error = "tx:Control requires one statically known dependency property on the owning view.";
            return null;
        }

        var property = TypeMemberFinder.FindProperty(root, names[0]);
        if (property is null || !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) ||
            WpfExplicitBindingSource.FindDependencyProperty(root, property, context.Compilation, out var registration) is not { } field ||
            registration is null || !SymbolEqualityComparer.Default.Equals(registration.ValueType, property.Type) ||
            !context.Compilation.IsSymbolAccessibleWithin(field, root))
        {
            error = "Path '" + names[0] + "' must be a proven readable WPF dependency property on the owning view '" +
                root.ToDisplayString() + "'.";
            return null;
        }

        error = null;
        // Source-owned registrations expose exact read-only state. For stock
        // framework metadata, the accessible published setter is the write proof.
        var isWritable = registration.IsReadOnly is { } readOnly
            ? !readOnly : property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };
        return new Source(root, property, field, isWritable);
    }

    private static bool IsMarker(MarkupExtensionInfo markup, BindingContext context) =>
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var name) &&
        name == "Control" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    private static bool ContainsControl(MarkupExtensionInfo markup, BindingContext context)
    {
        if (IsMarker(markup, context)) return true;
        foreach (var argument in markup.Arguments)
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            if (raw.IndexOf(":Control", StringComparison.Ordinal) >= 0 && !XamlQuotedValueSemantics.IsWrapped(raw) &&
                !raw.StartsWith("{}", StringComparison.Ordinal) && Parser.TryParseMarkupExtension(raw, out var nested) &&
                ContainsControl(nested, context))
                return true;
        }
        return false;
    }

    private static void Report(BindingContext context, XamlPropertyAssignment assignment, string message)
    {
        var diagnostic = WpfCompiledBinding.Report(context, assignment.Line, assignment.Column, message);
        if (assignment.Value.Length != 0)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, new TextSpan(0, assignment.Value.Length));
    }
}
