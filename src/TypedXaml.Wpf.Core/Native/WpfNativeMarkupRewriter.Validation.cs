using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal static bool OwnsSummaryItems(string property) => property.Substring(property.LastIndexOf('.') + 1) is
        "Items" or "ItemsSource" or "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath" or "ItemStringFormat";

    internal void ValidateGuardSelection(XamlObjectNode node, INamedTypeSymbol grid, INamedTypeSymbol? rowType, BindingContext context)
    {
        const string controls = WpfNativeImplicitProperties.ControlsNamespace;
        var guard = node.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Form.GuardSelection", XmlNamespace: controls });
        var guarded = guard is null
            ? node.PropertyElements.Any(p => p is { PropertyName: "Form.GuardSelection", XmlNamespace: controls } &&
                p.ObjectValues.Any(v => v is not { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Null" }))
            : !parser.TryParseMarkupExtension(guard.Value.Trim(), out var marker) ||
                WpfMarkupExtensionSemantics.Classify(marker.Name, context) != XamlMarkupExtensionKind.Null;
        var key = node.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Form.SelectionKeyPath", XmlNamespace: controls });
        if (key is not null) CheckKey(key.Value, key.Line, key.Column);
        foreach (var property in node.PropertyElements)
            if (property is { PropertyName: "Form.SelectionKeyPath", XmlNamespace: controls })
                CheckKey(property.ObjectValues.IsEmpty ? property.TextContent : null, property.Line, property.Column);
        if (!guarded) return;

        void CheckKey(string? value, int line, int column)
        {
            if (!guarded)
            {
                Report(context, line, column, "Form.SelectionKeyPath requires Form.GuardSelection on the same DataGrid.");
                return;
            }
            const string requirement = "Form.SelectionKeyPath needs a literal path of readable public properties ending in a string or value type.";
            ITypeSymbol? current = rowType;
            foreach (var name in (value?.Trim() ?? "").Split('.'))
            {
                if (!SyntaxFacts.IsValidIdentifier(name) || name.StartsWith("@", StringComparison.Ordinal))
                {
                    Report(context, line, column, requirement);
                    return;
                }
                if (current is null) continue; // A runtime ItemsSource has no static row contract.
                if (WpfExpressionPaths.UnwrapNullable(current) is not INamedTypeSymbol receiver ||
                    TypeMemberFinder.FindProperty(receiver, name) is not { CanBeReferencedByName: true } member ||
                    !WpfCompiledBinding.IsSupportedPathProperty(member, allowSetterOnly: false) ||
                    !WpfCompiledBinding.HasUnambiguousPropertyIdentity(receiver, member))
                {
                    Report(context, line, column, $"{requirement} Cannot read '{name}' on '{current.ToDisplayString()}'.");
                    return;
                }
                current = member.Type;
            }
            if (current is { IsValueType: false } && current.SpecialType != SpecialType.System_String)
                Report(context, line, column, requirement);
            else if (current is not null && rowType is not null && value is not null)
                PrepareSelectionKey(node, rowType, value.Trim(), current, context);
        }

        // A style or a binding can supply these values at run time. Only reject explicit
        // contradictions on a stock DataGrid. The Controls package checks the live state.
        const string message = "Form.GuardSelection needs a SelectedItem binding with Mode=TwoWay and UpdateSourceTrigger=Explicit so the draft is protected before selection changes.";
        bool IsSelectorMember(string name, string ns, string member) => IsCanonicalProperty(name, ns, node.XmlNamespace, grid, context,
            "System.Windows.Controls.Primitives", "Selector", member, respectExplicitOwner: true);
        static bool Matches(string? value, string expected)
        {
            if (value == null) return false;
            var token = XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
            return token.StartsWith("{", StringComparison.Ordinal) || token.Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        void CheckOption(string name, string ns, string value, int line, int column)
        {
            var member = name.Substring(name.LastIndexOf('.') + 1);
            var required = member switch
            {
                "IsReadOnly" => "True",
                "SelectionMode" => "Single",
                "SelectionUnit" => "FullRow",
                "IsSynchronizedWithCurrentItem" => "False",
                _ => null
            };
            if (required == null || Matches(value, required)) return;
            if (member == "IsSynchronizedWithCurrentItem" ? IsSelectorMember(name, ns, member) :
                WpfDataGridRowType.IsGridMember(name, ns, node.XmlNamespace, grid, member, context))
                Report(context, line, column, $"Form.GuardSelection needs {member}=\"{required}\".");
        }
        foreach (var option in node.PropertyAssignments)
        {
            var value = option.Value.Trim();
            if (IsSelectorMember(option.PropertyName, option.XmlNamespace, "SelectedItem"))
            {
                // Typed explicit selection also lowers to a WPF Binding. Its source is
                // updated by the guard, never by the direct SelectionChanged handler.
                if (!parser.TryParseMarkupExtension(value, out var binding) ||
                    WpfMarkupExtensionSemantics.Classify(binding.Name, context) != XamlMarkupExtensionKind.Binding &&
                    !WpfCompiledBinding.IsDirectMarker(value, context)) continue;
                binding.NamedArguments.TryGetValue("Mode", out var mode);
                binding.NamedArguments.TryGetValue("UpdateSourceTrigger", out var trigger);
                if (Matches(mode, "TwoWay") && Matches(trigger, "Explicit")) continue;
                Report(context, option.Line, option.Column, message);
                continue;
            }
            CheckOption(option.PropertyName, option.XmlNamespace, value, option.Line, option.Column);
        }
        foreach (var property in node.PropertyElements)
        {
            if (property.ObjectValues.Length == 0 && property.TextContent is { } literal)
                CheckOption(property.PropertyName, property.XmlNamespace, literal, property.Line, property.Column);
            if (!IsSelectorMember(property.PropertyName, property.XmlNamespace, "SelectedItem") || property.ObjectValues.Length != 1) continue;
            var binding = property.ObjectValues[0];
            var type = TypeResolver.ResolveTypeSymbol(binding.XmlNamespace, binding.XmlTypeName, binding.TypeArguments,
                context.WithXmlNamespaces(binding.XmlNamespaces));
            if (type?.Name is not ("Binding" or "MultiBinding" or "PriorityBinding") ||
                !WpfKnownTypeResolver.TryResolve("System.Windows.Data", type.Name, context.Compilation, out var stock) ||
                !SymbolEqualityComparer.Default.Equals(type, stock)) continue;
            if (type.Name == "Binding")
            {
                bool Has(string name, string expected)
                {
                    var attribute = binding.PropertyAssignments.FirstOrDefault(a => a.XmlNamespace.Length == 0 && a.PropertyName == name);
                    if (attribute != null) return Matches(attribute.Value, expected);
                    var element = binding.PropertyElements.FirstOrDefault(p =>
                        IsCanonicalProperty(p.PropertyName, p.XmlNamespace, binding.XmlNamespace, type,
                            context.WithXmlNamespaces(p.XmlNamespaces), "System.Windows.Data", "Binding", name, respectExplicitOwner: true));
                    return element is { ObjectValues.Length: > 0 } || Matches(element?.TextContent, expected);
                }
                if (Has("Mode", "TwoWay") && Has("UpdateSourceTrigger", "Explicit")) continue;
            }
            Report(context, binding.Line, binding.Column, message);
        }
    }

    private System.Text.StringBuilder? selectionKeyMatchers;
    private int selectionKeyCount;

    // Save-and-switch proves uniqueness before and after the write. Compare without boxing
    // every row's key, but leave hidden members, late-bound rows and old Controls on ReadKey.
    private void PrepareSelectionKey(XamlObjectNode node, INamedTypeSymbol row, string path,
        ITypeSymbol key, BindingContext context)
    {
        static bool Obsolete(ISymbol symbol) =>
            symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
        static bool Nameable(ITypeSymbol type)
        {
            for (var current = type as INamedTypeSymbol; current != null; current = current.ContainingType)
                if (!current.CanBeReferencedByName || current.IsFileLocal || current.IsGenericType || Obsolete(current))
                    return false;
            return true;
        }

        if (IsDesignerPreview || string.IsNullOrEmpty(context.Document.ClassFullName) ||
            path.IndexOf('.') >= 0 || row.TypeKind != TypeKind.Class || row.IsAbstract ||
            !Nameable(row) || !context.Compilation.IsSymbolAccessibleWithin(row, context.Compilation.Assembly) ||
            !elements.TryGetValue((node.Line, node.Column), out var nodes) || nodes.Length != 1) return;
        var form = context.Compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls.Form");
        if (form?.ContainingAssembly.Name != "TypedXaml.Wpf.Controls" ||
            form.GetMembers("SelectionKeyMatcherProperty").IsEmpty) return;
        // Arbitrary structs may give IEquatable<T> and object.Equals different semantics.
        if (key.SpecialType is not (SpecialType.System_String or SpecialType.System_Boolean or
                SpecialType.System_Char or SpecialType.System_DateTime) && !WpfCompiledBinding.IsNumericColumn(key) &&
            key.TypeKind != TypeKind.Enum && key.ToDisplayString() is not
                ("System.Guid" or "System.DateOnly" or "System.DateTimeOffset" or "System.TimeOnly" or "System.TimeSpan")) return;
        if (!Nameable(key) || !context.Compilation.IsSymbolAccessibleWithin(key, context.Compilation.Assembly) ||
            !WpfNativeDirectBindingPlanner.TryResolveSteps(row, path, context.Compilation, out var steps) ||
            Obsolete(steps[0].Property) || Obsolete(steps[0].Property.GetMethod!)) return;
        var grid = nodes[0];
        var attribute = XName.Get("Form.SelectionKeyMatcher", WpfNativeImplicitProperties.ControlsNamespace);
        if (grid.Attribute(attribute) is not null || grid.Element(attribute) is not null) return;
        var prefix = Qualify("clr-namespace:" + context.Document.ClassNamespace);
        var x = grid.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml) ?? Qualify(WpfXmlNamespaces.Xaml);
        var name = "__WXSG_SelectionKey_" + WpfNativeBindingCompiler.Identity(context.Document) + "_" +
            (selectionKeyCount++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var rowName = row.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var keyName = key.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        grid.SetAttributeValue(attribute, "{" + x + ":Static " + prefix + ":" + name + ".Match}");
        (selectionKeyMatchers ??= new()).AppendLine($$"""
            public static class {{name}}
            {
                public static global::System.Func<string, object, object, bool?> Match { get; } = Compare;
                private static bool? Compare(string path, object row, object key)
                {
                    if (path != {{CodeGenUtilities.EscapeStringLiteral(path)}} || row.GetType() != typeof({{rowName}}) ||
                        !(key is {{keyName}} value)) return null;
                    return global::System.Collections.Generic.EqualityComparer<{{keyName}}>.Default.Equals(
                        value, (({{rowName}})row).{{CodeGenUtilities.EscapeIdentifier(path)}});
                }
            }
            """);
    }

    private void RewriteFormNavigation(XamlObjectNode node, XamlPropertyAssignment assignment, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        void Fail(string reason) => Report(context, assignment.Line, assignment.Column, "tx:" + assignment.PropertyName + " " + reason);
        var name = assignment.Value.Trim();
        var summary = assignment.PropertyName == "Form.ValidationSummary";
        bool IsControlsForm(Microsoft.CodeAnalysis.INamedTypeSymbol type) =>
            !summary && type.Name == "Form" && type.ContainingAssembly.Name == "TypedXaml.Wpf.Controls" &&
            type.ToDisplayString() == "TypedXaml.Wpf.Controls.Form";
        if (context.NativePathQuery is { ProbeMember: { } marker } query && name == marker &&
            context.NativeElementNames is { } scope)
        {
            foreach (var candidate in scope.Names)
                if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                    SyntaxFacts.IsValidIdentifier(candidate) &&
                    WpfElementSource.Resolve(candidate, context, out _) is { } control &&
                    (WpfExpressionBinding.IsFormContainer(control, context.Compilation) || IsControlsForm(control)))
                    query.Members!.Add(candidate);
            return;
        }

        if (!SyntaxFacts.IsValidIdentifier(name) || WpfElementSource.Resolve(name, context, out _) is not { } form ||
            !(WpfExpressionBinding.IsFormContainer(form, context.Compilation) || IsControlsForm(form)))
        {
            Fail(summary ? "requires the name of a Panel, Border or GroupBox in the same page." :
                "requires the name of a Panel, Border, GroupBox or TypedXaml.Wpf.Controls.Form in the same page.");
            return;
        }

        if (IsControlsForm(form)) behaviors |= WpfControlBehavior.ControlsFormFocus;
        if (summary && (node.ChildObjects.Length != 0 || !string.IsNullOrWhiteSpace(node.TextContent) ||
            node.PropertyAssignments.Any(p => OwnsSummaryItems(p.PropertyName)) || node.PropertyElements.Any(p => OwnsSummaryItems(p.PropertyName))))
        {
            Fail("provides its own buttons. Omit items, ItemsSource and item templates or display settings.");
            return;
        }

        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        var property = summary ? "ValidationSummary" : "FocusFirstError";
        behaviors |= summary ? WpfControlBehavior.ValidationSummary : WpfControlBehavior.FocusFirstError;
        QueuePropertyAttribute(assignment, context, XName.Get(behaviorOwner + "." + property, "clr-namespace:" + context.Document.ClassNamespace));
        if (!summary) return;

        // Use the same inherited validation scope as HasError(form), even if the
        // summary is the only consumer. No routed Validation.Error opt-in is needed.
        var expression = FormValidationBindingEmitter.HelperName + ".Create(" + CodeGenUtilities.EscapeStringLiteral(name) +
            ", false, false, global::System.Windows.DependencyProperty.UnsetValue)";
        bindings.Add(new ResolvedPropertyAssignment(property, expression, null, null, assignment.Line, assignment.Column,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: WpfCompiledBinding.BindingKind)));
    }
}
