using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Plans eligible OneWay/OneTime typed bindings for zero-boxing direct C# assignment.</summary>
internal sealed class WpfNativeDirectBindingPlanner
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;

    private readonly Dictionary<(int Line, int Column), XElement> elementsByLocation;
    private readonly Dictionary<(int Line, int Column), XAttribute> attributesByLocation;
    private readonly HashSet<string> usedNames = new(StringComparer.Ordinal);
    private readonly List<DirectEntry> entries = new();
    private int syntheticCounter;

    internal sealed record DirectStep(string PropertyName, ITypeSymbol PropertyType, bool IsValueType, bool Notifies);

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
        string? StringFormat,
        string? TargetNullValue,
        string? FallbackValue);

    internal bool HasEntries => entries.Count > 0;
    internal IReadOnlyList<DirectEntry> Entries => entries;

    internal WpfNativeDirectBindingPlanner(XElement root)
    {
        elementsByLocation = new Dictionary<(int, int), XElement>();
        attributesByLocation = new Dictionary<(int, int), XAttribute>();
        foreach (var element in root.DescendantsAndSelf())
        {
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
                var attrLoc = WpfBindingMigrationEdits.Position(attr);
                if (!attributesByLocation.ContainsKey(attrLoc))
                    attributesByLocation.Add(attrLoc, attr);
            }
        }
    }

    internal bool TryPlan(
        XamlObjectNode node,
        INamedTypeSymbol targetOwner,
        XamlPropertyAssignment assignment,
        BindingContext context,
        bool deferredScope)
    {
        if (deferredScope || !context.Document.IsClassBacked || context.DataType is not { } sourceType)
            return false;
        if (assignment.IsAttached || assignment.Condition is not null || assignment.XmlNamespace.Length != 0)
            return false;
        if (context.NativePathQuery is not null)
            return false;
        if (!elementsByLocation.TryGetValue((node.Line, node.Column), out var element) ||
            !attributesByLocation.TryGetValue((assignment.Line, assignment.Column), out var attribute))
            return false;
        // Root element cannot be referenced via an x:Name field on itself reliably; skip root attributes.
        if (element.Parent is null)
            return false;

        // Parse simple {tx:Bind Path[, Mode=OneWay|OneTime][, StringFormat=...][, TargetNullValue=...][, FallbackValue=...]}
        if (!TryParseDirectBind(assignment.Value, context, out var rawPath, out var mode, out var stringFormat, out var targetNull, out var fallback))
            return false;

        var targetProp = TypeMemberFinder.FindProperty(targetOwner, assignment.PropertyName);
        if (targetProp is null || targetProp.IsStatic || targetProp.SetMethod?.DeclaredAccessibility != Accessibility.Public)
            return false;

        // Determine effective mode: only OneWay or OneTime in M1 (TwoWay handled in M2).
        var effectiveMode = mode ?? context.NativeBindingDefaults.Mode;
        if (string.IsNullOrEmpty(effectiveMode))
        {
            // Stock WPF defaults: TextBox.Text, ToggleButton.IsChecked, Selector.SelectedItem, RangeBase.Value are TwoWay.
            if (IsDefaultTwoWayProperty(targetOwner, targetProp.Name))
                return false;
            effectiveMode = "OneWay";
        }
        if (effectiveMode is not ("OneWay" or "OneTime"))
            return false;

        // Resolve path segments against SourceType via Roslyn (no indexers/casts/methods in M1).
        if (!TryResolveSteps(sourceType, rawPath, context.Compilation, out var steps))
            return false;

        var leafType = steps[steps.Length - 1].PropertyType;
        if (!IsDirectlyAssignable(leafType, targetProp.Type, context.Compilation))
            return false;

        var elementName = EnsureElementName(element);
        entries.Add(new DirectEntry(
            element,
            attribute,
            elementName,
            targetOwner,
            targetProp.Name,
            targetProp.Type,
            sourceType,
            steps,
            OneTime: effectiveMode == "OneTime",
            StringFormat: stringFormat,
            TargetNullValue: targetNull,
            FallbackValue: fallback));
        return true;
    }

    internal void Apply(XElement root, string localPrefix, string binderClassName)
    {
        if (entries.Count == 0) return;
        foreach (var entry in entries)
            entry.Attribute.Remove();

        var attachNs = root.GetNamespaceOfPrefix(localPrefix);
        if (attachNs is not null)
            root.SetAttributeValue(attachNs + (binderClassName + ".Attach"), "True");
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

    private static bool TryParseDirectBind(
        string raw,
        BindingContext context,
        out string path,
        out string? mode,
        out string? stringFormat,
        out string? targetNull,
        out string? fallback)
    {
        path = string.Empty;
        mode = null;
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
        var parts = SplitTopLevelArgs(argsText);
        if (parts.Count == 0) return false;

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
            var val = Unquote(part.Substring(eq + 1).Trim());
            switch (key)
            {
                case "Path":
                    if (path.Length > 0) return false;
                    path = val;
                    break;
                case "Mode":
                    mode = val;
                    break;
                case "StringFormat":
                    stringFormat = val;
                    break;
                case "TargetNullValue":
                    targetNull = val;
                    break;
                case "FallbackValue":
                    fallback = val;
                    break;
                default:
                    // Any unsupported option (Converter, ElementName, RelativeSource, ValidatesOn*, Delay, Debounce, BindBack, etc.)
                    // falls back cleanly to the stock 2.x WPF Binding compiler.
                    return false;
            }
        }

        return path.Length > 0 && path != ".";
    }

    private static bool TryResolveSteps(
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
            var prop = TypeMemberFinder.FindProperty(namedCurrent, seg);
            if (prop is null || prop.IsStatic || prop.IsIndexer || prop.GetMethod?.DeclaredAccessibility != Accessibility.Public)
                return false;
            var notifies = inpc is not null && Implements(current, inpc);
            builder.Add(new DirectStep(prop.Name, prop.Type, prop.Type.IsValueType, notifies));
            current = prop.Type;
        }

        steps = builder.ToImmutable();
        return true;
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

    private static bool IsDefaultTwoWayProperty(INamedTypeSymbol owner, string propertyName) =>
        (propertyName == "Text" && InheritsFrom(owner, "System.Windows.Controls.Primitives.TextBoxBase")) ||
        (propertyName == "IsChecked" && InheritsFrom(owner, "System.Windows.Controls.Primitives.ToggleButton")) ||
        (propertyName is "SelectedItem" or "SelectedValue" or "SelectedIndex" && InheritsFrom(owner, "System.Windows.Controls.Primitives.Selector")) ||
        (propertyName == "SelectedDate" && InheritsFrom(owner, "System.Windows.Controls.DatePicker")) ||
        (propertyName == "Value" && InheritsFrom(owner, "System.Windows.Controls.Primitives.RangeBase"));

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
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '\'' or '"') quote = ch;
            else if (ch == '{') depth++;
            else if (ch == '}') depth--;
            else if (ch == ',' && depth == 0)
            {
                result.Add(text.Substring(start, i - start));
                start = i + 1;
            }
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
