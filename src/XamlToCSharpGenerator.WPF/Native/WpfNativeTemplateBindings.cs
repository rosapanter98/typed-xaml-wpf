using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Checks bindings to the declared WPF owner of a ControlTemplate's visual body.</summary>
internal static class WpfNativeTemplateBindings
{
    private const string ScopeRequirement =
        "tx:TemplateBind requires a writable dependency property in the visual body of a ControlTemplate with a statically known TargetType.";
    private static readonly MarkupExpressionParser Parser = new();

    internal static bool IsObject(XamlObjectNode node) =>
        node.XmlTypeName == "TemplateBind" && WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace);

    internal static INamedTypeSymbol? ResolveParent(XamlObjectNode node, INamedTypeSymbol? template, BindingContext context)
    {
        if (template is null || node.FactoryMethod is not null || !node.ConstructorArguments.IsDefaultOrEmpty ||
            WpfNativeMarkupRewriter.ResolveTargetType(node, template, context, "System.Windows.Controls", "ControlTemplate")
                is not { TypeKind: TypeKind.Class } owner ||
            !(IsA(owner, context, "System.Windows.Controls", "Control") || IsA(owner, context, "System.Windows.Controls", "Page")) ||
            !context.Compilation.IsSymbolAccessibleWithin(owner, context.Compilation.Assembly))
            return null;
        for (var type = owner; type is not null; type = type.ContainingType)
            if (type.IsUnboundGenericType || type.TypeArguments.Any(argument => argument.TypeKind is TypeKind.Error or TypeKind.TypeParameter))
                return null;
        return owner;
    }

    internal static bool IsVisualElement(INamedTypeSymbol? type, BindingContext context) =>
        (IsA(type, context, "System.Windows", "FrameworkElement") || IsA(type, context, "System.Windows", "FrameworkContentElement")) &&
        !IsA(type, context, "System.Windows.Controls.Primitives", "Popup") &&
        !IsA(type, context, "System.Windows.Controls", "ContextMenu") &&
        !IsA(type, context, "System.Windows.Controls", "ToolTip");

    internal static bool IsContentProperty(XamlObjectNode node, INamedTypeSymbol? type, XamlPropertyElement property,
        BindingContext context)
    {
        if (type is null || property.Condition is not null ||
            TypeMemberFinder.FindContentPropertyName(type) is not { } contentName ||
            TypeMemberFinder.FindProperty(type, contentName) is not { IsStatic: false, IsIndexer: false } content)
            return false;

        if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(property.PropertyName, out var ownerName, out var member))
            return property.XmlNamespace.Length == 0 && property.PropertyName == contentName;
        if (member != contentName ||
            TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerName, property.XmlNamespace, node.XmlNamespace, context) is not { } owner ||
            !TypeMemberFinder.IsSameOrDerivedFrom(type, owner))
            return false;
        return SymbolEqualityComparer.Default.Equals(content, TypeMemberFinder.FindProperty(owner, member));
    }

    internal static bool TryBind(XamlObjectNode node, INamedTypeSymbol? targetType, XamlPropertyAssignment assignment,
        BindingContext context, INamedTypeSymbol? templateParentType, out ResolvedPropertyAssignment? binding)
    {
        binding = null;
        if (assignment.Value.IndexOf(":TemplateBind", StringComparison.Ordinal) < 0 ||
            !Parser.TryParseMarkupExtension(assignment.Value.Trim(), out var markup))
            return false;
        if (!IsMarker(markup, context))
        {
            if (!ContainsTemplateBind(markup, context)) return false;
            Report(context, assignment, "Use tx:TemplateBind directly on a writable dependency-property attribute.");
            return true;
        }
        if (templateParentType is null || targetType is null || assignment.Condition is not null ||
            !WpfNativeBindingCompiler.TryResolveTarget(node, targetType, assignment.PropertyName, assignment.XmlNamespace, context,
                out var targetOwner, out var propertyName, out var propertyType, out var attached, out _) ||
            !WpfCompiledBinding.HasWritableDependencyProperty(targetOwner!, propertyName, attached, context))
        {
            Report(context, assignment, ScopeRequirement);
            return true;
        }
        if (markup.NamedArguments.Keys.Any(name => name is "Source" or "ElementName" or "RelativeSource" or "BindBack"))
        {
            Report(context, assignment,
                "tx:TemplateBind supplies the templated parent as the source. Source, ElementName, RelativeSource and BindBack are unsupported.");
            return true;
        }

        var bindingContext = context.WithCompiledBindings();
        string expression;
        string? bindingKind = null;
        if (markup.NamedArguments.ContainsKey("Code"))
        {
            var valueType = WpfBindingLiteral.ResolveTargetType(targetOwner!, propertyName, context) ?? propertyType!;
            if (!WpfExpressionBinding.TryBindTemplateParent(assignment, valueType, bindingContext, templateParentType,
                    out expression, targetOwner, propertyName))
            {
                Report(context, assignment, "Use tx:TemplateBind Code with a supported read-only expression.");
                return true;
            }
        }
        else
            WpfCompiledBinding.BindTemplatedParent(markup, assignment, targetOwner!, propertyName, attached, targetType,
                bindingContext, templateParentType, out expression, out bindingKind);

        var ownerType = targetOwner!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        binding = new ResolvedPropertyAssignment(
            PropertyName: propertyName, ValueExpression: expression, ClrPropertyOwnerTypeName: ownerType,
            ClrPropertyTypeName: propertyType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            Line: assignment.Line, Column: assignment.Column, Condition: assignment.Condition,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: ownerType,
                PropertyFieldName: null, BindingKind: bindingKind));
        return true;
    }

    private static bool IsA(INamedTypeSymbol? type, BindingContext context, string nameSpace, string name) =>
        type is not null && WpfKnownTypeResolver.TryResolve(nameSpace, name, context.Compilation, out var expected) &&
        expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);

    private static bool IsMarker(MarkupExtensionInfo markup, BindingContext context) =>
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var prefix, out var name) &&
        name == "TemplateBind" && context.XmlNamespaces.TryGetValue(prefix, out var uri) && WpfXmlNamespaces.IsTypedXaml(uri);

    private static bool ContainsTemplateBind(MarkupExtensionInfo markup, BindingContext context)
    {
        if (IsMarker(markup, context)) return true;
        foreach (var argument in markup.Arguments)
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            if (raw.IndexOf(":TemplateBind", StringComparison.Ordinal) >= 0 && !XamlQuotedValueSemantics.IsWrapped(raw) &&
                !raw.StartsWith("{}", StringComparison.Ordinal) && Parser.TryParseMarkupExtension(raw, out var nested) &&
                ContainsTemplateBind(nested, context))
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
