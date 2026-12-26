using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Compile-time checked <c>{tx:Loc Key}</c> / <c>{Loc Key}</c> localization backed by a <c>tx:LocSource</c> resource class.</summary>
internal sealed class WpfNativeLocalization
{
    internal const string DiagnosticId = "TX0243";
    private const string LocSourceName = "LocSource";
    private const string LocExtensionName = "Loc";

    private readonly XElement root;
    private readonly BindingContext context;
    private readonly MarkupExpressionParser parser = new();
    private readonly XAttribute? locSourceAttribute;
    private readonly int? locSourceLine;
    private readonly INamedTypeSymbol? sourceType;
    private readonly bool hasLocSourceError;
    private readonly List<(int Line, int Column, string Key)> usages = new();
    private string? typeName;

    internal int Count => usages.Count;
    internal string TypeName => typeName ??= "__WXSG_Loc_" + WpfNativeBindingCompiler.Identity(context.Document);

    internal static bool IsDeclaration(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) && name == LocSourceName;

    internal static bool IsObject(XamlObjectNode node) =>
        WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) && node.XmlTypeName == LocExtensionName;

    internal bool HasDeclarationAt(int line) =>
        locSourceLine == line || usages.Any(usage => usage.Line == line);

    internal WpfNativeLocalization(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken)
    {
        this.root = root;
        this.context = context;

        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isPropertyElement = IsDeclaration(element.Name.NamespaceName, element.Name.LocalName);
            var declarations = element.Attributes()
                .Where(attribute => IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName))
                .ToArray();
            if ((!isPropertyElement && declarations.Length == 0) || element.AncestorsAndSelf().Any(ancestor =>
                    ancestor.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
                    ignoredNamespaces.Contains(ancestor.Name.NamespaceName)))
                continue;

            if (isPropertyElement)
            {
                Report(element, "Use tx:LocSource as an attribute on the root element.");
                hasLocSourceError = true;
                continue;
            }

            if (element != root)
            {
                Report(declarations[0], "tx:LocSource belongs on the root element.");
                hasLocSourceError = true;
                continue;
            }

            if (declarations.Length > 1)
            {
                Report(declarations[1], "Specify tx:LocSource only once on the root element.");
                hasLocSourceError = true;
            }

            locSourceAttribute = declarations[0];
            var location = Location(locSourceAttribute);
            locSourceLine = location.Line;

            if (context.Document.RootObject.PropertyAssignments.Any(assignment =>
                    IsDeclaration(assignment.XmlNamespace, assignment.PropertyName) &&
                    assignment.Line == location.Line && assignment.Column == location.Column &&
                    assignment.Condition is not null))
            {
                Report(locSourceAttribute, "Conditional tx:LocSource declarations are not supported.");
                hasLocSourceError = true;
                continue;
            }

            var token = locSourceAttribute.Value.Trim();
            if (token.Length == 0)
            {
                Report(locSourceAttribute, "tx:LocSource requires a type name (for example, local:Strings).");
                hasLocSourceError = true;
                continue;
            }

            var rootContext = context.WithXmlNamespaces(context.Document.RootObject.XmlNamespaces);
            var resolved = ResolveSourceType(token, rootContext);
            if (resolved is null || resolved.TypeKind == TypeKind.Error || resolved.Arity != 0 ||
                !context.Compilation.IsSymbolAccessibleWithin(resolved, context.Compilation.Assembly))
            {
                Report(locSourceAttribute, $"Cannot resolve tx:LocSource type '{token}'.");
                hasLocSourceError = true;
                continue;
            }

            if (!HasPublicStaticResourceManager(resolved, context.Compilation))
            {
                Report(locSourceAttribute,
                    $"tx:LocSource type '{resolved.ToDisplayString()}' must expose a public static ResourceManager property of type System.Resources.ResourceManager.");
                hasLocSourceError = true;
                continue;
            }

            sourceType = resolved;
        }
    }

    internal bool TryRewrite(XamlPropertyAssignment assignment, BindingContext valueContext)
    {
        var value = assignment.Value;
        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(value) ||
            value.IndexOf(LocExtensionName, StringComparison.Ordinal) < 0 ||
            !parser.TryParseMarkupExtension(value, out var markup))
            return false;

        if (!IsLocHead(markup.Name, value, valueContext))
        {
            if (ContainsNestedExplicitLoc(markup, valueContext))
            {
                Report(assignment, "Use tx:Loc directly on a property attribute, not nested inside another markup extension.");
                return true;
            }
            return false;
        }

        if (assignment.Condition is not null)
        {
            Report(assignment, "Conditional tx:Loc attributes are not supported.");
            return true;
        }

        if (markup.Arguments.Length != 1 || (markup.Arguments[0].IsNamed && markup.Arguments[0].Name != "Key"))
        {
            Report(assignment, "tx:Loc requires one literal resource key, positionally or as Key=.");
            return true;
        }

        var argument = markup.Arguments[0];
        var rawToken = (argument.RawValue ?? argument.Value).Trim();
        var rawKey = XamlQuotedValueSemantics.TrimAndUnquote(rawToken);
        if (rawKey.Length == 0 || rawKey[0] == '{')
        {
            Report(assignment, "tx:Loc requires a literal resource key.");
            return true;
        }

        var key = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value.Trim()).Trim();
        if (key.Length == 0)
        {
            Report(assignment, "tx:Loc requires a non-empty resource key.");
            return true;
        }

        if (sourceType is null)
        {
            if (!hasLocSourceError)
                Report(assignment, "tx:Loc requires a tx:LocSource attribute on the root element (for example, tx:LocSource=\"local:Strings\").");
            return true;
        }

        if (valueContext.NativePathQuery is { Members: { } queryMembers, ProbeMember: { } marker } query &&
            string.Equals(key, marker, StringComparison.Ordinal))
        {
            foreach (var candidate in EnumeratePublicStaticStringProperties(sourceType))
            {
                if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                    queryMembers.Add(candidate);
            }
            return true;
        }

        if (FindPublicStaticStringProperty(sourceType, key) is { } property)
        {
            valueContext.NativePathQuery?.RecordLocalization?.Invoke(assignment, rawToken, sourceType, property);
            usages.Add((assignment.Line, assignment.Column, key));
            return true;
        }

        var spelling = new WpfPropertySpelling(key);
        string? prefixMatch = null;
        var prefixTied = false;
        foreach (var candidate in EnumeratePublicStaticStringProperties(sourceType))
        {
            spelling.Consider(candidate);
            if (key.Length >= 2 && candidate.Length > key.Length &&
                candidate.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                prefixTied |= prefixMatch is not null && !string.Equals(prefixMatch, candidate, StringComparison.Ordinal);
                prefixMatch ??= candidate;
            }
        }
        if (valueContext.NativePathQuery?.LocalizationCorrections is { } corrections && !spelling.IsAmbiguous)
        {
            if (spelling.Best is { } suggested)
                corrections.Add(new WpfNativeLocalizationCorrection(assignment.Line, assignment.Column,
                    assignment.Value, rawToken, key, suggested, IsPrefixCompletion: false));
            else if (!prefixTied && prefixMatch is { } completed)
                corrections.Add(new WpfNativeLocalizationCorrection(assignment.Line, assignment.Column,
                    assignment.Value, rawToken, key, completed, IsPrefixCompletion: true));
        }
        var message = $"Localization key '{key}' is not a public static string property on '{sourceType.ToDisplayString()}'.";
        if (!spelling.IsAmbiguous && spelling.Best is { } suggestion)
            message += $" Did you mean '{suggestion}'?";
        Report(assignment, message);
        return true;
    }

    internal void Apply(string prefix, bool isDesignerPreview)
    {
        locSourceAttribute?.Remove();
        if (usages.Count == 0) return;

        var attributes = root.DescendantsAndSelf().Attributes()
            .Where(attribute => !attribute.IsNamespaceDeclaration)
            .GroupBy(Location)
            .ToDictionary(group => group.Key, group => group.ToArray());

        if (!isDesignerPreview)
        {
            var clrNamespace = string.IsNullOrEmpty(context.Document.ClassNamespace)
                ? "clr-namespace:"
                : "clr-namespace:" + context.Document.ClassNamespace;
            if (root.GetNamespaceOfPrefix(prefix) is null)
                root.SetAttributeValue(XNamespace.Xmlns + prefix, clrNamespace);
        }

        foreach (var (line, column, key) in usages)
        {
            if (!attributes.TryGetValue((line, column), out var matches) || matches.Length != 1)
            {
                context.Diagnostics.Add(new DiagnosticInfo(DiagnosticId,
                    "Cannot identify exactly one original XAML attribute for this tx:Loc value.",
                    context.Document.FilePath, line, column, true));
                continue;
            }

            matches[0].Value = isDesignerPreview
                ? key
                : "{" + prefix + ":" + TypeName + " Key=" + key + "}";
        }
    }

    internal string Emit(bool isDesignerPreview)
    {
        if (isDesignerPreview || usages.Count == 0 || sourceType is null)
            return string.Empty;

        var classNamespace = context.Document.ClassNamespace;
        var escapedNamespace = string.IsNullOrEmpty(classNamespace)
            ? string.Empty
            : string.Join(".", classNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        var sourceTypeName = sourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var name = TypeName;

        var body = $$"""
            public sealed class {{name}} : global::System.Windows.Data.Binding
            {
                private static readonly global::System.Windows.Data.IValueConverter LocConverter = new LocValueConverter();
                private static readonly global::System.Windows.PropertyPath LanguagePath =
                    new global::System.Windows.PropertyPath(global::System.Windows.FrameworkElement.LanguageProperty);

                public {{name}}()
                {
                    this.RelativeSource = global::System.Windows.Data.RelativeSource.Self;
                    this.Path = LanguagePath;
                    this.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    this.Converter = LocConverter;
                }

                public {{name}}(string key) : this()
                {
                    this.ConverterParameter = key;
                }

                public string Key
                {
                    get { return (string)this.ConverterParameter; }
                    set { this.ConverterParameter = value; }
                }

                private sealed class LocValueConverter : global::System.Windows.Data.IValueConverter
                {
                    public object Convert(object value, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                    {
                        var key = parameter as string;
                        if (key == null) return string.Empty;
                        global::System.Globalization.CultureInfo locCulture = null;
                        var language = value as global::System.Windows.Markup.XmlLanguage;
                        if (language != null)
                        {
                            try { locCulture = language.GetSpecificCulture(); }
                            catch (global::System.InvalidOperationException) { locCulture = null; }
                        }
                        if (locCulture == null) locCulture = culture;
                        var manager = {{sourceTypeName}}.ResourceManager;
                        var text = manager == null ? null : manager.GetString(key, locCulture);
                        return text != null ? text : key;
                    }

                    public object ConvertBack(object value, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                    {
                        return global::System.Windows.Data.Binding.DoNothing;
                    }
                }
            }
            """;

        return string.IsNullOrEmpty(escapedNamespace)
            ? "// <auto-generated/>\n" + body + "\n"
            : "// <auto-generated/>\nnamespace " + escapedNamespace + "\n{\n" + body + "\n}\n";
    }

    private bool ContainsNestedExplicitLoc(MarkupExtensionInfo markup, BindingContext valueContext)
    {
        foreach (var argument in markup.Arguments)
        {
            var raw = (argument.RawValue ?? argument.Value).Trim();
            if (XamlQuotedValueSemantics.IsWrapped(raw) ||
                !WpfMarkupExtensionSemantics.IsMarkupAttribute(raw) ||
                raw.IndexOf(LocExtensionName, StringComparison.Ordinal) < 0 ||
                !parser.TryParseMarkupExtension(raw, out var nested))
                continue;

            if (IsLocHead(nested.Name, raw, valueContext) || ContainsNestedExplicitLoc(nested, valueContext))
                return true;
        }
        return false;
    }

    private static bool IsLocHead(string name, string attributeValue, BindingContext valueContext) =>
        IsExplicitLocHead(name, valueContext) ||
        (name == LocExtensionName && WpfMarkupExtensionSemantics.IsImplicitExtension(name, attributeValue, valueContext));

    private static bool IsExplicitLocHead(string name, BindingContext valueContext) =>
        XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
        local == LocExtensionName &&
        valueContext.XmlNamespaces.TryGetValue(prefix, out var uri) &&
        WpfXmlNamespaces.IsTypedXaml(uri);

    private static INamedTypeSymbol? ResolveSourceType(string token, BindingContext rootContext)
    {
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, ':', out var prefix, out var localName))
        {
            if (!string.Equals(token, prefix + ":" + localName, StringComparison.Ordinal) ||
                localName.Length == 0 ||
                !rootContext.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace))
                return null;

            return TypeResolver.ResolveTypeSymbol(xmlNamespace, localName, ImmutableArray<string>.Empty, rootContext);
        }

        return TypeResolver.ResolveTypeToken(token, rootContext) as INamedTypeSymbol;
    }

    private static bool HasPublicStaticResourceManager(INamedTypeSymbol type, Compilation compilation)
    {
        var resourceManagerType = compilation.GetTypeByMetadataName("System.Resources.ResourceManager");
        if (resourceManagerType is null) return false;

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers("ResourceManager").OfType<IPropertySymbol>())
            {
                if (property.IsStatic && !property.IsIndexer &&
                    property.DeclaredAccessibility == Accessibility.Public &&
                    property.GetMethod is { DeclaredAccessibility: Accessibility.Public } &&
                    property.Type is INamedTypeSymbol propertyType &&
                    TypeMemberFinder.IsSameOrDerivedFrom(propertyType, resourceManagerType))
                    return true;
            }
        }
        return false;
    }

    internal static INamedTypeSymbol? TryResolveSourceType(XElement root, BindingContext rootContext)
    {
        var declarations = root.Attributes()
            .Where(attribute => IsDeclaration(attribute.Name.NamespaceName, attribute.Name.LocalName))
            .ToArray();
        if (declarations.Length != 1) return null;
        var token = declarations[0].Value.Trim();
        if (token.Length == 0) return null;
        var resolved = ResolveSourceType(token, rootContext);
        if (resolved is null || resolved.TypeKind == TypeKind.Error || resolved.Arity != 0 ||
            !rootContext.Compilation.IsSymbolAccessibleWithin(resolved, rootContext.Compilation.Assembly) ||
            !HasPublicStaticResourceManager(resolved, rootContext.Compilation))
            return null;
        return resolved;
    }

    internal static IPropertySymbol? FindPublicStaticStringProperty(INamedTypeSymbol type, string key)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers(key).OfType<IPropertySymbol>())
            {
                if (property.IsStatic && !property.IsIndexer &&
                    property.DeclaredAccessibility == Accessibility.Public &&
                    property.GetMethod is { DeclaredAccessibility: Accessibility.Public } &&
                    property.Type.SpecialType == SpecialType.System_String)
                    return property;
            }
        }
        return null;
    }

    internal static string? TryExtractDefaultLiteral(IPropertySymbol property, CancellationToken cancellationToken)
    {
        if (property.DeclaringSyntaxReferences.Length != 1) return null;
        if (property.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is not PropertyDeclarationSyntax declaration)
            return null;

        var expression = declaration.ExpressionBody?.Expression;
        if (expression is null && declaration.AccessorList is { } accessors)
        {
            var getter = accessors.Accessors.FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
            if (getter?.ExpressionBody is not null)
                expression = getter.ExpressionBody.Expression;
            else if (getter?.Body is { Statements.Count: 1 } body &&
                     body.Statements[0] is ReturnStatementSyntax ret)
                expression = ret.Expression;
        }

        if (expression is null) return null;
        if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            return literal.Token.ValueText;
        if (expression is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression, Right: LiteralExpressionSyntax fallback } &&
            fallback.IsKind(SyntaxKind.StringLiteralExpression))
            return fallback.Token.ValueText;
        return null;
    }

    internal static IEnumerable<string> EnumeratePublicStaticStringProperties(INamedTypeSymbol type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic && !property.IsIndexer &&
                    property.DeclaredAccessibility == Accessibility.Public &&
                    property.GetMethod is { DeclaredAccessibility: Accessibility.Public } &&
                    property.Type.SpecialType == SpecialType.System_String &&
                    seen.Add(property.Name))
                    yield return property.Name;
            }
        }
    }

    private void Report(XObject location, string message)
    {
        var (line, column) = Location(location);
        var diagnostic = new DiagnosticInfo(DiagnosticId, message, context.Document.FilePath, line, column, true);
        context.Diagnostics.Add(diagnostic);
        if (location is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic,
                new XamlPropertyAssignment(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, true, line, column),
                new TextSpan(0, attribute.Value.Length));
    }

    private void Report(XamlPropertyAssignment assignment, string message)
    {
        var diagnostic = new DiagnosticInfo(DiagnosticId, message, context.Document.FilePath, assignment.Line, assignment.Column, true);
        context.Diagnostics.Add(diagnostic);
        if (assignment.Value.Length > 0)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, assignment, new TextSpan(0, assignment.Value.Length));
    }

    private static (int Line, int Column) Location(XObject value)
    {
        if (value is XAttribute attribute && attribute.Annotation<WpfNativeControlFlow.SyntheticLocation>() is { } synthetic)
            return (synthetic.Line, synthetic.Column);
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);
    }
}
